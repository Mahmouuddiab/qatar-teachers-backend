using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace QatarLearningBackend.Models
{
    /// <summary>One chat message between a student and a teacher.</summary>
    public class ChatMessage
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int SenderId { get; set; }

        [ForeignKey("SenderId")]
        public User? Sender { get; set; }

        [Required]
        public int ReceiverId { get; set; }

        [ForeignKey("ReceiverId")]
        public User? Receiver { get; set; }

        /// <summary>See ChatMessageTypes: text, image, video, location, voice.</summary>
        [Required, MaxLength(20)]
        public string Type { get; set; } = ChatMessageTypes.Text;

        /// <summary>The text itself, or an optional caption (media) / label (location).</summary>
        [MaxLength(4000)]
        public string? Text { get; set; }

        /// <summary>Relative path of the uploaded file, e.g. /uploads/chat/abc123.jpg</summary>
        [MaxLength(300)]
        public string? MediaPath { get; set; }

        /// <summary>Length in seconds for voice / video messages (sent by the app).</summary>
        public int? DurationSeconds { get; set; }

        public double? Latitude { get; set; }
        public double? Longitude { get; set; }

        /// <summary>True once the receiver has fetched this message.</summary>
        public bool IsRead { get; set; }

        /// <summary>Qatar local time (UTC+3), same convention as the rest of the API.</summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow.AddHours(3);
    }

    public static class ChatMessageTypes
    {
        public const string Text = "text";
        public const string Image = "image";
        public const string Video = "video";
        public const string Location = "location";
        public const string Voice = "voice";

        public static readonly string[] All = { Text, Image, Video, Location, Voice };

        public static bool IsValid(string? type) =>
            type != null && Array.IndexOf(All, type) >= 0;
    }
}