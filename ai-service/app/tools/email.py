"""Email tool — SMTP via env config; sending requires an approved approval.

Rules (docs/api/01-rest-api-contracts.md §13.1):

- Sending email ALWAYS requires a human approval in v1. The executor
  enforces this; this module only sends when called with an approval id
  that the executor has already verified against the execution's
  approved-approval set (issued by the .NET API, the approval authority).
- No SMTP host configured → the tool honestly reports unavailable; it
  never pretends to send.
- Recipients, subject, and body are validated here; no secrets are ever
  placed in an email body by this module.

SMTP is stdlib ``smtplib``; tests inject a fake client factory.
"""

from __future__ import annotations

import re
import smtplib
from email.message import EmailMessage
from typing import Callable, Protocol

from pydantic import BaseModel, Field

from app.config import Settings

_EMAIL_RE = re.compile(r"^[^@\s]+@[^@\s]+\.[^@\s]+$")
MAX_RECIPIENTS = 10
MAX_BODY_CHARS = 200_000


class EmailUnavailableError(RuntimeError):
    """Raised when email cannot be sent (no SMTP configured / SMTP down)."""


class EmailValidationError(ValueError):
    """Raised when the email request itself is invalid."""


class EmailSendRequest(BaseModel):
    """Validated email-send request (from the agent's tool call)."""

    to: list[str] = Field(min_length=1, max_length=MAX_RECIPIENTS)
    subject: str = Field(min_length=1, max_length=500)
    body: str = Field(min_length=1, max_length=MAX_BODY_CHARS)
    approval_id: str = Field(min_length=1)


class EmailSendResult(BaseModel):
    """Result of a send. ``sent`` is False on any failure — never faked."""

    sent: bool
    recipients: list[str] = Field(default_factory=list)
    error: str | None = None


class SmtpClientFactory(Protocol):
    """Factory returning an SMTP client (real ``smtplib.SMTP`` or a test fake)."""

    def __call__(self, host: str, port: int) -> object: ...


def validate_email_request(payload: dict) -> EmailSendRequest:
    """Validate + normalise an email tool-call payload."""
    request = EmailSendRequest.model_validate(payload)
    bad = [addr for addr in request.to if not _EMAIL_RE.match(addr.strip())]
    if bad:
        raise EmailValidationError(f"Invalid recipient email address(es): {', '.join(bad)}.")
    request.to = [addr.strip().lower() for addr in request.to]
    return request


def _default_smtp_client(host: str, port: int) -> smtplib.SMTP:
    return smtplib.SMTP(host, port, timeout=30)


def send_email(
    request: EmailSendRequest,
    settings: Settings,
    smtp_client_factory: Callable[[str, int], object] | None = None,
) -> EmailSendResult:
    """Send one email via SMTP. Raises :class:`EmailUnavailableError` when
    SMTP is not configured or the send fails."""
    if not settings.smtp_host:
        raise EmailUnavailableError(
            "Email is not configured (NEXUS_SMTP_HOST is empty). "
            "No email was sent."
        )
    from_address = settings.smtp_from_address or settings.smtp_username
    if not from_address:
        raise EmailUnavailableError(
            "Email sender is not configured (NEXUS_SMTP_FROM_ADDRESS / "
            "NEXUS_SMTP_USERNAME). No email was sent."
        )
    message = EmailMessage()
    message["From"] = from_address
    message["To"] = ", ".join(request.to)
    message["Subject"] = request.subject
    message.set_content(request.body)

    factory = smtp_client_factory or _default_smtp_client
    try:
        client = factory(settings.smtp_host, settings.smtp_port)
        try:
            if settings.smtp_use_tls and hasattr(client, "starttls"):
                client.starttls()  # type: ignore[attr-defined]
            if settings.smtp_username and hasattr(client, "login"):
                client.login(settings.smtp_username, settings.smtp_password)  # type: ignore[attr-defined]
            client.send_message(message)  # type: ignore[attr-defined]
        finally:
            if hasattr(client, "quit"):
                client.quit()  # type: ignore[attr-defined]
    except (smtplib.SMTPException, OSError) as exc:
        raise EmailUnavailableError(f"SMTP send failed: {exc}") from exc
    return EmailSendResult(sent=True, recipients=list(request.to))
