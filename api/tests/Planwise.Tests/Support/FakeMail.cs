using MailKit.Net.Smtp;
using MimeKit;
using Planwise.Config;
using Planwise.Core;
using Planwise.Jobs;

namespace Planwise.Tests.Support;

/// <summary>Stands in for the SMTP server; records what would have been sent.</summary>
public sealed class FakeMail : IDisposable
{
    public List<MimeMessage> Sent { get; } = [];
    public HashSet<string> FailFor { get; } = [];
    public bool RefuseConnection { get; set; }
    /// <summary>After this many messages the connection is lost (every later send fails).</summary>
    public int? DropAfter { get; set; }
    private readonly Func<Settings, CancellationToken, Task<IMailSender>> _previous;

    public FakeMail()
    {
        _previous = MailTransport.Connect;
        MailTransport.Connect = (_, _) =>
        {
            if (RefuseConnection)
                throw new Mail.MailConnectionException("SocketException: connection refused", new IOException("refused"));
            return Task.FromResult<IMailSender>(new Sender(this));
        };
    }

    public void Dispose() => MailTransport.Connect = _previous;

    private sealed class Sender(FakeMail owner) : IMailSender
    {
        public Task SendAsync(MimeMessage message, CancellationToken ct = default)
        {
            var to = message.To.Mailboxes.First();
            if (owner.DropAfter is { } limit && owner.Sent.Count >= limit)
                throw new MailKit.ServiceNotConnectedException("connection lost");
            if (owner.FailFor.Contains(to.Address))
                throw new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, to, "no such user");
            owner.Sent.Add(message);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
