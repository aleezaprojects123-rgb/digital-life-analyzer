"""Sending email.

Three mailers share one interface:

* `SmtpMailer` really sends, through the SMTP server named in `.env` (`SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`,
  `SMTP_PASSWORD`, `SMTP_FROM`). It is used as soon as `SMTP_HOST` and `SMTP_FROM` are set.
* `BrevoMailer` sends the same messages over HTTPS through Brevo's transactional email API. It is used when
  `BREVO_API_KEY` and `SMTP_FROM` are set, and takes the place of SMTP. (Some hosts block the SMTP ports.)
* `LogMailer` is the development stand-in used without SMTP settings. It prints the password reset link in the server
  log. It NEVER prints a tracking code and can not send one: a code that shows up in a log is not a second factor.

Nothing here logs a code, a password or a server answer that could hold one. The one part of an answer that is
logged is Brevo's error code and message, with addresses, links, long numbers and the API key removed.
"""

import http.client
import json
import logging
import re
import smtplib
import ssl
import sys
import urllib.error
import urllib.request
from email.message import EmailMessage
from email.utils import parseaddr
from typing import Protocol

from fastapi import Depends

from .config import Settings, get_settings

log = logging.getLogger("dla.mailer")

SMTP_TIMEOUT_SECONDS = 10
BREVO_URL = "https://api.brevo.com/v3/smtp/email"
HTTP_TIMEOUT_SECONDS = 10
SSL_PORT = 465  # this port speaks TLS from the first byte; every other port must upgrade with STARTTLS
MAX_ERROR_BODY_BYTES = 4096
MAX_ERROR_TEXT = 200  # for each of the provider's "code" and "message"
# Never logged even if the provider repeats them: email addresses, links, and codes or other long numbers.
_PRIVATE = re.compile(r"[^\s@<>\"']+@[^\s@<>\"']+|https?://\S+|\d(?:[ -]?\d){5,}")

# What the person asked for, in the words of the email.
CODE_PURPOSES = {
    "stop": "STOP website recording",
    "start": "START website recording again",
    "sign_out": "SIGN OUT of the browser extension",
}


class MailError(Exception):
    """The email was not sent. The message never holds the code, the password or the server's answer."""


def _show_in_server_log() -> None:
    """uvicorn only shows its own loggers, so give this one a handler (once) to make the link appear."""
    if not log.handlers:
        handler = logging.StreamHandler(sys.stderr)
        handler.setFormatter(logging.Formatter("%(levelname)s:     %(name)s: %(message)s"))
        log.addHandler(handler)
    log.setLevel(logging.INFO)


class Mailer(Protocol):
    #: False when this mailer can not send tracking codes.
    can_send_codes: bool

    def send_password_reset(self, to: str, link: str, valid_minutes: int) -> None: ...

    def send_tracking_code(self, to: str, code: str, action: str, valid_minutes: int) -> None: ...


class LogMailer:
    """MOCK: prints the reset link instead of emailing it. For development only."""

    can_send_codes = False

    def send_password_reset(self, to: str, link: str, valid_minutes: int) -> None:
        _show_in_server_log()
        log.info(
            "MOCK MAILER (no email is sent). Password reset link for %s, valid %d minutes, works once: %s",
            to,
            valid_minutes,
            link,
        )

    def send_tracking_code(self, to: str, code: str, action: str, valid_minutes: int) -> None:
        raise MailError("no email server is configured")  # never printed, so never sent this way


class SmtpMailer:
    """Sends real email. The connection is always encrypted before the login is sent."""

    can_send_codes = True

    def __init__(self, settings: Settings):
        self._host = settings.smtp_host.strip()
        self._port = settings.smtp_port
        self._username = settings.smtp_username.strip()
        self._password = settings.smtp_password
        self._sender = settings.smtp_from.strip()

    def send_password_reset(self, to: str, link: str, valid_minutes: int) -> None:
        self._send(
            to,
            "Reset your Digital Life Analyzer password",
            f"Use this link to set a new password. It works once and for {valid_minutes} minutes:\n\n{link}\n\n"
            "If you did not ask for this, you can ignore this email.\n",
        )

    def send_tracking_code(self, to: str, code: str, action: str, valid_minutes: int) -> None:
        self._send(
            to,
            "Your Digital Life Analyzer code",
            f"Someone asked to {CODE_PURPOSES[action]} with your account.\n\n"
            f"Code: {code}\n\n"
            f"It works once and for {valid_minutes} minutes. If you did not ask for this, do not share the code; "
            "nothing changes without it.\n",
        )

    def _send(self, to: str, subject: str, body: str) -> None:
        message = EmailMessage()
        message["From"] = self._sender
        message["To"] = to
        message["Subject"] = subject
        message.set_content(body)
        try:
            context = ssl.create_default_context()  # checks the server's certificate and name
            if self._port == SSL_PORT:
                server = smtplib.SMTP_SSL(self._host, self._port, timeout=SMTP_TIMEOUT_SECONDS, context=context)
            else:
                server = smtplib.SMTP(self._host, self._port, timeout=SMTP_TIMEOUT_SECONDS)
            with server:
                if self._port != SSL_PORT:
                    server.starttls(context=context)  # raises if the server can not encrypt: nothing is sent in clear
                if self._username:
                    server.login(self._username, self._password)
                server.send_message(message)
        except (OSError, smtplib.SMTPException) as error:
            # The kind of failure only: the server's answer can repeat the message.
            raise MailError(type(error).__name__) from None


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    """A redirect is an error: the API key must only ever go to the address above."""

    def redirect_request(self, *args, **kwargs):
        return None


def _post_json(url: str, headers: dict[str, str], payload: dict) -> None:
    """POST over HTTPS (certificate and name are checked). Raises on any failure. The tests replace this."""
    request = urllib.request.Request(url, data=json.dumps(payload).encode("utf-8"), headers=headers, method="POST")
    opener = urllib.request.build_opener(urllib.request.HTTPSHandler(context=ssl.create_default_context()), _NoRedirect)
    with opener.open(request, timeout=HTTP_TIMEOUT_SECONDS) as response:
        response.read()


def _safe_text(value: object, secrets: tuple[str, ...]) -> str:
    """One line of the provider's text with anything private removed, then trimmed."""
    if not isinstance(value, str):
        return ""
    for secret in secrets:
        if secret:
            value = re.sub(re.escape(secret), "[hidden]", value, flags=re.IGNORECASE)
    value = _PRIVATE.sub("[hidden]", value)
    value = "".join(c if c.isprintable() else " " for c in value)  # no extra log lines
    return " ".join(value.split())[:MAX_ERROR_TEXT]


def _log_refusal(error: urllib.error.HTTPError, secrets: tuple[str, ...]) -> None:
    """Log the HTTP status and, if the answer is JSON with them, the provider's error code and message."""
    try:
        body = json.loads(error.read(MAX_ERROR_BODY_BYTES))
    except Exception:  # no body, not JSON or unreadable: the status alone is logged
        body = None
    if not isinstance(body, dict):
        body = {}
    _show_in_server_log()
    log.warning(
        "Brevo refused the email: HTTP %d, code=%r, message=%r",
        error.code,
        _safe_text(body.get("code"), secrets),
        _safe_text(body.get("message"), secrets),
    )


class BrevoMailer(SmtpMailer):
    """Same messages as SmtpMailer, sent over HTTPS through Brevo. Only the sending differs."""

    def __init__(self, settings: Settings):
        self._api_key = settings.brevo_api_key.strip()
        name, address = parseaddr(settings.smtp_from.strip())  # "Name <a@b.c>" or just "a@b.c"
        self._sender = {"email": address, **({"name": name} if name else {})}

    def _send(self, to: str, subject: str, body: str) -> None:
        headers = {"api-key": self._api_key, "accept": "application/json", "content-type": "application/json"}
        payload = {"sender": self._sender, "to": [{"email": to}], "subject": subject, "textContent": body}
        try:
            _post_json(BREVO_URL, headers, payload)
        except (OSError, http.client.HTTPException, ValueError) as error:
            # The caller gets the kind of failure only: the answer and the request can hold the code and the key.
            if isinstance(error, urllib.error.HTTPError):
                _log_refusal(error, (self._api_key, to))
            raise MailError(type(error).__name__) from None


def get_mailer(settings: Settings = Depends(get_settings)) -> Mailer:
    """FastAPI dependency. The tests replace it with one that records the message."""
    if settings.brevo_api_key.strip() and settings.smtp_from.strip():
        return BrevoMailer(settings)
    if settings.smtp_host.strip() and settings.smtp_from.strip():
        return SmtpMailer(settings)
    return LogMailer()
