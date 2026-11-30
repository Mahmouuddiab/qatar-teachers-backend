using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace QatarLearningBackend.DTOs
{
    /// <summary>
    /// Send a message. Sent as multipart/form-data so one endpoint handles every type:
    ///   text      -> receiverId, type=text, text
    ///   image     -> receiverId, type=image, file            (text = optional caption)
    ///   video     -> receiverId, type=video, file            (durationSeconds, text optional)
    ///   voice     -> receiverId, type=voice, file            (durationSeconds optional)
    ///   location  -> receiverId, type=location, latitude, longitude   (text = optional label)
    /// </summary>
    public class SendChatMessageForm
    {
        /// <summary>User Id of the other side (a teacher if you are a student, and vice versa).</summary>
        public int ReceiverId { get; set; }

        /// <summary>text, image, video, location or voice.</summary>
        [Required, MaxLength(20)]
        public string Type { get; set; } = string.Empty;

        [MaxLength(4000)]
        public string? Text { get; set; }

        [Range(-90, 90)]
        public double? Latitude { get; set; }

        [Range(-180, 180)]
        public double? Longitude { get; set; }

        [Range(0, 86400)]
        public int? DurationSeconds { get; set; }

        /// <summary>The image / video / voice file.</summary>
        public IFormFile? File { get; set; }
    }

    public class ChatMessageDto
    {
        public int Id { get; set; }
        public int SenderId { get; set; }
        public int ReceiverId { get; set; }

        /// <summary>true when the logged-in user sent it (use it to put the bubble left/right).</summary>
        public bool IsMine { get; set; }

        public string Type { get; set; } = string.Empty;
        public string? Text { get; set; }

        /// <summary>Full URL of the image / video / voice file (null for text and location).</summary>
        public string? MediaUrl { get; set; }

        public int? DurationSeconds { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public bool IsRead { get; set; }

        /// <summary>Qatar local time.</summary>
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>One row of the chats list (GET /api/chat/conversations).</summary>
    public class ChatConversationDto
    {
        /// <summary>The other person's user id: use it as receiverId (send) and otherUserId (messages).</summary>
        public int OtherUserId { get; set; }

        public string Name { get; set; } = string.Empty;

        /// <summary>Teacher or Student.</summary>
        public string Role { get; set; } = string.Empty;

        public ConversationLastMessageDto LastMessage { get; set; } = new();

        /// <summary>Messages from the other person to me that are not read yet.</summary>
        public int UnreadCount { get; set; }
    }

    public class ConversationLastMessageDto
    {
        public int Id { get; set; }

        /// <summary>text, image, video, location or voice.</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>The text, or a caption / label. Can be null for non-text messages.</summary>
        public string? Text { get; set; }

        public bool IsMine { get; set; }

        /// <summary>UTC, ISO 8601 (ends with Z).</summary>
        public DateTime CreatedAt { get; set; }
    }
}