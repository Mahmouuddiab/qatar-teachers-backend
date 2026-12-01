using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QatarLearningBackend.Data;
using QatarLearningBackend.DTOs;
using QatarLearningBackend.Models;
using QatarLearningBackend.Services;

namespace QatarLearningBackend.Controllers
{
    /// <summary>
    /// Chat between a student and a teacher (a student can only chat with a teacher and vice versa).
    /// POST /api/chat/send            send text / image / video / location / voice (multipart/form-data)
    /// GET  /api/chat/messages        fetch the conversation with one user
    /// PUT  /api/chat/read            mark everything the other user sent me as read
    /// GET  /api/chat/seen            how far the other user has read my messages ("seen")
    /// GET  /api/chat/conversations   chats list: one row per person I have messages with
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
        private readonly INotificationService _notifications;
        private readonly IFcmPushService _push;
        private readonly ILogger<ChatController> _logger;

        public ChatController(
            AppDbContext context,
            IWebHostEnvironment env,
            INotificationService notifications,
            IFcmPushService push,
            ILogger<ChatController> logger)
        {
            _context = context;
            _env = env;
            _notifications = notifications;
            _push = push;
            _logger = logger;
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
        /// The receiver gets an in-app notification and a push notification.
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

            Notification notification;

            try
            {
                // The message and its notification are saved together.
                notification = await _notifications.NewChatMessageAsync(chat);
                await _context.SaveChangesAsync();
            }
            catch
            {
                // Don't leave an orphan file behind if the message could not be saved.
                TryDeleteFile(savedFilePath);
                throw;
            }

            await TrySendPushAsync(notification);

            return CreatedAtAction(nameof(GetMessages), new { otherUserId = form.ReceiverId }, ToDto(chat, me));
        }

        /// <summary>
        /// The message is already saved, so a push failure must not fail the request
        /// (the app would retry and send the message twice).
        /// </summary>
        private async Task TrySendPushAsync(Notification notification)
        {
            try
            {
                await _push.SendToUserAsync(
                    notification.UserId,
                    notification.Title,
                    notification.Body,
                    notification.Type,
                    notificationId: notification.Id,
                    senderId: notification.SenderId);
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Chat push failed for user {UserId}.",
                    notification.UserId);
            }
        }

        // =====================================================================
        // RECEIVE
        // =====================================================================

        /// <summary>
        /// The conversation between me and one user, oldest first.
        /// ?otherUserId=5                    latest 50 messages
        /// ?otherUserId=5&amp;beforeId=120   older messages (scroll up)
        /// ?otherUserId=5&amp;afterId=130    only new messages (polling)
        /// &amp;pageSize=50                   max 100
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
        /// "I have read the conversation": marks every message the other user sent me as read,
        /// and the chat notifications from that user.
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

            var unreadNotifications = await _context.Notifications
                .Where(n => n.UserId == me
                            && n.SenderId == otherUserId
                            && n.Type == NotificationTypes.NewMessage
                            && !n.IsRead)
                .ToListAsync();

            foreach (var n in unreadNotifications)
                n.IsRead = true;

            if (unread.Count > 0 || unreadNotifications.Count > 0)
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

        // =====================================================================
        // CONVERSATIONS (chats list)
        // =====================================================================

        private const int MaxConversationsPageSize = 50;

        /// <summary>
        /// The chats list: one row per person I have exchanged messages with, newest first.
        /// Works the same for teachers and students: the user comes from the token only.
        /// GET /api/chat/conversations?page=1&amp;pageSize=20
        /// </summary>
        [HttpGet("conversations")]
        public async Task<IActionResult> GetConversations(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var me = CurrentUserId;
            if (me == 0)
                return Unauthorized(new { message = "Invalid token: user id claim is missing." });

            if (page < 1)
                return BadRequest(new { message = "page must be 1 or greater." });

            if (pageSize < 1 || pageSize > MaxConversationsPageSize)
                return BadRequest(new { message = $"pageSize must be between 1 and {MaxConversationsPageSize}." });

            // Messages I sent: one group per receiver.
            var sent = await _context.ChatMessages.AsNoTracking()
                .Where(m => m.SenderId == me)
                .GroupBy(m => m.ReceiverId)
                .Select(g => new
                {
                    OtherId = g.Key,
                    LastCreatedAt = g.Max(m => m.CreatedAt),
                    LastId = g.Max(m => m.Id)
                })
                .ToListAsync();

            // Messages sent to me: one group per sender, with how many are still unread.
            var received = await _context.ChatMessages.AsNoTracking()
                .Where(m => m.ReceiverId == me)
                .GroupBy(m => m.SenderId)
                .Select(g => new
                {
                    OtherId = g.Key,
                    LastCreatedAt = g.Max(m => m.CreatedAt),
                    LastId = g.Max(m => m.Id),
                    Unread = g.Count(m => !m.IsRead)
                })
                .ToListAsync();

            // Merge both directions into one entry per other person.
            // The newest message of a pair is the one with the highest id.
            var rows = new Dictionary<int, (DateTime LastCreatedAt, int LastId, int Unread)>();

            foreach (var s in sent)
                rows[s.OtherId] = (s.LastCreatedAt, s.LastId, 0);

            foreach (var r in received)
            {
                if (rows.TryGetValue(r.OtherId, out var existing))
                {
                    var lastCreatedAt = r.LastId > existing.LastId ? r.LastCreatedAt : existing.LastCreatedAt;
                    rows[r.OtherId] = (lastCreatedAt, Math.Max(r.LastId, existing.LastId), r.Unread);
                }
                else
                {
                    rows[r.OtherId] = (r.LastCreatedAt, r.LastId, r.Unread);
                }
            }

            // Newest last message first, then paginate.
            var offset = (int)Math.Min((long)(page - 1) * pageSize, rows.Count);

            var pageRows = rows
                .OrderByDescending(r => r.Value.LastCreatedAt)
                .ThenByDescending(r => r.Value.LastId)
                .Skip(offset)
                .Take(pageSize)
                .ToList();

            if (pageRows.Count == 0)
                return Ok(new List<ChatConversationDto>());

            var lastIds = pageRows.Select(r => r.Value.LastId).ToList();
            var otherIds = pageRows.Select(r => r.Key).ToList();

            // Only messages I take part in, even though the ids already come from my own groups.
            var lastMessages = await _context.ChatMessages.AsNoTracking()
                .Where(m => lastIds.Contains(m.Id) && (m.SenderId == me || m.ReceiverId == me))
                .ToDictionaryAsync(m => m.Id);

            var users = await _context.Users.AsNoTracking()
                .Where(u => otherIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName, u.Role })
                .ToDictionaryAsync(u => u.Id);

            var result = new List<ChatConversationDto>();

            foreach (var row in pageRows)
            {
                if (!lastMessages.TryGetValue(row.Value.LastId, out var last))
                    continue;

                users.TryGetValue(row.Key, out var other);

                result.Add(new ChatConversationDto
                {
                    OtherUserId = row.Key,
                    Name = other?.FullName ?? string.Empty,
                    Role = other?.Role ?? string.Empty,
                    LastMessage = new ConversationLastMessageDto
                    {
                        Id = last.Id,
                        Type = last.Type,
                        Text = last.Text,
                        IsMine = last.SenderId == me,
                        // Stored as Qatar local time (UTC+3); this endpoint returns UTC (ends with Z).
                        CreatedAt = DateTime.SpecifyKind(last.CreatedAt.AddHours(-3), DateTimeKind.Utc)
                    },
                    UnreadCount = row.Value.Unread
                });
            }

            return Ok(result);
        }
    }
}