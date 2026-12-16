"""Signed receipts: the server's proof that website recording and screen capture were switched on or off with a code.

The extension carries a receipt to the Windows agent, which checks the signature with the public key built into it, so
another program on the PC can not tell the agent to stop. A receipt holds the account's id, on or off, and when that
changed. No activity.

Signature: ECDSA on P-256 with SHA-256, written as r || s (64 bytes), the form .NET verifies by default.
"""

import base64
import binascii
import datetime as dt
import uuid

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import decode_dss_signature

PREFIX = "dla-switch-v1"


def load_signing_key(value: str) -> ec.EllipticCurvePrivateKey | None:
    """TRACKING_SIGNING_KEY: a P-256 private key as base64 of its PKCS8 DER. None if missing or anything else."""
    try:
        der = base64.b64decode(value.strip().encode("ascii"), validate=True)
        key = serialization.load_der_private_key(der, password=None)
    except (binascii.Error, UnicodeEncodeError, ValueError, TypeError):
        return None
    if not isinstance(key, ec.EllipticCurvePrivateKey) or not isinstance(key.curve, ec.SECP256R1):
        return None
    return key


def milliseconds(moment: dt.datetime) -> int:
    return (moment - dt.datetime(1970, 1, 1, tzinfo=dt.timezone.utc)) // dt.timedelta(milliseconds=1)


def sign_receipt(
    key: ec.EllipticCurvePrivateKey, account_id: uuid.UUID, state: str, changed_at: dt.datetime
) -> dict[str, str]:
    payload = f"{PREFIX}|{account_id}|{state}|{milliseconds(changed_at)}"
    r, s = decode_dss_signature(key.sign(payload.encode("ascii"), ec.ECDSA(hashes.SHA256())))
    signature = r.to_bytes(32, "big") + s.to_bytes(32, "big")
    return {"payload": payload, "signature": base64.b64encode(signature).decode("ascii")}
