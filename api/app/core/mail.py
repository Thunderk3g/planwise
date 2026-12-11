"""Plain-text email over any SMTP server (optional; architecture.md 6.2).

Emails never include description or comment text (A13).
"""

from __future__ import annotations

import contextlib
import logging
import smtplib
import ssl
from email.message import EmailMessage
from email.utils import formatdate, make_msgid

from app.config import Settings

logger = logging.getLogger("planwise.mail")
TIMEOUT_SECONDS = 15


class MailNotConfiguredError(RuntimeError):
    pass


class MailConnectionError(RuntimeError):
    """Login or connection problem: stop the batch (architecture.md 6.2)."""


def build_message(
    settings: Settings, to: str, subject: str, body: str, *, message_id: str | None = None
) -> EmailMessage:
    message = EmailMessage()
    message["From"] = settings.smtp_from
    message["To"] = to
    message["Subject"] = subject
    message["Date"] = formatdate(localtime=False)
    domain = settings.planwise_domain or "planwise.local"
    message["Message-ID"] = f"<{message_id}@{domain}>" if message_id else make_msgid(domain=domain)
    message["Auto-Submitted"] = "auto-generated"
    message.set_content(
        body
        + "\n\n-- \nSent by Planwise, built by Wisp-tech. Change your email settings in Planwise.\n"
    )
    return message


class Mailer:
    """One SMTP connection for a batch of messages."""

    def __init__(self, settings: Settings) -> None:
        if not settings.smtp_configured:
            raise MailNotConfiguredError("SMTP is not configured")
        self.settings = settings
        self.smtp: smtplib.SMTP | None = None

    def __enter__(self) -> Mailer:
        s = self.settings
        try:
            if s.smtp_security == "tls":
                self.smtp = smtplib.SMTP_SSL(
                    s.smtp_host,
                    s.smtp_port,
                    timeout=TIMEOUT_SECONDS,
                    context=ssl.create_default_context(),
                )
            else:
                self.smtp = smtplib.SMTP(s.smtp_host, s.smtp_port, timeout=TIMEOUT_SECONDS)
                if s.smtp_security == "starttls":
                    self.smtp.starttls(context=ssl.create_default_context())
            if s.smtp_username:
                self.smtp.login(s.smtp_username, s.smtp_password.get_secret_value())
        except (OSError, smtplib.SMTPException) as exc:
            raise MailConnectionError(f"{type(exc).__name__}: {exc}") from exc
        return self

    def send(self, message: EmailMessage) -> None:
        assert self.smtp is not None
        self.smtp.send_message(message)

    def __exit__(self, *_: object) -> None:
        if self.smtp is not None:
            with contextlib.suppress(OSError, smtplib.SMTPException):
                self.smtp.quit()


def send_one(settings: Settings, to: str, subject: str, body: str) -> bool:
    """Send a single message now. Returns False (and logs) on any failure."""
    if not settings.smtp_configured:
        return False
    try:
        with Mailer(settings) as mailer:
            mailer.send(build_message(settings, to, subject, body))
    except (MailConnectionError, OSError, smtplib.SMTPException) as exc:
        logger.warning("email not sent", extra={"error": str(exc)[:300]})
        return False
    return True
