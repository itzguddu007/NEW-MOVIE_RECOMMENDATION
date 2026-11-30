import base64
import hashlib
import hmac
import os
import secrets
from datetime import datetime, timedelta, timezone
from threading import Lock
from typing import Dict, Optional


def generate_salt() -> str:
    return os.urandom(16).hex()


def hash_password(password: str, salt_hex: str) -> str:
    salt_bytes = bytes.fromhex(salt_hex)
    dk = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt_bytes, 100_000)
    return dk.hex()


def verify_password(password: str, salt_str: str, expected_hash: str) -> bool:
    if not password or not salt_str or not expected_hash:
        return False
    # Current Python PBKDF2-HMAC-SHA256 (hex)
    try:
        actual = hash_password(password, salt_str)
        if hmac.compare_digest(actual, expected_hash):
            return True
    except Exception:
        pass
    # Legacy .NET Rfc2898DeriveBytes PBKDF2-HMAC-SHA1 (base64, 10000 iterations)
    try:
        salt_bytes = base64.b64decode(salt_str)
        dk = hashlib.pbkdf2_hmac("sha1", password.encode("utf-8"), salt_bytes, 10_000, dklen=32)
        legacy_b64 = base64.b64encode(dk).decode("ascii")
        return hmac.compare_digest(legacy_b64, expected_hash)
    except Exception:
        return False


class SessionInfo:
    def __init__(self, token: str, user_id: str, role: str, expires_at: datetime):
        self.token = token
        self.user_id = user_id
        self.role = role
        self.expires_at = expires_at


class AuthService:
    def __init__(self) -> None:
        self._sessions: Dict[str, SessionInfo] = {}
        self._lock = Lock()

    def create_session(self, user_id: str, role: str) -> str:
        token = secrets.token_hex(32)
        expires = datetime.now(timezone.utc) + timedelta(hours=24)
        with self._lock:
            self._sessions[token] = SessionInfo(token, user_id, role, expires)
        return token

    def validate_token(self, token: Optional[str]) -> Optional[SessionInfo]:
        if not token:
            return None
        with self._lock:
            info = self._sessions.get(token)
            if not info:
                return None
            if info.expires_at > datetime.now(timezone.utc):
                return info
            self._sessions.pop(token, None)
            return None

    def invalidate_token(self, token: Optional[str]) -> bool:
        if not token:
            return False
        with self._lock:
            return self._sessions.pop(token, None) is not None

    def invalidate_user_sessions(self, user_id: str) -> None:
        with self._lock:
            keys = [k for k, v in self._sessions.items() if v.user_id == user_id]
            for k in keys:
                self._sessions.pop(k, None)
