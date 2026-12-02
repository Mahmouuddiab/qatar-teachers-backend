using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using QatarLearningBackend.Data;
using QatarLearningBackend.DTOs;
using QatarLearningBackend.Models;
using QatarLearningBackend.Services;

namespace QatarLearningBackend.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;

        public AuthController(AppDbContext context, IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
        }

        [HttpPost("register")]
        public async Task<IActionResult> Register([FromBody] RegisterDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            if (dto.Role != "Student" && dto.Role != "Teacher")
                return BadRequest(new { message = "Role must be either 'Student' or 'Teacher'." });

            if (!dto.PhoneNumber.StartsWith("+974"))
                return BadRequest(new { message = "Phone number must start with Qatar country code +974." });

            if (await _context.Users.AnyAsync(u => u.Email == dto.Email))
                return BadRequest(new { message = "Email is already registered." });

            if (await _context.Users.AnyAsync(u => u.PhoneNumber == dto.PhoneNumber))
                return BadRequest(new { message = "Phone number is already registered." });

            var user = new User
            {
                FullName = dto.FullName,
                Email = dto.Email,
                PhoneNumber = dto.PhoneNumber,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
                Role = dto.Role
            };

            _context.Users.Add(user);
            await _context.SaveChangesAsync();

            if (dto.Role == "Teacher")
            {
                var teacherProfile = new TeacherProfile
                {
                    UserId = user.Id,
                    Bio = "Professional Educator in Qatar",
                    Subjects = "General Education",
                    HourlyRateQAR = 150.00m
                };
                _context.TeacherProfiles.Add(teacherProfile);
                await _context.SaveChangesAsync();
            }

            var token = GenerateJwtToken(user);

            return Ok(new AuthResponseDto(user.Id, user.FullName, user.Email, user.PhoneNumber, user.Role, token));
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginDto dto)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == dto.Email);
            if (user == null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash))
                return Unauthorized(new { message = "Invalid email or password." });

            var token = GenerateJwtToken(user);

            return Ok(new AuthResponseDto(user.Id, user.FullName, user.Email, user.PhoneNumber, user.Role, token));
        }

        [HttpGet("profile")]
        [Authorize]
        public async Task<IActionResult> GetProfile()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null)
                return Unauthorized();

            int userId = int.Parse(userIdClaim);

            var user = await _context.Users
                .Where(u => u.Id == userId)
                .Select(u => new
                {
                    u.Id,
                    u.FullName,
                    u.Email,
                    u.PhoneNumber,
                    u.Role,
                    u.CreatedAt
                })
                .FirstOrDefaultAsync();

            if (user == null)
                return NotFound(new { message = "User not found." });

            object? teacherProfile = null;
            if (user.Role == "Teacher")
            {
                teacherProfile = await _context.TeacherProfiles
                    .Where(tp => tp.UserId == userId)
                    .Select(tp => new
                    {
                        tp.Id,
                        tp.Bio,
                        tp.Subjects,
                        tp.HourlyRateQAR,
                        tp.Rating,
                        tp.YearsOfExperience
                    })
                    .FirstOrDefaultAsync();
            }

            return Ok(new { user, teacherProfile });
        }

        [HttpPut("profile")]
        [Authorize]
        public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileDto dto)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null)
                return Unauthorized();

            int userId = int.Parse(userIdClaim);

            var user = await _context.Users.FindAsync(userId);
            if (user == null)
                return NotFound(new { message = "User not found." });

            if (!string.IsNullOrEmpty(dto.PhoneNumber) && !dto.PhoneNumber.StartsWith("+974"))
                return BadRequest(new { message = "Phone number must start with Qatar country code +974." });

            user.FullName = dto.FullName ?? user.FullName;
            user.PhoneNumber = dto.PhoneNumber ?? user.PhoneNumber;

            if (user.Role == "Teacher")
            {
                var teacherProfile = await _context.TeacherProfiles.FirstOrDefaultAsync(tp => tp.UserId == userId);
                if (teacherProfile != null)
                {
                    teacherProfile.Bio = dto.Bio ?? teacherProfile.Bio;
                    teacherProfile.Subjects = dto.Subjects ?? teacherProfile.Subjects;
                    teacherProfile.HourlyRateQAR = dto.HourlyRateQAR ?? teacherProfile.HourlyRateQAR;
                }
            }

            await _context.SaveChangesAsync();

            return Ok(new { message = "Profile updated successfully." });
        }

        [HttpPost("change-password")]
        [Authorize]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null)
                return Unauthorized();

            int userId = int.Parse(userIdClaim);

            var user = await _context.Users.FindAsync(userId);
            if (user == null)
                return NotFound(new { message = "User not found." });

            if (!BCrypt.Net.BCrypt.Verify(dto.CurrentPassword, user.PasswordHash))
                return BadRequest(new { message = "Current password is incorrect." });

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
            await _context.SaveChangesAsync();

            return Ok(new { message = "Password changed successfully." });
        }

        [HttpPost("logout")]
        [Authorize]
        public IActionResult Logout()
        {
            return Ok(new { message = "Logged out successfully. Please discard the token on client side." });
        }

        // =====================================================================
        // FORGOT PASSWORD (Email OTP)
        // =====================================================================

        private const int OtpValidMinutes = 5;
        private const int ResetTokenValidMinutes = 10;
        private const int MaxOtpAttempts = 5;
        private const int ResendCooldownSeconds = 60;
        private const int MaxOtpRequestsPerHour = 5;
        private const int MinNewPasswordLength = 6;

        private const string GenericForgotMessage =
            "If this email is registered, a verification code has been sent.";

        private const string InvalidCodeMessage =
            "Invalid or expired verification code.";

        private static string HashToken(string token) =>
            Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        /// <summary>Step 1: request an OTP by email.</summary>
        [HttpPost("forgot-password")]
        public async Task<IActionResult> ForgotPassword(
            [FromBody] ForgotPasswordDto dto,
            [FromServices] IEmailService emailService,
            [FromServices] ILogger<AuthController> logger)
        {
            var email = dto.Email?.Trim();

            if (string.IsNullOrWhiteSpace(email))
                return BadRequest(new { message = "Email is required." });

            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Email == email);

            // Same answer whether or not the email exists.
            if (user == null)
                return Ok(new { message = GenericForgotMessage });

            var now = DateTime.UtcNow;

            // Resend cooldown and hourly limit (silent, same generic answer).
            var recent = await _context.PasswordResetOtps
                .Where(o => o.UserId == user.Id &&
                            o.CreatedAt > now.AddHours(-1))
                .Select(o => o.CreatedAt)
                .ToListAsync();

            if (recent.Count >= MaxOtpRequestsPerHour ||
                recent.Any(c => c > now.AddSeconds(-ResendCooldownSeconds)))
            {
                return Ok(new { message = GenericForgotMessage });
            }

            // Invalidate any earlier codes still open.
            var open = await _context.PasswordResetOtps
                .Where(o => o.UserId == user.Id && !o.IsUsed)
                .ToListAsync();

            foreach (var old in open)
                old.IsUsed = true;

            var otp = RandomNumberGenerator
                .GetInt32(100000, 1000000)
                .ToString();

            var record = new PasswordResetOtp
            {
                UserId = user.Id,
                OtpHash = BCrypt.Net.BCrypt.HashPassword(otp),
                ExpiresAt = now.AddMinutes(OtpValidMinutes),
                CreatedAt = now
            };

            _context.PasswordResetOtps.Add(record);
            await _context.SaveChangesAsync();

            try
            {
                await emailService.SendPasswordResetOtpAsync(
                    user.Email,
                    user.FullName,
                    otp,
                    OtpValidMinutes);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Failed to send password reset email. UserId: {UserId}",
                    user.Id);

                // Remove the unusable code so the user can retry immediately.
                _context.PasswordResetOtps.Remove(record);
                await _context.SaveChangesAsync();
            }

            return Ok(new { message = GenericForgotMessage });
        }

        /// <summary>Step 2: verify the OTP. Returns a short-lived reset token.</summary>
        [HttpPost("verify-reset-otp")]
        public async Task<IActionResult> VerifyResetOtp(
            [FromBody] VerifyResetOtpDto dto)
        {
            var email = dto.Email?.Trim();
            var code = dto.Otp?.Trim();

            if (string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(code))
            {
                return BadRequest(new
                {
                    message = "Email and verification code are required."
                });
            }

            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Email == email);

            if (user == null)
                return BadRequest(new { message = InvalidCodeMessage });

            var now = DateTime.UtcNow;

            var record = await _context.PasswordResetOtps
                .Where(o => o.UserId == user.Id &&
                            !o.IsUsed &&
                            o.VerifiedAt == null &&
                            o.ExpiresAt > now)
                .OrderByDescending(o => o.CreatedAt)
                .FirstOrDefaultAsync();

            if (record == null)
                return BadRequest(new { message = InvalidCodeMessage });

            if (!BCrypt.Net.BCrypt.Verify(code, record.OtpHash))
            {
                record.Attempts++;

                if (record.Attempts >= MaxOtpAttempts)
                    record.IsUsed = true;

                await _context.SaveChangesAsync();

                return BadRequest(new { message = InvalidCodeMessage });
            }

            var resetToken = Base64UrlEncoder.Encode(
                RandomNumberGenerator.GetBytes(32));

            record.VerifiedAt = now;
            record.ResetTokenHash = HashToken(resetToken);
            record.ResetTokenExpiresAt = now.AddMinutes(ResetTokenValidMinutes);

            await _context.SaveChangesAsync();

            return Ok(new
            {
                message = "Code verified.",
                resetToken,
                expiresInSeconds = ResetTokenValidMinutes * 60
            });
        }

        /// <summary>Step 3: set the new password using the reset token.</summary>
        [HttpPost("reset-password")]
        public async Task<IActionResult> ResetPassword(
            [FromBody] ResetPasswordDto dto)
        {
            var email = dto.Email?.Trim();

            if (string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(dto.ResetToken) ||
                string.IsNullOrWhiteSpace(dto.NewPassword))
            {
                return BadRequest(new
                {
                    message = "Email, reset token and new password are required."
                });
            }

            if (dto.NewPassword != dto.ConfirmPassword)
                return BadRequest(new { message = "Passwords do not match." });

            if (dto.NewPassword.Length < MinNewPasswordLength)
            {
                return BadRequest(new
                {
                    message =
                        $"Password must be at least {MinNewPasswordLength} characters."
                });
            }

            var invalidSession = new
            {
                message = "Reset session is invalid or expired. Please start again."
            };

            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Email == email);

            if (user == null)
                return BadRequest(invalidSession);

            var now = DateTime.UtcNow;
            var tokenHash = HashToken(dto.ResetToken.Trim());

            var record = await _context.PasswordResetOtps
                .FirstOrDefaultAsync(o =>
                    o.UserId == user.Id &&
                    !o.IsUsed &&
                    o.VerifiedAt != null &&
                    o.ResetTokenHash == tokenHash &&
                    o.ResetTokenExpiresAt > now);

            if (record == null)
                return BadRequest(invalidSession);

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);

            // Close this reset and anything else still open for the user.
            var open = await _context.PasswordResetOtps
                .Where(o => o.UserId == user.Id && !o.IsUsed)
                .ToListAsync();

            foreach (var item in open)
                item.IsUsed = true;

            await _context.SaveChangesAsync();

            return Ok(new { message = "Password changed successfully." });
        }

        // TEMPORARY: delete this method after debugging email on the server.
        [HttpGet("email-diagnostic")]
        public async Task<IActionResult> EmailDiagnostic(
            [FromServices] IEmailService emailService,
            [FromServices] Microsoft.Extensions.Options.IOptions<EmailSettings> options)
        {
            var s = options.Value;

            var info = new
            {
                host = s.Host,
                port = s.Port,
                enableSsl = s.EnableSsl,
                username = s.Username,
                fromEmail = s.FromEmail,
                passwordLength = s.Password?.Length ?? 0
            };

            try
            {
                // Sends only to the configured sender address.
                await emailService.SendPasswordResetOtpAsync(
                    s.FromEmail, "Test", "000000", 5);

                return Ok(new { sent = true, info });
            }
            catch (Exception ex)
            {
                return Ok(new
                {
                    sent = false,
                    error = ex.GetType().Name,
                    message = ex.Message,
                    inner = ex.InnerException?.Message,
                    info
                });
            }
        }

        private string GenerateJwtToken(User user)
        {
            var jwtKey = _configuration["Jwt:Key"] ?? "SuperSecretKeyForQatarLearningPlatformWithEnoughLength2026!";
            var key = Encoding.UTF8.GetBytes(jwtKey);
            var tokenHandler = new JwtSecurityTokenHandler();
            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                    new Claim(ClaimTypes.Email, user.Email),
                    new Claim(ClaimTypes.Role, user.Role),
                    new Claim("PhoneNumber", user.PhoneNumber)
                }),
                Expires = DateTime.UtcNow.AddDays(7),
                Issuer = _configuration["Jwt:Issuer"],
                Audience = _configuration["Jwt:Audience"],
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
            };
            var token = tokenHandler.CreateToken(tokenDescriptor);
            return tokenHandler.WriteToken(token);
        }
    }
}