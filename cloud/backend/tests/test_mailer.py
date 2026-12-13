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
