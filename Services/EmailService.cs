using System.Net;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace QatarLearningBackend.Services
{
    public class EmailService : IEmailService
    {
        private readonly EmailSettings _settings;

        public EmailService(IOptions<EmailSettings> options)
        {
            _settings = options.Value;
        }

        public async Task SendPasswordResetOtpAsync(
            string toEmail,
            string fullName,
            string otp,
            int validMinutes)
        {
            var safeName = WebUtility.HtmlEncode(fullName);

            var html =
                $@"<div style=""font-family:Arial,sans-serif;max-width:480px;margin:auto"">
                    <h2>Reset your password</h2>
                    <p>Hello {safeName},</p>
                    <p>Use this code to reset your password:</p>
                    <p style=""font-size:32px;font-weight:bold;letter-spacing:6px"">{otp}</p>
                    <p>This code expires in {validMinutes} minutes.</p>
                    <p>If you did not request this, you can ignore this email.</p>
                   </div>";

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.FromName, _settings.FromEmail));
            message.To.Add(MailboxAddress.Parse(toEmail));
            message.Subject = "Your password reset code";
            message.Body = new BodyBuilder { HtmlBody = html }.ToMessageBody();

            var security =
                _settings.Port == 465 ? SecureSocketOptions.SslOnConnect :
                _settings.EnableSsl ? SecureSocketOptions.StartTls :
                SecureSocketOptions.None;

            using var client = new SmtpClient();

            // macOS often cannot complete the online certificate revocation
            // check for smtp.gmail.com. The certificate chain and host name
            // are still validated; only the revocation lookup is skipped.
            client.CheckCertificateRevocation = false;

            // Fail fast (20 s) instead of hanging ~2 minutes when the host
            // blocks outbound SMTP.
            client.Timeout = 20000;

            await client.ConnectAsync(_settings.Host, _settings.Port, security);
            await client.AuthenticateAsync(_settings.Username, _settings.Password);
            await client.SendAsync(message);
            await client.DisconnectAsync(true);
        }
    }
}