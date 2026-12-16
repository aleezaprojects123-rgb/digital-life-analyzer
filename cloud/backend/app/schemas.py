"""What the API accepts and returns for accounts."""

import datetime as dt
import uuid
from typing import Annotated, Literal

from pydantic import BaseModel, BeforeValidator, ConfigDict, EmailStr, Field

MIN_PASSWORD_LENGTH = 8
MAX_PASSWORD_LENGTH = 128  # a limit stops someone sending a huge "password" just to burn CPU


def _tidy_email(value):
    """Spaces around the address are dropped and it is lowercased, so Ali@X.com and ali@x.com are one account."""
    return value.strip().lower() if isinstance(value, str) else value


Email = Annotated[EmailStr, BeforeValidator(_tidy_email), Field(max_length=254)]


class RegisterIn(BaseModel):
    # forbid: a request that sends anything else (for example "plan": "pro") is refused, not ignored
    model_config = ConfigDict(extra="forbid")

    email: Email
    password: str = Field(min_length=MIN_PASSWORD_LENGTH, max_length=MAX_PASSWORD_LENGTH)


class LoginIn(BaseModel):
    model_config = ConfigDict(extra="forbid")

    email: Annotated[str, BeforeValidator(_tidy_email), Field(min_length=1, max_length=254)]
    password: str = Field(min_length=1, max_length=MAX_PASSWORD_LENGTH)


class ForgotPasswordIn(BaseModel):
    model_config = ConfigDict(extra="forbid")

    email: Email


class ResetPasswordIn(BaseModel):
    model_config = ConfigDict(extra="forbid")

    token: str = Field(min_length=1, max_length=200)
    new_password: str = Field(min_length=MIN_PASSWORD_LENGTH, max_length=MAX_PASSWORD_LENGTH)


TrackingAction = Literal["start", "stop", "sign_out"]


class TrackingSignInIn(BaseModel):
    model_config = ConfigDict(extra="forbid")

    email: Annotated[str, BeforeValidator(_tidy_email), Field(min_length=1, max_length=254)]
    password: str = Field(min_length=1, max_length=MAX_PASSWORD_LENGTH)
    install_id: uuid.UUID


class ReceiptOut(BaseModel):
    payload: str
    signature: str


class TrackingStateOut(BaseModel):
    state: Literal["on", "off"]
    changed_at: dt.datetime
    # Proof for the Windows agent (app/receipts.py). None while the server has no signing key.
    receipt: ReceiptOut | None = None


class TrackingSignInOut(TrackingStateOut):
    device_token: str
    email: str


class TrackingCodeIn(BaseModel):
    model_config = ConfigDict(extra="forbid")

    action: TrackingAction


class TrackingCodeOut(BaseModel):
    requested_at: dt.datetime
    expires_at: dt.datetime
    resend_after_seconds: int


class TrackingVerifyIn(BaseModel):
    model_config = ConfigDict(extra="forbid")

    action: TrackingAction
    code: str = Field(pattern=r"^[0-9]{6}$")


class MessageOut(BaseModel):
    detail: str


class UserOut(BaseModel):
    """The account as the owner may see it. No password, no hash."""

    model_config = ConfigDict(from_attributes=True)

    id: uuid.UUID
    email: str
    plan: str
    created_at: dt.datetime


class TokenOut(BaseModel):
    access_token: str
    token_type: str = "bearer"
    expires_in: int  # seconds
