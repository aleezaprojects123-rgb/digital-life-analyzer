"""The SMTP mailer, against a fake SMTP class. Nothing is sent and no network is used. All values are made up."""

import smtplib

import pytest

from app import mailer
from app.config import Settings
from app.mailer import LogMailer, MailError, SmtpMailer, get_mailer


class FakeSmtp:
    """Records what the mailer does with the connection."""

    made = []
    fail_on = None

    def __init__(self, host, port, timeout=None, context=None):
        self.calls = [("connect", host, port, timeout, context is not None)]
        FakeSmtp.made.append(self)

    def __enter__(self):
        return self

    def __exit__(self, *error):
        self.calls.append(("quit",))

    def _record(self, name, *details):
        if FakeSmtp.fail_on == name:
            raise smtplib.SMTPException("server said something that might repeat the message")
        self.calls.append((name, *details))

    def starttls(self, context=None):
        self._record("starttls", context is not None)

    def login(self, username, password):
        self._record("login", username, password)

    def send_message(self, message):
        self._record("send", message)


@pytest.fixture
def fake(monkeypatch):
    FakeSmtp.made = []
    FakeSmtp.fail_on = None
    monkeypatch.setattr(mailer.smtplib, "SMTP", FakeSmtp)
    monkeypatch.setattr(mailer.smtplib, "SMTP_SSL", FakeSmtp)
    return FakeSmtp


def settings(**values) -> Settings:
    base = {
        "smtp_host": "smtp.example.com",
        "smtp_port": 587,
        "smtp_username": "dla@example.com",
        "smtp_password": "made-up-app-password",
        "smtp_from": "dla@example.com",
    }
    return Settings(_env_file=None, **{**base, **values})


def sent(fake):
    calls = fake.made[-1].calls
    return [c[0] for c in calls], next(c[1] for c in calls if c[0] == "send")


def test_port_587_upgrades_to_tls_before_the_password_is_sent(fake):
    SmtpMailer(settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    names, message = sent(fake)
    assert names == ["connect", "starttls", "login", "send", "quit"]
    assert message["To"] == "ali@example.com" and message["From"] == "dla@example.com"
    body = message.get_content()
    assert "042137" in body and "STOP website recording" in body and "10 minutes" in body
    assert "042137" not in message["Subject"]  # subjects show on lock screens


def test_port_465_is_encrypted_from_the_start(fake):
    SmtpMailer(settings(smtp_port=465)).send_tracking_code("ali@example.com", "042137", "start", 10)
    names, _ = sent(fake)
    assert names == ["connect", "login", "send", "quit"]
    assert fake.made[-1].calls[0][4] is True  # a TLS context was given


def test_if_the_server_can_not_encrypt_nothing_is_sent(fake):
    fake.fail_on = "starttls"
    with pytest.raises(MailError):
        SmtpMailer(settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    assert [c[0] for c in fake.made[-1].calls] == ["connect", "quit"]


@pytest.mark.parametrize("step", ["starttls", "login", "send"])
def test_a_failure_says_only_what_kind_it_was(fake, step):
    fake.fail_on = step
    with pytest.raises(MailError) as error:
        SmtpMailer(settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    assert str(error.value) == "SMTPException"
    assert error.value.__cause__ is None and error.value.__suppress_context__


def test_a_password_reset_link_is_sent_too(fake):
    SmtpMailer(settings()).send_password_reset("ali@example.com", "http://localhost:5173/reset-password#token=abc", 30)
    _, message = sent(fake)
    assert "#token=abc" in message.get_content()


def test_the_real_mailer_is_used_only_when_a_server_and_a_sender_are_set():
    assert isinstance(get_mailer(settings()), SmtpMailer)
    assert isinstance(get_mailer(settings(smtp_host="")), LogMailer)
    assert isinstance(get_mailer(settings(smtp_from="  ")), LogMailer)
    assert not LogMailer.can_send_codes and SmtpMailer.can_send_codes


# ---- Brevo over HTTPS: the HTTP call is replaced, so nothing is sent and no network or real key is used ----

import http.client
import io
import json
import urllib.error

from app.mailer import BREVO_URL, BrevoMailer


class FakePost:
    calls = []
    error = None

    def __call__(self, url, headers, payload):
        if FakePost.error:
            raise FakePost.error
        FakePost.calls.append((url, headers, payload))


@pytest.fixture
def post(monkeypatch):
    FakePost.calls = []
    FakePost.error = None
    monkeypatch.setattr(mailer, "_post_json", FakePost())
    return FakePost


def brevo_settings(**values) -> Settings:
    return settings(brevo_api_key="made-up-brevo-key", **values)


def test_a_code_goes_to_brevos_https_address_with_the_key_in_the_api_key_header(post):
    BrevoMailer(brevo_settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    (url, headers, payload), = post.calls
    assert url == BREVO_URL == "https://api.brevo.com/v3/smtp/email"
    assert headers["api-key"] == "made-up-brevo-key" and headers["content-type"] == "application/json"
    assert payload["sender"] == {"email": "dla@example.com"} and payload["to"] == [{"email": "ali@example.com"}]
    assert "042137" in payload["textContent"] and "STOP website recording" in payload["textContent"]
    assert "042137" not in payload["subject"]  # subjects show on lock screens
    json.dumps(payload)  # it can be sent as JSON


def test_a_sender_with_a_name_is_split_into_name_and_address(post):
    BrevoMailer(brevo_settings(smtp_from="Digital Life Analyzer <dla@example.com>")).send_password_reset(
        "ali@example.com", "http://localhost:5173/reset-password#token=abc", 30)
    (_, _, payload), = post.calls
    assert payload["sender"] == {"email": "dla@example.com", "name": "Digital Life Analyzer"}
    assert "#token=abc" in payload["textContent"]


@pytest.mark.parametrize("failure", [
    urllib.error.HTTPError(BREVO_URL, 401, "key MADE-UP-SECRET rejected", {}, None),
    urllib.error.URLError("could not connect"),
    TimeoutError("slow"),
    http.client.IncompleteRead(b"042137"),
    ValueError("bad header made-up-brevo-key"),
])
def test_a_failure_says_only_what_kind_it_was(post, failure):
    post.error = failure
    with pytest.raises(MailError) as error:
        BrevoMailer(brevo_settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    assert str(error.value) == type(failure).__name__
    assert error.value.__cause__ is None and error.value.__suppress_context__
    for secret in ("042137", "made-up-brevo-key", "MADE-UP-SECRET"):
        assert secret not in str(error.value)


def test_a_redirect_is_never_followed_so_the_key_stays_with_brevo():
    handler = mailer._NoRedirect()
    assert handler.redirect_request(None, None, 302, "Found", {}, "http://evil.example/") is None


def test_the_post_uses_a_no_redirect_https_opener_with_a_timeout(monkeypatch):
    seen = {}

    class Opened:
        def __enter__(self):
            return self

        def __exit__(self, *error):
            pass

        def read(self):
            return b"{}"

    class Opener:
        def open(self, request, timeout=None):
            seen.update(url=request.full_url, method=request.get_method(), timeout=timeout, key=request.get_header("Api-key"))
            return Opened()

    def build_opener(*handlers):
        seen["handlers"] = [type(h).__name__ if not isinstance(h, type) else h.__name__ for h in handlers]
        return Opener()

    monkeypatch.setattr(mailer.urllib.request, "build_opener", build_opener)
    mailer._post_json(BREVO_URL, {"api-key": "made-up-brevo-key"}, {"a": 1})
    assert seen["url"].startswith("https://") and seen["method"] == "POST" and seen["timeout"] == mailer.HTTP_TIMEOUT_SECONDS
    assert seen["key"] == "made-up-brevo-key" and "_NoRedirect" in seen["handlers"] and "HTTPSHandler" in seen["handlers"]


def test_brevo_is_used_only_when_a_key_and_a_sender_are_set_and_otherwise_nothing_changes():
    assert isinstance(get_mailer(brevo_settings()), BrevoMailer)
    assert isinstance(get_mailer(brevo_settings(smtp_host="")), BrevoMailer)  # no SMTP server needed
    assert isinstance(get_mailer(settings()), SmtpMailer)                       # no key: SMTP as before
    assert isinstance(get_mailer(settings(brevo_api_key="   ")), SmtpMailer)    # an empty key counts as unset
    assert isinstance(get_mailer(brevo_settings(smtp_from="")), LogMailer)      # no sender: the mock, as before
    assert isinstance(get_mailer(settings(smtp_host="", brevo_api_key="")), LogMailer)
    assert BrevoMailer.can_send_codes


def test_an_empty_or_missing_brevo_key_does_not_stop_the_settings_from_loading():
    assert Settings(_env_file=None).brevo_api_key == ""
    assert Settings(_env_file=None, brevo_api_key="").brevo_api_key == ""


@pytest.mark.parametrize("status, provider_code, provider_message", [
    (401, "unauthorized", "Key not found"),
    (403, "permission_denied", "Sender is not allowed"),
])
def test_a_refusal_logs_the_status_and_brevos_reason_but_nothing_private(post, caplog, status, provider_code,
                                                                         provider_message):
    # A provider that repeats everything it was sent: the key, the recipient and the code.
    echoed = f"{provider_message}. made-up-brevo-key ALI@example.com other@example.org 042137\nforged line " + "x" * 400
    body = json.dumps({"code": provider_code, "message": echoed}).encode()
    post.error = urllib.error.HTTPError(BREVO_URL, status, "reason", {}, io.BytesIO(body))
    with pytest.raises(MailError) as error:
        BrevoMailer(brevo_settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    assert str(error.value) == "HTTPError"  # callers see what they saw before
    (record,) = [r for r in caplog.records if r.name == "dla.mailer"]
    line = record.getMessage()
    assert f"HTTP {status}" in line and provider_code in line and provider_message in line
    for private in ("made-up-brevo-key", "ali@example.com", "other@example.org", "042137", "api-key"):
        assert private.lower() not in line.lower()
    assert "\n" not in line and "x" * 201 not in line and len(record.args[2]) == mailer.MAX_ERROR_TEXT


@pytest.mark.parametrize("body", [b"", b"<html>Forbidden 042137</html>", b'["042137"]', b'{"message": 42}'])
def test_a_refusal_without_a_usable_body_logs_the_status_alone(post, caplog, body):
    post.error = urllib.error.HTTPError(BREVO_URL, 403, "reason", {}, io.BytesIO(body))
    with pytest.raises(MailError):
        BrevoMailer(brevo_settings()).send_tracking_code("ali@example.com", "042137", "stop", 10)
    (record,) = [r for r in caplog.records if r.name == "dla.mailer"]
    assert record.getMessage() == "Brevo refused the email: HTTP 403, code='', message=''"
