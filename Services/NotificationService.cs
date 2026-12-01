using System.Globalization;
using Microsoft.EntityFrameworkCore;
using QatarLearningBackend.Data;
using QatarLearningBackend.Models;

namespace QatarLearningBackend.Services;

public sealed class NotificationService : INotificationService
{
    // Same limits as the Notification model.
    private const int MaxTitleLength = 150;
    private const int MaxBodyLength = 500;

    private readonly AppDbContext _context;

    public NotificationService(AppDbContext context)
    {
        _context = context;
    }

    public async Task<Notification> BookingRequestedAsync(Booking booking)
    {
        var studentName = await GetNameAsync(booking.StudentId);

        var notification = new Notification
        {
            UserId = booking.TeacherId,
            Type = NotificationTypes.BookingRequested,
            Title = "طلب حجز جديد",
            Body =
                $"{studentName} طلب حجز حصة {booking.Subject} بتاريخ {Format(booking.SessionDate)}",
            Booking = booking,
            IsRead = false,
            CreatedAt = QatarNow
        };

        _context.Notifications.Add(notification);

        return notification;
    }

    public async Task<Notification> BookingDecisionAsync(
        Booking booking,
        bool accepted)
    {
        var teacherName = await GetNameAsync(booking.TeacherId);

        var notification = accepted
            ? new Notification
            {
                UserId = booking.StudentId,
                Type = NotificationTypes.BookingConfirmed,
                Title = "تم تأكيد حجزك",
                Body =
                    $"أكد الأستاذ {teacherName} حجزك لحصة {booking.Subject} بتاريخ {Format(booking.SessionDate)}",
                Booking = booking,
                IsRead = false,
                CreatedAt = QatarNow
            }
            : new Notification
            {
                UserId = booking.StudentId,
                Type = NotificationTypes.BookingRejected,
                Title = "تم رفض طلب الحجز",
                Body =
                    $"اعتذر الأستاذ {teacherName} عن حصة {booking.Subject} بتاريخ {Format(booking.SessionDate)}",
                Booking = booking,
                IsRead = false,
                CreatedAt = QatarNow
            };

        _context.Notifications.Add(notification);

        return notification;
    }

    public async Task<Notification> BookingCancelledByStudentAsync(
        Booking booking)
    {
        var studentName = await GetNameAsync(booking.StudentId);

        var notification = new Notification
        {
            UserId = booking.TeacherId,
            Type = NotificationTypes.BookingCancelled,
            Title = "تم إلغاء حجز",
            Body =
                $"ألغى الطالب {studentName} حجز حصة {booking.Subject} بتاريخ {Format(booking.SessionDate)}",
            Booking = booking,
            IsRead = false,
            CreatedAt = QatarNow
        };

        _context.Notifications.Add(notification);

        return notification;
    }

    public async Task<Notification> SessionCompletedAsync(Booking booking)
    {
        var teacherName = await GetNameAsync(booking.TeacherId);

        var notification = new Notification
        {
            UserId = booking.StudentId,
            Type = NotificationTypes.SessionCompleted,
            Title = "اكتملت الحصة",
            Body =
                $"تم تسجيل حصة {booking.Subject} مع الأستاذ {teacherName} كمكتملة",
            Booking = booking,
            IsRead = false,
            CreatedAt = QatarNow
        };

        _context.Notifications.Add(notification);

        return notification;
    }

    public async Task<Notification> NewChatMessageAsync(ChatMessage message)
    {
        var senderName = await GetNameAsync(message.SenderId);

        var notification = new Notification
        {
            UserId = message.ReceiverId,
            SenderId = message.SenderId,
            Type = NotificationTypes.NewMessage,
            Title = Truncate($"رسالة جديدة من {senderName}", MaxTitleLength),
            Body = Truncate(DescribeMessage(message), MaxBodyLength),
            IsRead = false,
            CreatedAt = QatarNow
        };

        _context.Notifications.Add(notification);

        return notification;
    }

    private static string DescribeMessage(ChatMessage message)
    {
        if (message.Type == ChatMessageTypes.Text)
            return message.Text ?? string.Empty;

        var label = message.Type switch
        {
            ChatMessageTypes.Image => "📷 صورة",
            ChatMessageTypes.Video => "🎥 فيديو",
            ChatMessageTypes.Voice => "🎤 رسالة صوتية",
            ChatMessageTypes.Location => "📍 موقع",
            _ => "رسالة"
        };

        // Add the caption / location label if there is one.
        return string.IsNullOrEmpty(message.Text)
            ? label
            : $"{label}: {message.Text}";
    }

    private static string Truncate(string value, int max)
    {
        if (value.Length <= max)
            return value;

        var end = max - 1;
        if (char.IsHighSurrogate(value[end - 1]))
            end--; // don't cut an emoji in half

        return value[..end] + "…";
    }

    private async Task<string> GetNameAsync(int userId)
    {
        return await _context.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.FullName)
            .FirstOrDefaultAsync() ?? string.Empty;
    }

    private static DateTime QatarNow =>
        DateTime.UtcNow.AddHours(3);

    private static string Format(DateTime date)
    {
        return date.ToString(
            "yyyy-MM-dd HH:mm",
            CultureInfo.InvariantCulture);
    }
}