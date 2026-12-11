using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Planwise.Config;

namespace Planwise.Core;

/// <summary>
/// Plain-text email over any SMTP server (optional; architecture.md 6.2).
/// Emails never include description or comment text (A13).
/// </summary>
public static class Mail
{
    public const int TimeoutMilliseconds = 15_000;

    public sealed class MailNotConfiguredException() : Exception("SMTP is not configured");

    /// <summary>Login or connection problem: stop the batch (architecture.md 6.2).</summary>
    public sealed class MailConnectionException(string message, Exception inner) : Exception(message, inner);

    public static MimeMessage BuildMessage(Settings settings, string to, string subject, string body, string? messageId = null)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(settings.SmtpFrom));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Date = DateTimeOffset.UtcNow;
        var domain = string.IsNullOrEmpty(settings.Domain) ? "planwise.local" : settings.Domain;
        message.MessageId = messageId is not null ? $"{messageId}@{domain}" : MimeKit.Utils.MimeUtils.GenerateMessageId(domain);
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Body = new TextPart("plain")
        {
            Text = body + "\n\n-- \nSent by Planwise, built by Wisp-tech. Change your email settings in Planwise.\n",
        };
        return message;
    }

    /// <summary>One SMTP connection for a batch of messages.</summary>
    public sealed class Mailer : IAsyncDisposable
    {
        private readonly Settings _settings;
        private readonly SmtpClient _client = new() { Timeout = TimeoutMilliseconds };

        private Mailer(Settings settings) => _settings = settings;

        public static async Task<Mailer> ConnectAsync(Settings settings, CancellationToken ct = default)
        {
            if (!settings.SmtpConfigured) throw new MailNotConfiguredException();
            var mailer = new Mailer(settings);
            try
            {
                var options = settings.SmtpSecurity switch
                {
                    "tls" => SecureSocketOptions.SslOnConnect,
                    "starttls" => SecureSocketOptions.StartTls,
                    _ => SecureSocketOptions.None,
                };
                await mailer._client.ConnectAsync(settings.SmtpHost, settings.SmtpPort, options, ct);
                if (settings.SmtpUsername.Length > 0)
                    await mailer._client.AuthenticateAsync(settings.SmtpUsername, settings.SmtpPassword, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await mailer.DisposeAsync();
                throw new MailConnectionException($"{ex.GetType().Name}: {ex.Message}", ex);
            }
            return mailer;
        }

        public Task SendAsync(MimeMessage message, CancellationToken ct = default) => _client.SendAsync(new MailKit.SendRequest(message), ct);

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_client.IsConnected) await _client.DisconnectAsync(true);
            }
            catch (Exception) { /* best effort */ }
            _client.Dispose();
        }
    }

    /// <summary>Send a single message now. Returns false (and logs) on any failure.</summary>
    public static async Task<bool> SendOneAsync(Settings settings, ILogger log, string to, string subject, string body)
    {
        if (!settings.SmtpConfigured) return false;
        try
        {
            await using var mailer = await Mailer.ConnectAsync(settings);
            await mailer.SendAsync(BuildMessage(settings, to, subject, body));
        }
        catch (Exception ex)
        {
            var text = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
            log.LogWarning("email not sent: {Error}", text);
            return false;
        }
        return true;
    }
}
