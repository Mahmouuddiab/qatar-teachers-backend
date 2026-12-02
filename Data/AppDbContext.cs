using Microsoft.EntityFrameworkCore;
using QatarLearningBackend.Models;

namespace QatarLearningBackend.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<User> Users => Set<User>();
        public DbSet<TeacherProfile> TeacherProfiles => Set<TeacherProfile>();
        public DbSet<Booking> Bookings => Set<Booking>();
        public DbSet<TeacherAvailability> TeacherAvailabilities => Set<TeacherAvailability>();
        public DbSet<Course> Courses => Set<Course>();
        public DbSet<Notification> Notifications => Set<Notification>();
        public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();
        public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
        public DbSet<PasswordResetOtp> PasswordResetOtps => Set<PasswordResetOtp>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<User>()
                .HasIndex(u => u.Email)
                .IsUnique();

            modelBuilder.Entity<User>()
                .HasIndex(u => u.PhoneNumber)
                .IsUnique();

            modelBuilder.Entity<TeacherAvailability>()
                .HasIndex(a => new { a.TeacherId, a.IsRecurring, a.DayOfWeek, a.Date });

            // Optional: one profile per teacher
            modelBuilder.Entity<TeacherProfile>()
                .HasIndex(p => p.UserId)
                .IsUnique();

            // Courses: fast lookups by teacher and by subject (student browsing)
            modelBuilder.Entity<Course>()
                .HasIndex(c => c.TeacherId);

            modelBuilder.Entity<Course>()
                .HasIndex(c => c.Subject);

            // Bookings: link back to the course they were made for
            modelBuilder.Entity<Booking>()
                .HasIndex(b => b.CourseId);

            // Notifications: fast "my notifications / unread count" lookups
            modelBuilder.Entity<Notification>()
                .HasIndex(n => new { n.UserId, n.IsRead, n.CreatedAt });

            // Deleting a booking keeps the notification, it just loses the link
            modelBuilder.Entity<Notification>()
                .HasOne(n => n.Booking)
                .WithMany()
                .HasForeignKey(n => n.BookingId)
                .OnDelete(DeleteBehavior.SetNull);

            // Device tokens: a token belongs to exactly one user; fast lookup of a user's devices
            modelBuilder.Entity<DeviceToken>()
                .HasIndex(d => d.Token)
                .IsUnique();

            modelBuilder.Entity<DeviceToken>()
                .HasIndex(d => d.UserId);

            // Chat: fast conversation lookups in both directions (me -> other, other -> me)
            modelBuilder.Entity<ChatMessage>()
                .HasIndex(m => new { m.SenderId, m.ReceiverId });

            modelBuilder.Entity<ChatMessage>()
                .HasIndex(m => new { m.ReceiverId, m.SenderId });

            // Password reset: fast lookup of a user's latest codes
            modelBuilder.Entity<PasswordResetOtp>()
                .HasIndex(p => new { p.UserId, p.CreatedAt });

            modelBuilder.Entity<PasswordResetOtp>()
                .HasOne<User>()
                .WithMany()
                .HasForeignKey(p => p.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}