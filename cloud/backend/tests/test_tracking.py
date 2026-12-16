"""The browser extension's Start/Stop lock, against the real app and the PostgreSQL test database.
All emails, passwords and ids here are made up. Codes go to a recording mailer, never to a real inbox."""

import base64
import datetime as dt
import logging
import uuid

import pytest
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import encode_dss_signature
from sqlalchemy import text

from app.mailer import LogMailer, MailError, get_mailer
from tests.conftest import TEST_JWT_SECRET, TEST_SIGNING_PRIVATE_KEY, build_client
from tests.test_accounts import API, PASSWORD, bearer, register, rows, token_for

SIGN_IN = f"{API}/tracking/sign-in"
STATE = f"{API}/tracking/state"
CODES = f"{API}/tracking/codes"
VERIFY = f"{API}/tracking/verify"
EMAIL = "ali@example.com"
INSTALL = "11111111-1111-4111-8111-111111111111"
OTHER_INSTALL = "22222222-2222-4222-8222-222222222222"


class CodeMailer:
    """Takes the place of the real mailer and keeps what it was asked to send."""

    can_send_codes = True

    def __init__(self):
        self.sent = []
        self.fail = False

    def send_password_reset(self, to, link, valid_minutes):
        self.sent.append({"to": to, "link": link})

    def send_tracking_code(self, to, code, action, valid_minutes):
        if self.fail:
            raise MailError("SMTPServerDisconnected")
        self.sent.append({"to": to, "code": code, "action": action, "valid_minutes": valid_minutes})

    @property
    def code(self) -> str:
        return self.sent[-1]["code"]


@pytest.fixture
def mailbox(client) -> CodeMailer:
    mailer = CodeMailer()
    client.app.dependency_overrides[get_mailer] = lambda: mailer
    return mailer


def sign_in(client, email=EMAIL, password=PASSWORD, install=INSTALL):
    return client.post(SIGN_IN, json={"email": email, "password": password, "install_id": install})


def device(client, email=EMAIL, install=INSTALL) -> dict:
    """A new account signed in from one installation: the headers to call with."""
    register(client, email)
    response = sign_in(client, email, install=install)
    assert response.status_code == 200
    return bearer(response.json()["device_token"])


def ask(client, headers, action="stop"):
    return client.post(CODES, json={"action": action}, headers=headers)


def verify(client, headers, code, action="stop"):
    return client.post(VERIFY, json={"action": action, "code": code}, headers=headers)


def state_of(client, headers) -> str:
    response = client.get(STATE, headers=headers)
    assert response.status_code == 200
    return response.json()["state"]


def wrong(code: str) -> str:
    return f"{(int(code) + 1) % 1_000_000:06d}"


def age_codes(engine, seconds):
    """Pretend every code was made `seconds` earlier."""
    with engine.begin() as connection:
        connection.execute(
            text(
                "UPDATE tracking_codes SET created_at = created_at - make_interval(secs => :s), "
                "expires_at = expires_at - make_interval(secs => :s)"
            ),
            {"s": seconds},
        )


# ------------------------------------------------------------------ sign-in


def test_sign_in_gives_a_device_token_and_tracking_is_on(client, app_db):
    register(client)
    response = sign_in(client)
    assert response.status_code == 200
    body = response.json()
    assert body["state"] == "on"
    assert body["email"] == EMAIL
    assert len(body["device_token"]) >= 40
    (stored,) = rows(app_db, "SELECT token_hash FROM tracking_devices")[0]
    assert body["device_token"] not in stored  # only the hash is kept


def test_a_wrong_password_and_an_unknown_email_get_the_same_answer(client):
    register(client)
    a = sign_in(client, password="not-the-password")
    b = sign_in(client, email="nobody@example.com")
    assert a.status_code == b.status_code == 401
    assert a.json() == b.json()


def test_the_device_token_opens_nothing_else(client):
    headers = device(client)
    assert client.get(f"{API}/me", headers=headers).status_code == 401
    assert client.get(f"{API}/summaries/2026-10-28", headers=headers).status_code == 401


def test_a_login_token_is_not_a_device_token(client):
    token = token_for(client, EMAIL)
    assert client.get(STATE, headers=bearer(token)).status_code == 401


def test_nothing_works_without_a_token(client, mailbox):
    assert client.get(STATE).status_code == 401
    assert client.post(CODES, json={"action": "stop"}).status_code == 401
    assert client.post(VERIFY, json={"action": "stop", "code": "123456"}).status_code == 401
    assert mailbox.sent == []


def test_signing_in_again_replaces_the_token_and_keeps_the_state(client, app_db, mailbox):
    old = device(client)
    ask(client, old)
    assert verify(client, old, mailbox.code).status_code == 200
    again = sign_in(client)
    assert again.json()["state"] == "off"
    assert client.get(STATE, headers=old).status_code == 401
    assert rows(app_db, "SELECT count(*) FROM tracking_devices")[0][0] == 1


def test_a_password_reset_ends_the_sign_in(client, app_db):
    headers = device(client)
    with app_db.begin() as connection:
        connection.execute(text("UPDATE users SET token_version = token_version + 1"))
    assert client.get(STATE, headers=headers).status_code == 401


# ------------------------------------------------------------------ asking for a code


def test_a_code_is_six_digits_goes_to_the_account_and_is_stored_only_as_a_hash(client, app_db, mailbox):
    headers = device(client)
    response = ask(client, headers)
    assert response.status_code == 202
    sent = mailbox.sent[-1]
    assert sent["to"] == EMAIL and sent["action"] == "stop" and sent["valid_minutes"] == 10
    assert len(sent["code"]) == 6 and sent["code"].isdigit()
    assert sent["code"] not in response.text
    (code_hash, action, lifetime) = rows(
        app_db, "SELECT code_hash, action, expires_at - created_at FROM tracking_codes"
    )[0]
    assert sent["code"] not in code_hash and len(code_hash) == 64 and action == "stop"
    assert lifetime == dt.timedelta(minutes=10)


def test_asking_for_a_code_changes_nothing(client, mailbox):
    headers = device(client)
    ask(client, headers)
    assert state_of(client, headers) == "on"


def test_another_code_needs_a_minute_of_waiting(client, app_db, mailbox):
    headers = device(client)
    assert ask(client, headers).status_code == 202
    second = ask(client, headers)
    assert second.status_code == 429
    assert 0 < int(second.headers["Retry-After"]) <= 60
    assert len(mailbox.sent) == 1
    age_codes(app_db, 61)
    assert ask(client, headers).status_code == 202


def test_no_more_than_five_codes_an_hour(client, app_db, mailbox):
    headers = device(client)
    for _ in range(5):
        assert ask(client, headers).status_code == 202
        age_codes(app_db, 61)
    sixth = ask(client, headers)
    assert sixth.status_code == 429
    assert int(sixth.headers["Retry-After"]) > 60
    age_codes(app_db, 3600)
    assert ask(client, headers).status_code == 202


def test_another_installation_of_the_same_account_shares_the_limit(client, mailbox):
    first = device(client)
    second = bearer(sign_in(client, install=OTHER_INSTALL).json()["device_token"])
    assert ask(client, first).status_code == 202
    assert ask(client, second).status_code == 429


def test_without_an_email_server_no_code_is_made_and_none_is_logged(client, app_db, caplog):
    headers = device(client)  # the real get_mailer: no SMTP settings, so the log mailer
    with caplog.at_level(logging.DEBUG):
        response = ask(client, headers)
    assert response.status_code == 503
    assert rows(app_db, "SELECT count(*) FROM tracking_codes")[0][0] == 0
    assert not [r for r in caplog.records if r.name == "dla.mailer"]
    with pytest.raises(MailError):
        LogMailer().send_tracking_code(EMAIL, "123456", "stop", 10)


def test_an_email_that_fails_leaves_no_code_and_costs_no_wait(client, app_db, mailbox):
    headers = device(client)
    mailbox.fail = True
    assert ask(client, headers).status_code == 502
    assert rows(app_db, "SELECT count(*) FROM tracking_codes")[0][0] == 0
    mailbox.fail = False
    assert ask(client, headers).status_code == 202


# ------------------------------------------------------------------ using a code


def test_the_right_code_stops_and_a_new_code_starts_again(client, app_db, mailbox):
    headers = device(client)
    ask(client, headers, "stop")
    stopped = verify(client, headers, mailbox.code, "stop")
    assert stopped.status_code == 200 and stopped.json()["state"] == "off"
    assert state_of(client, headers) == "off"
    age_codes(app_db, 61)
    ask(client, headers, "start")
    started = verify(client, headers, mailbox.code, "start")
    assert started.status_code == 200 and started.json()["state"] == "on"


def test_a_code_works_only_once(client, app_db, mailbox):
    headers = device(client)
    ask(client, headers)
    assert verify(client, headers, mailbox.code).status_code == 200
    assert verify(client, headers, mailbox.code).status_code == 400


def test_a_stop_code_can_not_start_or_sign_out(client, mailbox):
    headers = device(client)
    ask(client, headers, "stop")
    assert verify(client, headers, mailbox.code, "start").status_code == 400
    assert verify(client, headers, mailbox.code, "sign_out").status_code == 400
    assert state_of(client, headers) == "on"


def test_a_code_works_only_on_the_installation_that_asked(client, mailbox):
    first = device(client)
    second = bearer(sign_in(client, install=OTHER_INSTALL).json()["device_token"])
    ask(client, first)
    assert verify(client, second, mailbox.code).status_code == 400
    assert state_of(client, second) == "on"


def test_one_users_code_is_no_use_to_another(client, mailbox):
    ali = device(client)
    sara = device(client, "sara@example.com", OTHER_INSTALL)
    ask(client, ali)
    assert verify(client, sara, mailbox.code).status_code == 400
    assert state_of(client, ali) == "on"


def test_an_expired_code_does_not_work(client, app_db, mailbox):
    headers = device(client)
    ask(client, headers)
    age_codes(app_db, 601)
    assert verify(client, headers, mailbox.code).status_code == 400
    assert state_of(client, headers) == "on"


def test_a_newer_code_replaces_the_older_one(client, app_db, mailbox):
    headers = device(client)
    ask(client, headers)
    first = mailbox.code
    age_codes(app_db, 61)
    ask(client, headers)
    if first != mailbox.code:  # one chance in a million that they are equal
        assert verify(client, headers, first).status_code == 400
    assert verify(client, headers, mailbox.code).status_code == 200


def test_five_wrong_tries_kill_the_code(client, app_db, mailbox):
    headers = device(client)
    ask(client, headers)
    for left in (4, 3, 2, 1, 0):
        response = verify(client, headers, wrong(mailbox.code))
        assert response.status_code == 400
        assert response.json()["detail"]["attempts_left"] == left
    assert verify(client, headers, mailbox.code).status_code == 400  # even the right one
    assert state_of(client, headers) == "on"
    assert rows(app_db, "SELECT attempts FROM tracking_codes")[0][0] == 5


@pytest.mark.parametrize("bad", ["12345", "1234567", "abcdef", "12 456", ""])
def test_a_code_that_is_not_six_digits_is_refused_without_echoing_it(client, mailbox, bad):
    headers = device(client)
    ask(client, headers)
    response = verify(client, headers, bad)
    assert response.status_code == 422
    if bad:
        assert bad not in response.text


def test_signing_out_needs_a_code_and_then_the_token_is_dead(client, mailbox):
    headers = device(client)
    ask(client, headers, "sign_out")
    assert client.get(STATE, headers=headers).status_code == 200
    assert verify(client, headers, mailbox.code, "sign_out").status_code == 200
    assert client.get(STATE, headers=headers).status_code == 401


def test_no_code_or_token_is_ever_logged(client, app_db, mailbox, caplog):
    with caplog.at_level(logging.DEBUG):
        headers = device(client)
        ask(client, headers)
        verify(client, headers, wrong(mailbox.code))
        verify(client, headers, mailbox.code)
    logged = "\n".join(r.getMessage() for r in caplog.records if not r.name.startswith("sqlalchemy"))
    assert mailbox.code not in logged
    assert headers["Authorization"].split()[1] not in logged


def test_without_a_login_secret_the_lock_refuses_to_work(app_db):
    client = build_client(app_db, "")
    assert sign_in(client).status_code == 503


# ------------------------------------------------------------------ one switch per account, and signed receipts


def check_receipt(receipt: dict, state: str) -> int:
    """Verifies the signature with the test key's public half and returns the changed time in milliseconds."""
    raw = base64.b64decode(receipt["signature"])
    assert len(raw) == 64
    der = encode_dss_signature(int.from_bytes(raw[:32], "big"), int.from_bytes(raw[32:], "big"))
    TEST_SIGNING_PRIVATE_KEY.public_key().verify(der, receipt["payload"].encode(), ec.ECDSA(hashes.SHA256()))
    prefix, account, said, when = receipt["payload"].split("|")
    assert prefix == "dla-switch-v1" and said == state
    uuid.UUID(account)
    return int(when)


def test_the_state_comes_with_a_signed_receipt_that_moves_forward(client, mailbox):
    headers = device(client)
    first = check_receipt(client.get(STATE, headers=headers).json()["receipt"], "on")
    ask(client, headers)
    second = check_receipt(verify(client, headers, mailbox.code).json()["receipt"], "off")
    assert second > first
    assert check_receipt(client.get(STATE, headers=headers).json()["receipt"], "off") == second


def test_one_switch_for_every_installation_of_an_account(client, app_db, mailbox):
    chrome = device(client)
    edge = bearer(sign_in(client, install=OTHER_INSTALL).json()["device_token"])
    ask(client, chrome)
    assert verify(client, chrome, mailbox.code).status_code == 200
    assert state_of(client, edge) == "off"
    age_codes(app_db, 61)
    ask(client, edge, "start")
    assert verify(client, edge, mailbox.code, "start").status_code == 200
    assert state_of(client, chrome) == "on"


def test_another_account_has_its_own_switch(client, mailbox):
    ali = device(client)
    sara = device(client, "sara@example.com", OTHER_INSTALL)
    ask(client, ali)
    verify(client, ali, mailbox.code)
    assert state_of(client, sara) == "on"


@pytest.mark.parametrize("signing_key", ["", "not-a-key"])
def test_without_a_signing_key_tracking_can_not_be_switched(app_db, signing_key):
    client = build_client(app_db, TEST_JWT_SECRET, signing_key=signing_key)
    mailer = CodeMailer()
    client.app.dependency_overrides[get_mailer] = lambda: mailer
    headers = device(client)
    assert ask(client, headers).status_code == 503
    assert verify(client, headers, "123456").status_code == 503
    assert mailer.sent == []
    assert client.get(STATE, headers=headers).json()["receipt"] is None
    assert ask(client, headers, "sign_out").status_code == 202  # leaving the account needs no receipt
