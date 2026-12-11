using MimeKit;
using Planwise.Config;
using Planwise.Core;

namespace Planwise.Jobs;

/// <summary>One open SMTP connection for a batch of messages.</summary>
public interface IMailSender : IAsyncDisposable
{
    Task SendAsync(MimeMessage message, CancellationToken ct = default);
}

/// <summary>
/// The way out for every email Planwise sends. Tests replace <see cref="Connect"/> with a fake
/// (the Python tests patched smtplib.SMTP the same way).
/// </summary>
public static class MailTransport
{
    private sealed class SmtpSender(Mail.Mailer mailer) : IMailSender
    {
        public Task SendAsync(MimeMessage message, CancellationToken ct = default) => mailer.SendAsync(message, ct);
        public ValueTask DisposeAsync() => mailer.DisposeAsync();
    }

    /// <summary>Opens a connection; throws <see cref="Mail.MailConnectionException"/> on login or connection problems.</summary>
    public static Func<Settings, CancellationToken, Task<IMailSender>> Connect { get; set; } = DefaultConnect;

    public static async Task<IMailSender> DefaultConnect(Settings settings, CancellationToken ct) =>
        new SmtpSender(await Mail.Mailer.ConnectAsync(settings, ct));

    /// <summary>
    /// True when the exception means the connection itself is gone (stop the batch), as
    /// opposed to one message being refused (retry that message later).
    /// </summary>
    public static bool IsConnectionLost(Exception ex) =>
        ex is MailKit.ServiceNotConnectedException or MailKit.Net.Smtp.SmtpProtocolException or IOException
            or Mail.MailConnectionException or System.Net.Sockets.SocketException;

    /// <summary>Send a single message now. Returns false (and logs) on any failure.</summary>
    public static async Task<bool> SendOneAsync(Settings settings, ILogger log, string to, string subject, string body)
    {
        if (!settings.SmtpConfigured) return false;
        try
        {
            await using var sender = await Connect(settings, CancellationToken.None);
            await sender.SendAsync(Mail.BuildMessage(settings, to, subject, body));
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
