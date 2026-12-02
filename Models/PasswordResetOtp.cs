using System.ComponentModel.DataAnnotations;

namespace QatarLearningBackend.Models
{
    public class PasswordResetOtp
    {
        [Key]
        public int Id { get; set; }

        public int UserId { get; set; }

        /// <summary>BCrypt hash of the 6-digit code. The code itself is never stored.</summary>
        [Required, MaxLength(100)]
        public string OtpHash { get; set; } = string.Empty;

        public DateTime ExpiresAt { get; set; }

        /// <summary>Wrong attempts so far.</summary>
        public int Attempts { get; set; }

        public bool IsUsed { get; set; }

        /// <summary>Set when the OTP was entered correctly.</summary>
        public DateTime? VerifiedAt { get; set; }

        /// <summary>SHA-256 hash of the reset token returned after verification.</summary>
        [MaxLength(100)]
        public string? ResetTokenHash { get; set; }

        public DateTime? ResetTokenExpiresAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}