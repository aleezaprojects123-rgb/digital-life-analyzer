"""The Start/Stop lock: website recording and screen capture are switched only with a code emailed to the account.

There is one switch per account. Its state is given out with a signed receipt (app/receipts.py), which the extension
carries to the Windows agent. The extension signs in once and keeps a device token that opens these routes and nothing else (no summaries, no /me).
A code is 6 digits, works once, for 10 minutes, for one installation and one action. Only a keyed hash of it is stored.
Codes and tokens are never logged.
"""

import datetime as dt
import hmac
import logging
import math
from dataclasses import dataclass

from fastapi import APIRouter, Depends, HTTPException
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer
from sqlalchemy import delete, select, update
from sqlalchemy.dialects.postgresql import insert as pg_insert
from sqlalchemy.orm import Session

from ..auth import not_authenticated, require_auth_configured
from ..config import Settings, get_settings
from ..db import get_session
from ..mailer import Mailer, MailError, get_mailer
from ..models import TrackingCode, TrackingDevice, TrackingSwitch, User
from ..receipts import load_signing_key, sign_receipt
from ..schemas import (
    TrackingCodeIn,
    TrackingCodeOut,
    TrackingSignInIn,
    TrackingSignInOut,
    TrackingStateOut,
    TrackingVerifyIn,
)
from ..security import (
    hash_device_token,
    hash_tracking_code,
    new_device_token,
    new_tracking_code,
    verify_password,
    verify_password_of_nobody,
)

log = logging.getLogger("dla.tracking")
router = APIRouter(prefix="/tracking", tags=["tracking"])
_bearer = HTTPBearer(auto_error=False)

CODE_MINUTES = 10
MAX_ATTEMPTS = 5  # tries per code
COOLDOWN_SECONDS = 60  # between two emails to one account
MAX_CODES_PER_HOUR = 5  # per account, so at most 25 guesses an hour out of a million codes

WRONG_CODE = "That code is not right."
DEAD_CODE = "This code can not be used any more. Ask for a new one."
NO_MAIL = "email is not set up on the server, so no code can be sent"
NOT_SENT = "the email could not be sent, try again"
NO_KEY = "the server has no signing key, so tracking can not be switched"


@dataclass(frozen=True)
class Device:
    device: TrackingDevice
    user: User


def current_device(
    credentials: HTTPAuthorizationCredentials | None = Depends(_bearer),
    settings: Settings = Depends(get_settings),
    session: Session = Depends(get_session),
) -> Device:
    """The signed-in extension. Refused after signing out and after a password reset."""
    require_auth_configured(settings)
    if credentials is None:
        raise not_authenticated()
    device = session.scalar(
        select(TrackingDevice).where(TrackingDevice.token_hash == hash_device_token(credentials.credentials))
    )
    if device is None:
        raise not_authenticated()
    user = session.get(User, device.user_id)
    if user is None or user.token_version != device.token_version:
        raise not_authenticated()
    return Device(device=device, user=user)


def _now() -> dt.datetime:
    return dt.datetime.now(dt.timezone.utc)


def _switch(session: Session, user_id) -> TrackingSwitch:
    """The account's switch, made (on) the first time it is needed. The caller commits."""
    session.execute(pg_insert(TrackingSwitch).values(user_id=user_id, changed_at=_now()).on_conflict_do_nothing())
    return session.scalars(select(TrackingSwitch).where(TrackingSwitch.user_id == user_id)).one()


def _state_out(switch: TrackingSwitch, settings: Settings) -> dict:
    key = load_signing_key(settings.tracking_signing_key)
    receipt = None if key is None else sign_receipt(key, switch.user_id, switch.state, switch.changed_at)
    return {"state": switch.state, "changed_at": switch.changed_at, "receipt": receipt}


def _require_signing_key(action: str, settings: Settings) -> None:
    """Without a receipt the agent could not learn of a stop or a start, so neither is allowed. Signing out still is."""
    if action != "sign_out" and load_signing_key(settings.tracking_signing_key) is None:
        raise HTTPException(status_code=503, detail=NO_KEY)


@router.post("/sign-in", response_model=TrackingSignInOut)
def sign_in(
    body: TrackingSignInIn,
    settings: Settings = Depends(get_settings),
    session: Session = Depends(get_session),
) -> TrackingSignInOut:
    require_auth_configured(settings)
    user = session.scalar(select(User).where(User.email == body.email))
    if user is None:
        verify_password_of_nobody(body.password)
        password_ok = False
    else:
        password_ok = verify_password(user.password_hash, body.password)
    if user is None or not password_ok:
        raise HTTPException(status_code=401, detail="Incorrect email or password")
    token, token_hash = new_device_token()
    # Signing in again from the same installation replaces its old token. It never changes the switch.
    session.execute(
        pg_insert(TrackingDevice)
        .values(user_id=user.id, install_id=body.install_id, token_hash=token_hash, token_version=user.token_version)
        .on_conflict_do_update(
            index_elements=["user_id", "install_id"],
            set_={"token_hash": token_hash, "token_version": user.token_version},
        )
    )
    answer = _state_out(_switch(session, user.id), settings)
    session.commit()
    return TrackingSignInOut(device_token=token, email=user.email, **answer)


@router.get("/state", response_model=TrackingStateOut)
def state(
    auth: Device = Depends(current_device),
    settings: Settings = Depends(get_settings),
    session: Session = Depends(get_session),
) -> TrackingStateOut:
    answer = _state_out(_switch(session, auth.user.id), settings)
    session.commit()
    return TrackingStateOut(**answer)


@router.post("/codes", response_model=TrackingCodeOut, status_code=202)
def request_code(
    body: TrackingCodeIn,
    auth: Device = Depends(current_device),
    settings: Settings = Depends(get_settings),
    session: Session = Depends(get_session),
    mailer: Mailer = Depends(get_mailer),
) -> TrackingCodeOut:
    """Emails a new code to the signed-in account. The newest code replaces every older one of this installation."""
    if not mailer.can_send_codes:
        raise HTTPException(status_code=503, detail=NO_MAIL)
    _require_signing_key(body.action, settings)
    now = _now()
    # One request at a time per account, so two at once can not both slip under the limits.
    session.execute(select(User.id).where(User.id == auth.user.id).with_for_update())
    mine = select(TrackingDevice.id).where(TrackingDevice.user_id == auth.user.id)
    session.execute(  # old codes are only kept long enough to count them
        delete(TrackingCode).where(TrackingCode.device_id.in_(mine), TrackingCode.created_at < now - dt.timedelta(days=1))
    )
    recent = session.scalars(
        select(TrackingCode.created_at)
        .where(TrackingCode.device_id.in_(mine), TrackingCode.created_at > now - dt.timedelta(hours=1))
        .order_by(TrackingCode.created_at.desc())
    ).all()
    wait = 0.0
    if recent:
        wait = COOLDOWN_SECONDS - (now - recent[0]).total_seconds()
    if len(recent) >= MAX_CODES_PER_HOUR:
        wait = max(wait, (recent[MAX_CODES_PER_HOUR - 1] + dt.timedelta(hours=1) - now).total_seconds())
    if wait > 0:
        session.rollback()
        seconds = math.ceil(wait)
        raise HTTPException(
            status_code=429,
            detail={"message": "Please wait before asking for another code.", "retry_after": seconds},
            headers={"Retry-After": str(seconds)},
        )
    session.execute(
        update(TrackingCode)
        .where(TrackingCode.device_id == auth.device.id, TrackingCode.used_at.is_(None))
        .values(used_at=now)
    )
    code = new_tracking_code()
    row = TrackingCode(
        device_id=auth.device.id,
        action=body.action,
        code_hash=hash_tracking_code(code, settings.jwt_secret, auth.device.id, body.action),
        created_at=now,
        expires_at=now + dt.timedelta(minutes=CODE_MINUTES),
    )
    session.add(row)
    session.commit()
    try:
        mailer.send_tracking_code(auth.user.email, code, body.action, CODE_MINUTES)
    except MailError as error:
        session.execute(delete(TrackingCode).where(TrackingCode.id == row.id))  # it never arrived: it does not count
        session.commit()
        log.warning("A tracking code email could not be sent (%s).", error)
        raise HTTPException(status_code=502, detail=NOT_SENT) from None
    return TrackingCodeOut(requested_at=now, expires_at=row.expires_at, resend_after_seconds=COOLDOWN_SECONDS)


@router.post("/verify", response_model=TrackingStateOut)
def verify(
    body: TrackingVerifyIn,
    auth: Device = Depends(current_device),
    settings: Settings = Depends(get_settings),
    session: Session = Depends(get_session),
) -> TrackingStateOut:
    """The only way the switch changes. `stop` turns it off, `start` turns it on, `sign_out` ends this sign-in."""
    _require_signing_key(body.action, settings)  # before the try is counted
    now = _now()
    # One statement counts the try and checks that the code is still alive, so tries sent at once are all counted.
    tried = session.execute(
        update(TrackingCode)
        .where(
            TrackingCode.device_id == auth.device.id,
            TrackingCode.action == body.action,
            TrackingCode.used_at.is_(None),
            TrackingCode.expires_at > now,
            TrackingCode.attempts < MAX_ATTEMPTS,
        )
        .values(attempts=TrackingCode.attempts + 1)
        .returning(TrackingCode.id, TrackingCode.code_hash, TrackingCode.attempts)
    ).first()
    session.commit()  # the try stays counted whatever happens next
    if tried is None:
        raise HTTPException(status_code=400, detail={"message": DEAD_CODE, "attempts_left": 0})
    expected = hash_tracking_code(body.code, settings.jwt_secret, auth.device.id, body.action)
    if not hmac.compare_digest(tried.code_hash, expected):
        left = MAX_ATTEMPTS - tried.attempts
        raise HTTPException(status_code=400, detail={"message": WRONG_CODE if left else DEAD_CODE, "attempts_left": left})
    used = session.execute(
        update(TrackingCode)
        .where(TrackingCode.id == tried.id, TrackingCode.used_at.is_(None))
        .values(used_at=now)
        .returning(TrackingCode.id)
    ).first()
    if used is None:  # the same right code, twice at once: only one wins
        session.rollback()
        raise HTTPException(status_code=400, detail={"message": DEAD_CODE, "attempts_left": 0})
    switch = _switch(session, auth.user.id)
    if body.action == "sign_out":
        session.execute(update(TrackingDevice).where(TrackingDevice.id == auth.device.id).values(token_hash=None))
    else:
        session.refresh(switch, with_for_update=True)
        switch.state = "off" if body.action == "stop" else "on"
        # The agent only takes a receipt that is newer than the one it has, so the time always moves forward.
        switch.changed_at = max(now, switch.changed_at + dt.timedelta(milliseconds=1))
    session.flush()
    answer = _state_out(switch, settings)
    session.commit()
    return TrackingStateOut(**answer)
