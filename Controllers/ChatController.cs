using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QatarLearningBackend.Data;
using QatarLearningBackend.DTOs;
using QatarLearningBackend.Models;

namespace QatarLearningBackend.Controllers
{
    /// <summary>
    /// Chat between a student and a teacher (a student can only chat with a teacher and vice versa).
    /// POST /api/chat/send      send text / image / video / location / voice (multipart/form-data)
    /// GET  /api/chat/messages  fetch the conversation with one user
    /// PUT  /api/chat/read      mark everything the other user sent me as read
    /// GET  /api/chat/seen      how far the other user has read my messages ("seen")
    /// </summary>
    [Route("api/chat")]
    [ApiController]
    [Authorize(Roles = "Teacher,Student")]
    public class ChatController : ControllerBase
    {
        private const string TeacherRole = "Teacher";
        private const string StudentRole = "Student";

        private const int MaxPageSize = 100;
        private const int MaxTextLength = 4000;

        // Kept under the default 30 MB request limit of Kestrel / IIS.
        private const long MaxImageBytes = 10L * 1024 * 1024;
        private const long MaxVoiceBytes = 10L * 1024 * 1024;
        private const long MaxVideoBytes = 25L * 1024 * 1024;

        // Only these extensions are accepted. The stored file name is always generated
        // by the server (GUID + one of these extensions), never the uploaded name.
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".heic" };
        private static readonly string[] VideoExtensions = { ".mp4", ".mov", ".3gp" };
        private static readonly string[] VoiceExtensions = { ".m4a", ".aac", ".mp3", ".wav", ".ogg", ".opus", ".amr" };

        private static readonly Dictionary<string, (string[] Extensions, long MaxBytes)> MediaRules = new()
        {
            [ChatMessageTypes.Image] = (ImageExtensions, MaxImageBytes),
            [ChatMessageTypes.Video] = (VideoExtensions, MaxVideoBytes),
            [ChatMessageTypes.Voice] = (VoiceExtensions, MaxVoiceBytes)
        };

        private readonly AppDbContext _context;
        private readonly IWebHostEnvironment _env;

        public ChatController(AppDbContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        // Qatar has no DST, so UTC+3 year-round.
        private static DateTime QatarNow => DateTime.UtcNow.AddHours(3);

        private int CurrentUserId
        {
            get
            {
                var value = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                            ?? User.FindFirst("sub")?.Value;
                return int.TryParse(value, out var id) ? id : 0;
            }
        }

        private static string? Clean(string? s) =>
            string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>The other user must exist and have the opposite role (teacher &lt;-&gt; student).</summary>
        private Task<bool> PartnerExistsAsync(int userId)
        {
            var partnerRole = User.IsInRole(TeacherRole) ? StudentRole : TeacherRole;
            return _context.Users.AsNoTracking()
                .AnyAsync(u => u.Id == userId && u.Role == partnerRole);
        }

        private string? BuildMediaUrl(string? path) =>
            string.IsNullOrEmpty(path) ? null : $"{Request.Scheme}://{Request.Host}{path}";

        private ChatMessageDto ToDto(ChatMessage m, int me) => new()
        {
            Id = m.Id,
            SenderId = m.SenderId,
            ReceiverId = m.ReceiverId,
            IsMine = m.SenderId == me,
            Type = m.Type,
            Text = m.Text,
            MediaUrl = BuildMediaUrl(m.MediaPath),
            DurationSeconds = m.DurationSeconds,
            Latitude = m.Latitude,
            Longitude = m.Longitude,
            IsRead = m.IsRead,
            CreatedAt = m.CreatedAt
        };

        private static void TryDeleteFile(string? path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
            catch
            {
                // best effort only
            }
        }

        // =====================================================================
        // SEND
        // =====================================================================

        /// <summary>
        /// Send a message to a teacher / student. multipart/form-data fields:
        /// receiverId, type (text|image|video|location|voice), text, file, latitude, longitude, durationSeconds.
        /// </summary>
        [HttpPost("send")]
        [Consumes("multipart/form-data")]
        public async Task<IActionResult> SendMessage([FromForm] SendChatMessageForm form)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            var me = CurrentUserId;
            if (me == 0)
                return Unauthorized(new { message = "Invalid token: user id claim is missing." });

            var type = (form.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (!ChatMessageTypes.IsValid(type))
                return BadRequest(new { message = "Type must be text, image, video, location or voice." });

            if (form.ReceiverId <= 0)
                return BadRequest(new { message = "ReceiverId is required." });

            if (form.ReceiverId == me)
                return BadRequest(new { message = "You cannot send a message to yourself." });

            if (!await PartnerExistsAsync(form.ReceiverId))
                return NotFound(new { message = "Recipient not found." });

            var text = Clean(form.Text);
            if (text != null && text.Length > MaxTextLength)
                return BadRequest(new { message = $"Text is too long (max {MaxTextLength} characters)." });

            var chat = new ChatMessage
            {
                SenderId = me,
                ReceiverId = form.ReceiverId,
                Type = type,
                IsRead = false,
                CreatedAt = QatarNow
            };

            string? savedFilePath = null;

            if (type == ChatMessageTypes.Text)
            {
                if (text == null)
                    return BadRequest(new { message = "Text is required for a text message." });

                chat.Text = text;
            }
            else if (type == ChatMessageTypes.Location)
            {
                if (form.Latitude == null || form.Longitude == null)
                    return BadRequest(new { message = "Latitude and Longitude are required for a location message." });

                chat.Latitude = form.Latitude;
                chat.Longitude = form.Longitude;
                chat.Text = text; // optional label, e.g. "My home"
            }
            else
            {
                // image / video / voice
                var rule = MediaRules[type];
                var file = form.File;

                if (file == null || file.Length == 0)
                    return BadRequest(new { message = $"A file is required for {type} messages." });

                if (file.Length > rule.MaxBytes)
                    return BadRequest(new { message = $"File is too large (max {rule.MaxBytes / (1024 * 1024)} MB for {type})." });

                var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
                if (Array.IndexOf(rule.Extensions, ext) < 0)
                    return BadRequest(new { message = $"File type '{ext}' is not allowed for {type}. Allowed: {string.Join(", ", rule.Extensions)}" });

                var folder = Path.Combine(_env.ContentRootPath, "uploads", "chat");
                Directory.CreateDirectory(folder);

                var fileName = $"{Guid.NewGuid():N}{ext}";
                var fullPath = Path.Combine(folder, fileName);

                await using (var stream = new FileStream(fullPath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                savedFilePath = fullPath;
                chat.MediaPath = $"/uploads/chat/{fileName}";
                chat.Text = text; // optional caption
                chat.DurationSeconds = form.DurationSeconds;
            }

            _context.ChatMessages.Add(chat);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch
            {
                // Don't leave an orphan file behind if the message could not be saved.
                TryDeleteFile(savedFilePath);
                throw;
            }

            return CreatedAtAction(nameof(GetMessages), new { otherUserId = form.ReceiverId }, ToDto(chat, me));
        }

        // =====================================================================
        // RECEIVE
        // =====================================================================

        /// <summary>
        /// The conversation between me and one user, oldest first.
        ///   ?otherUserId=5                    latest 50 messages
        ///   ?otherUserId=5&amp;beforeId=120   older messages (scroll up)
        ///   ?otherUserId=5&amp;afterId=130    only new messages (polling)
        ///   &amp;pageSize=50                  max 100
        /// Messages sent to me in the returned page are marked as read.
        /// </summary>
        [HttpGet("messages")]
        public async Task<IActionResult> GetMessages(
            [FromQuery] int otherUserId,
            [FromQuery] int? afterId,
            [FromQuery] int? beforeId,
            [FromQuery] int pageSize = 50)
        {
            var me = CurrentUserId;
            if (me == 0)
                return Unauthorized(new { message = "Invalid token: user id claim is missing." });

            if (otherUserId <= 0)
                return BadRequest(new { message = "otherUserId is required." });

            if (!await PartnerExistsAsync(otherUserId))
                return NotFound(new { message = "User not found." });

            pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

            var query = _context.ChatMessages.Where(m =>
                (m.SenderId == me && m.ReceiverId == otherUserId) ||
                (m.SenderId == otherUserId && m.ReceiverId == me));

            List<ChatMessage> items;

            if (afterId.HasValue)
            {
                items = await query
                    .Where(m => m.Id > afterId.Value)
                    .OrderBy(m => m.Id)
                    .Take(pageSize)
                    .ToListAsync();
            }
            else
            {
                if (beforeId.HasValue)
                    query = query.Where(m => m.Id < beforeId.Value);

                items = await query
                    .OrderByDescending(m => m.Id)
                    .Take(pageSize)
                    .ToListAsync();

                items.Reverse(); // oldest first, ready to display
            }

            // Messages sent to me are now read.
            var unread = items.Where(m => m.ReceiverId == me && !m.IsRead).ToList();
            if (unread.Count > 0)
            {
                foreach (var m in unread)
                    m.IsRead = true;

                await _context.SaveChangesAsync();
            }

            return Ok(items.Select(m => ToDto(m, me)).ToList());
        }

        // =====================================================================
        // READ RECEIPTS ("seen")
        // =====================================================================

        /// <summary>
        /// "I have read the conversation": marks every message the other user sent me as read.
        /// Call it when the chat screen opens and whenever new messages arrive while it is open.
        /// PUT /api/chat/read?otherUserId=5
        /// </summary>
        [HttpPut("read")]
        public async Task<IActionResult> MarkAsRead([FromQuery] int otherUserId)
        {
            var me = CurrentUserId;
            if (me == 0)
                return Unauthorized(new { message = "Invalid token: user id claim is missing." });

            if (otherUserId <= 0)
                return BadRequest(new { message = "otherUserId is required." });

            if (!await PartnerExistsAsync(otherUserId))
                return NotFound(new { message = "User not found." });

            var unread = await _context.ChatMessages
                .Where(m => m.SenderId == otherUserId && m.ReceiverId == me && !m.IsRead)
                .ToListAsync();

            foreach (var m in unread)
                m.IsRead = true;

            if (unread.Count > 0)
                await _context.SaveChangesAsync();

            return Ok(new { updated = unread.Count });
        }

        /// <summary>
        /// For the sender: how far has the other user read? Every message I sent with
        /// id &lt;= lastSeenMessageId has been seen (0 = nothing seen yet).
        /// Cheap enough to poll every few seconds while the chat screen is open.
        /// GET /api/chat/seen?otherUserId=5
        /// </summary>
        [HttpGet("seen")]
        public async Task<IActionResult> GetSeenStatus([FromQuery] int otherUserId)
        {
            var me = CurrentUserId;
            if (me == 0)
                return Unauthorized(new { message = "Invalid token: user id claim is missing." });

            if (otherUserId <= 0)
                return BadRequest(new { message = "otherUserId is required." });

            if (!await PartnerExistsAsync(otherUserId))
                return NotFound(new { message = "User not found." });

            var sent = _context.ChatMessages.AsNoTracking()
                .Where(m => m.SenderId == me && m.ReceiverId == otherUserId);

            // The first message of mine that is still unread: everything before it was seen.
            var firstUnreadId = await sent
                .Where(m => !m.IsRead)
                .MinAsync(m => (int?)m.Id);

            var seenQuery = firstUnreadId.HasValue
                ? sent.Where(m => m.Id < firstUnreadId.Value)
                : sent;

            var lastSeenId = await seenQuery.MaxAsync(m => (int?)m.Id) ?? 0;

            return Ok(new { lastSeenMessageId = lastSeenId });
        }
    }
}