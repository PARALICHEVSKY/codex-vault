#!/usr/bin/env python3
"""Codex Vault Share Server.

Small self-hosted credential broker for Codex Vault. Runs behind a TLS reverse
proxy on 127.0.0.1:8787. Stores account auth blobs encrypted with AES-256-GCM.
Never logs tokens, invite codes or response bodies.
"""
from __future__ import annotations

import base64
import hashlib
import json
import logging
import os
import re
import secrets
import sqlite3
import sys
import threading
import time
from contextlib import contextmanager
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from cryptography.hazmat.primitives.ciphers.aead import AESGCM

HOST = os.environ.get("VAULT_SHARE_HOST", "127.0.0.1")
PORT = int(os.environ.get("VAULT_SHARE_PORT", "8787"))
DATA_DIR = os.environ.get("VAULT_SHARE_DATA", "/var/lib/codex-vault-share")
KEY_FILE = os.environ.get("VAULT_SHARE_KEY_FILE", "/etc/codex-vault-share/master.key")
DB_PATH = os.path.join(DATA_DIR, "state.db")
MAX_BODY = 1_500_000
LEASE_TTL = int(os.environ.get("VAULT_SHARE_LEASE_TTL", "900"))
REFRESH_SKEW = 300
OAUTH_TOKEN_URL = "https://auth.openai.com/oauth/token"
OAUTH_CLIENT_ID = "app_EMoamEEZ73f0CkXaXp7hrann"
LOG = logging.getLogger("vault-share")
DB_LOCK = threading.RLock()
STOP = threading.Event()


def now_ts() -> int:
    return int(time.time())


def b64e(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def b64d(text: str) -> bytes:
    text = text.strip()
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


def hash_secret(value: str) -> str:
    return hashlib.sha256(value.encode("utf-8")).hexdigest()


def load_master_key() -> bytes:
    env = os.environ.get("VAULT_SHARE_KEY")
    if env:
        raw = b64d(env)
        if len(raw) != 32:
            raise RuntimeError("VAULT_SHARE_KEY must be 32 bytes base64url")
        return raw
    if os.path.exists(KEY_FILE):
        raw = open(KEY_FILE, "rb").read().strip()
        if raw.startswith(b"base64:"):
            raw = b64d(raw[7:].decode("ascii"))
        else:
            try:
                raw = bytes.fromhex(raw.decode("ascii"))
            except Exception:
                pass
        if len(raw) != 32:
            raise RuntimeError("master key must be 32 bytes")
        return raw
    raise RuntimeError(f"master key not found: {KEY_FILE}")


MASTER_KEY = load_master_key()
AES = AESGCM(MASTER_KEY)


def encrypt_blob(share_id: str, plaintext: bytes) -> tuple[bytes, bytes]:
    nonce = secrets.token_bytes(12)
    return AES.encrypt(nonce, plaintext, share_id.encode("utf-8")), nonce


def decrypt_blob(share_id: str, ciphertext: bytes, nonce: bytes) -> bytes:
    return AES.decrypt(nonce, ciphertext, share_id.encode("utf-8"))


@contextmanager
def db():
    """Open a connection, commit on success, roll back on error and always close.

    Python's sqlite3 connection context manager only commits/rolls back; it does
    not close the connection. A plain `with db() as conn:` here leaked one file
    descriptor per request until the 1024 FD limit caused HTTP 500 errors.
    """
    conn = sqlite3.connect(DB_PATH, timeout=15)
    conn.row_factory = sqlite3.Row
    try:
        conn.execute("PRAGMA foreign_keys=ON")
        yield conn
        conn.commit()
    except BaseException:
        try:
            conn.rollback()
        except Exception:
            pass
        raise
    finally:
        conn.close()


def init_db() -> None:
    os.makedirs(DATA_DIR, mode=0o700, exist_ok=True)
    with DB_LOCK, db() as conn:
        conn.executescript(
            """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS devices(
              device_id TEXT PRIMARY KEY,
              token_hash TEXT UNIQUE NOT NULL,
              name TEXT NOT NULL,
              created_at INTEGER NOT NULL,
              last_seen_at INTEGER
            );
            CREATE TABLE IF NOT EXISTS shares(
              id TEXT PRIMARY KEY,
              owner_device_id TEXT NOT NULL,
              profile_id TEXT NOT NULL,
              label TEXT NOT NULL,
              plan TEXT NOT NULL,
              account_id TEXT NOT NULL,
              email TEXT NOT NULL,
              auth_enc BLOB,
              nonce BLOB,
              auth_version INTEGER NOT NULL DEFAULT 1,
              state TEXT NOT NULL DEFAULT 'active',
              created_at INTEGER NOT NULL,
              closed_at INTEGER,
              lease_id TEXT,
              lease_holder TEXT,
              lease_expires_at INTEGER,
              lease_started_at INTEGER
            );
            CREATE TABLE IF NOT EXISTS invites(
              id TEXT PRIMARY KEY,
              share_id TEXT NOT NULL,
              code_hash TEXT UNIQUE NOT NULL,
              created_at INTEGER NOT NULL,
              expires_at INTEGER NOT NULL,
              max_uses INTEGER NOT NULL,
              uses INTEGER NOT NULL DEFAULT 0,
              revoked_at INTEGER
            );
            CREATE TABLE IF NOT EXISTS members(
              share_id TEXT NOT NULL,
              device_id TEXT NOT NULL,
              display_name TEXT NOT NULL,
              joined_at INTEGER NOT NULL,
              state TEXT NOT NULL DEFAULT 'active',
              revoked_at INTEGER,
              PRIMARY KEY(share_id, device_id)
            );
            CREATE TABLE IF NOT EXISTS blocked(
              share_id TEXT NOT NULL,
              device_id TEXT NOT NULL,
              blocked_at INTEGER NOT NULL,
              PRIMARY KEY(share_id, device_id)
            );
            CREATE INDEX IF NOT EXISTS idx_shares_owner ON shares(owner_device_id);
            CREATE INDEX IF NOT EXISTS idx_members_device ON members(device_id);
            CREATE INDEX IF NOT EXISTS idx_invites_share ON invites(share_id);
            """
        )
        member_columns = {row["name"] for row in conn.execute("PRAGMA table_info(members)")}
        if "label" not in member_columns:
            conn.execute("ALTER TABLE members ADD COLUMN label TEXT")


class ApiError(Exception):
    def __init__(self, status: int, code: str, message: str, extra: dict | None = None):
        super().__init__(message)
        self.status = status
        self.code = code
        self.message = message
        self.extra = extra or {}


def auth_from_blob(auth_b64: str) -> tuple[bytes, dict, dict]:
    if not isinstance(auth_b64, str) or len(auth_b64) > 400_000:
        raise ApiError(400, "bad_auth", "Файл входа слишком большой или отсутствует.")
    try:
        raw = base64.b64decode(auth_b64, validate=True)
        if len(raw) > 262_144:
            raise ValueError("too large")
        obj = json.loads(raw.decode("utf-8"))
        if not isinstance(obj, dict):
            raise ValueError("not object")
        if obj.get("auth_mode") not in (None, "", "chatgpt"):
            raise ValueError("mode")
        tokens = obj.get("tokens")
        if not isinstance(tokens, dict):
            raise ValueError("tokens")
        access = tokens.get("access_token")
        refresh = tokens.get("refresh_token")
        id_token = tokens.get("id_token")
        if not all(isinstance(x, str) and x for x in (access, refresh, id_token)):
            raise ValueError("missing tokens")
        parts = id_token.split(".")
        if len(parts) != 3:
            raise ValueError("jwt")
        claims = json.loads(b64d(parts[1]).decode("utf-8"))
        auth_claim = claims.get("https://api.openai.com/auth") or {}
        if not isinstance(auth_claim, dict):
            auth_claim = {}
        account_id = tokens.get("account_id") or auth_claim.get("chatgpt_account_id") or ""
        sub = claims.get("sub") or ""
        if not account_id or not sub:
            raise ValueError("identity")
        email = claims.get("email") or ""
        if not email:
            profile = claims.get("https://api.openai.com/profile") or {}
            if isinstance(profile, dict):
                email = profile.get("email") or ""
        plan = auth_claim.get("chatgpt_plan_type") or ""
        info = {
            "profileId": f"{sub}|{account_id}",
            "accountId": account_id,
            "email": str(email),
            "plan": str(plan),
        }
        return raw, obj, info
    except ApiError:
        raise
    except Exception:
        raise ApiError(400, "bad_auth", "Нужен корректный auth.json от входа ChatGPT.")


def jwt_exp(token: str) -> int | None:
    try:
        parts = token.split(".")
        if len(parts) != 3:
            return None
        claims = json.loads(b64d(parts[1]).decode("utf-8"))
        exp = claims.get("exp")
        return int(exp) if isinstance(exp, (int, float)) else None
    except Exception:
        return None


def refresh_auth_if_needed(row: sqlite3.Row) -> dict:
    """Refresh an expiring access token on the server. Returns auth object.

    The caller holds DB_LOCK and passes a live sqlite Row for an active share.
    """
    share_id = row["id"]
    if row["auth_enc"] is None or row["nonce"] is None:
        raise ApiError(409, "auth_missing", "Вход для этого доступа удалён.")
    raw = decrypt_blob(share_id, row["auth_enc"], row["nonce"])
    auth = json.loads(raw.decode("utf-8"))
    tokens = auth.get("tokens") or {}
    access = tokens.get("access_token") or ""
    exp = jwt_exp(access)
    now = now_ts()
    if exp is None or exp > now + REFRESH_SKEW:
        return auth
    refresh = tokens.get("refresh_token") or ""
    if not refresh:
        raise ApiError(409, "auth_expired", "Вход истёк. Владелец должен войти заново и обновить доступ.")
    body = urllib.parse.urlencode({
        "grant_type": "refresh_token",
        "refresh_token": refresh,
        "client_id": OAUTH_CLIENT_ID,
    }).encode("ascii")
    request = urllib.request.Request(
        OAUTH_TOKEN_URL, data=body, method="POST",
        headers={"Content-Type": "application/x-www-form-urlencoded", "Accept": "application/json"},
    )
    try:
        with urllib.request.urlopen(request, timeout=8) as response:
            payload = json.loads(response.read(1024 * 1024).decode("utf-8"))
    except urllib.error.HTTPError as exc:
        if exc.code in (400, 401, 403):
            raise ApiError(409, "auth_expired", "Вход истёк или отозван. Владелец должен войти заново и обновить доступ.")
        if exc.code == 429:
            raise ApiError(429, "rate_limited", "OpenAI временно ограничил обновление входа (429).")
        raise ApiError(502, "oauth_error", f"Сервис входа вернул ошибку {exc.code}.")
    except Exception:
        if exp > now + 60:
            return auth
        raise ApiError(502, "oauth_network", "Сервер не смог обновить вход: проверь сеть.")
    new_access = payload.get("access_token") if isinstance(payload, dict) else None
    if not isinstance(new_access, str) or not new_access:
        raise ApiError(502, "oauth_bad", "Сервис входа не вернул новый токен.")
    new_refresh = payload.get("refresh_token")
    new_id = payload.get("id_token")
    old_id = tokens.get("id_token") or ""
    tokens["access_token"] = new_access
    if isinstance(new_refresh, str) and new_refresh:
        tokens["refresh_token"] = new_refresh
    if isinstance(new_id, str) and new_id:
        id_exp = jwt_exp(new_id)
        if id_exp is None or id_exp <= now + 60:
            raise ApiError(502, "oauth_bad", "Сервис входа вернул некорректный id_token.")
        tokens["id_token"] = new_id
    else:
        tokens["id_token"] = old_id
    auth["tokens"] = tokens
    auth["last_refresh"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")
    raw2, _, info = auth_from_blob(base64.b64encode(json.dumps(auth, ensure_ascii=False).encode("utf-8")).decode("ascii"))
    if info["profileId"] != row["profile_id"]:
        raise ApiError(409, "auth_mismatch", "Сервис входа вернул данные другого аккаунта.")
    cipher, nonce = encrypt_blob(share_id, raw2)
    with db() as conn:
        conn.execute(
            "UPDATE shares SET auth_enc=?, nonce=?, auth_version=auth_version+1 WHERE id=?",
            (cipher, nonce, share_id),
        )
    LOG.info("share %s: access token refreshed on server", share_id)
    return auth


def lease_active(row: sqlite3.Row, now: int | None = None) -> bool:
    now = now_ts() if now is None else now
    return bool(row["lease_id"] and row["lease_holder"] and row["lease_expires_at"] and row["lease_expires_at"] > now)


def lease_view(conn: sqlite3.Connection, row: sqlite3.Row, viewer_id: str) -> dict | None:
    if not lease_active(row):
        return None
    return {
        "leaseId": row["lease_id"],
        "holderDeviceId": row["lease_holder"],
        "holderName": member_display_name(conn, row["id"], row["lease_holder"]),
        "isOwner": row["owner_device_id"] == row["lease_holder"],
        "mine": row["lease_holder"] == viewer_id,
        "expiresAt": row["lease_expires_at"],
    }


def display_device(device_id: str) -> str:
    with db() as conn:
        row = conn.execute("SELECT name FROM devices WHERE device_id=?", (device_id,)).fetchone()
    return row["name"] if row else "Устройство"


def member_display_name(conn: sqlite3.Connection, share_id: str, device_id: str) -> str:
    member = conn.execute("SELECT label FROM members WHERE share_id=? AND device_id=?", (share_id, device_id)).fetchone()
    if member is not None and member["label"]:
        return member["label"]
    device = conn.execute("SELECT name FROM devices WHERE device_id=?", (device_id,)).fetchone()
    return device["name"] if device else "Устройство"


def require_device(conn: sqlite3.Connection, headers) -> sqlite3.Row:
    auth = headers.get("Authorization") or ""
    if not auth.startswith("Bearer "):
        raise ApiError(401, "unauthorized", "Нужна авторизация устройства.")
    token = auth[7:].strip()
    if len(token) < 20 or len(token) > 200:
        raise ApiError(401, "unauthorized", "Неверный токен устройства.")
    row = conn.execute("SELECT * FROM devices WHERE token_hash=?", (hash_secret(token),)).fetchone()
    if row is None:
        raise ApiError(401, "unauthorized", "Устройство не зарегистрировано.")
    conn.execute("UPDATE devices SET last_seen_at=? WHERE device_id=?", (now_ts(), row["device_id"]))
    return row


def make_invite(conn: sqlite3.Connection, share_id: str, ttl_hours: int, max_uses: int) -> dict:
    ttl_hours = max(1, min(720, int(ttl_hours)))
    max_uses = max(1, min(20, int(max_uses)))
    invite_id = "inv_" + secrets.token_hex(8)
    code = "cv1_" + secrets.token_urlsafe(32)
    now = now_ts()
    expires = now + ttl_hours * 3600
    conn.execute(
        "INSERT INTO invites(id, share_id, code_hash, created_at, expires_at, max_uses, uses) VALUES(?,?,?,?,?,?,0)",
        (invite_id, share_id, hash_secret(code), now, expires, max_uses),
    )
    return {"id": invite_id, "code": code, "expiresAt": expires, "maxUses": max_uses, "uses": 0}


def normalize_invite(raw: str) -> str:
    code = (raw or "").strip()
    for prefix in ("vaultshare://invite/", "codexvault://invite/", "https://invite/"):
        if code.startswith(prefix):
            code = code[len(prefix):]
            break
    return code.strip()


def share_summary_owned(conn: sqlite3.Connection, row: sqlite3.Row, viewer_id: str) -> dict:
    now = now_ts()
    members = []
    for m in conn.execute(
        "SELECT m.*, d.name AS current_name FROM members m LEFT JOIN devices d ON d.device_id=m.device_id WHERE m.share_id=? ORDER BY m.joined_at",
        (row["id"],),
    ):
        members.append({
            "deviceId": m["device_id"],
            "name": m["current_name"] or m["display_name"],
            "label": m["label"] or "",
            "state": m["state"],
            "joinedAt": m["joined_at"],
            "revokedAt": m["revoked_at"],
        })
    invites = []
    for inv in conn.execute(
        "SELECT id, created_at, expires_at, max_uses, uses, revoked_at FROM invites WHERE share_id=? ORDER BY created_at DESC",
        (row["id"],),
    ):
        state = "revoked" if inv["revoked_at"] else ("expired" if inv["expires_at"] <= now else ("used" if inv["uses"] >= inv["max_uses"] else "active"))
        invites.append({
            "id": inv["id"], "createdAt": inv["created_at"], "expiresAt": inv["expires_at"],
            "maxUses": inv["max_uses"], "uses": inv["uses"], "revokedAt": inv["revoked_at"], "state": state,
        })
    return {
        "id": row["id"],
        "profileId": row["profile_id"],
        "label": row["label"],
        "plan": row["plan"],
        "email": row["email"],
        "state": row["state"],
        "createdAt": row["created_at"],
        "closedAt": row["closed_at"],
        "authVersion": row["auth_version"],
        "members": members,
        "invites": invites,
        "lease": lease_view(conn, row, viewer_id),
    }


def share_summary_shared(conn: sqlite3.Connection, member: sqlite3.Row, viewer_id: str) -> dict:
    row = conn.execute("SELECT * FROM shares WHERE id=?", (member["share_id"],)).fetchone()
    if row is None:
        return {"shareId": member["share_id"], "state": "closed", "revokedAt": member["revoked_at"]}
    owner = conn.execute("SELECT name FROM devices WHERE device_id=?", (row["owner_device_id"],)).fetchone()
    state = member["state"]
    revoked_at = member["revoked_at"]
    if row["state"] != "active":
        state = "closed"
        revoked_at = revoked_at or row["closed_at"] or now_ts()
    return {
        "shareId": row["id"],
        "profileId": row["profile_id"],
        "label": row["label"],
        "plan": row["plan"],
        "ownerName": owner["name"] if owner else "Владелец",
        "ownerDeviceId": row["owner_device_id"],
        "state": state,
        "joinedAt": member["joined_at"],
        "revokedAt": revoked_at,
        "authVersion": row["auth_version"],
        "lease": lease_view(conn, row, viewer_id),
    }


class Handler(BaseHTTPRequestHandler):
    server_version = "CodexVaultShare/1.0"
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        LOG.info("%s %s", self.address_string(), fmt % args)

    def send_json(self, status: int, payload: dict) -> None:
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def read_json(self, required: bool = True) -> dict:
        length_raw = self.headers.get("Content-Length") or "0"
        try:
            length = int(length_raw)
        except ValueError:
            raise ApiError(400, "bad_request", "Некорректный Content-Length.")
        if length > MAX_BODY:
            raise ApiError(413, "too_large", "Слишком большой запрос.")
        if length == 0:
            if required:
                raise ApiError(400, "bad_request", "Ожидается JSON.")
            return {}
        data = self.rfile.read(length)
        try:
            obj = json.loads(data.decode("utf-8"))
        except Exception:
            raise ApiError(400, "bad_json", "Некорректный JSON.")
        if not isinstance(obj, dict):
            raise ApiError(400, "bad_json", "Ожидается JSON-объект.")
        return obj

    def handle_api(self, method: str) -> tuple[int, dict]:
        parsed = urllib.parse.urlparse(self.path)
        path = parsed.path.rstrip("/") or "/"
        parts = [urllib.parse.unquote(p) for p in path.split("/") if p]
        if method == "GET" and path == "/health":
            return 200, {"ok": True, "service": "codex-vault-share", "time": now_ts(), "version": 1}
        if method == "POST" and path == "/v1/register":
            return self.register()
        if len(parts) < 2 or parts[0] != "v1":
            raise ApiError(404, "not_found", "Метод не найден.")

        with DB_LOCK, db() as conn:
            device = require_device(conn, self.headers)
            dev_id = device["device_id"]

            if parts == ["v1", "shares"] and method == "GET":
                owned = [share_summary_owned(conn, r, dev_id) for r in conn.execute(
                    "SELECT * FROM shares WHERE owner_device_id=? ORDER BY created_at DESC", (dev_id,)).fetchall()]
                shared = []
                for m in conn.execute("SELECT * FROM members WHERE device_id=? ORDER BY joined_at DESC", (dev_id,)).fetchall():
                    shared.append(share_summary_shared(conn, m, dev_id))
                return 200, {"serverTime": now_ts(), "owned": owned, "shared": shared}

            if parts == ["v1", "shares"] and method == "POST":
                return self.create_share(conn, device)

            if parts == ["v1", "invites", "accept"] and method == "POST":
                return self.accept_invite(conn, device)

            if len(parts) >= 3 and parts[0] == "v1" and parts[1] == "shares":
                share_id = parts[2]
                row = conn.execute("SELECT * FROM shares WHERE id=?", (share_id,)).fetchone()
                if row is None:
                    raise ApiError(404, "share_not_found", "Общий доступ не найден.")
                is_owner = row["owner_device_id"] == dev_id
                member = conn.execute("SELECT * FROM members WHERE share_id=? AND device_id=?", (share_id, dev_id)).fetchone()

                if parts == ["v1", "shares", share_id, "lease"] and method == "POST":
                    return self.acquire_lease(conn, row, device, is_owner, member)
                if parts == ["v1", "shares", share_id, "lease", "renew"] and method == "POST":
                    body = self.read_json(required=False)
                    lease_id = body.get("leaseId")
                    if not (lease_active(row) and row["lease_holder"] == dev_id and row["lease_id"] == lease_id):
                        raise ApiError(409, "lease_lost", "Аренда больше не активна.")
                    expires = now_ts() + LEASE_TTL
                    conn.execute("UPDATE shares SET lease_expires_at=? WHERE id=?", (expires, share_id))
                    return 200, {"leaseId": lease_id, "expiresAt": expires}
                if parts == ["v1", "shares", share_id, "lease", "release"] and method == "POST":
                    body = self.read_json(required=False)
                    if lease_active(row) and row["lease_holder"] == dev_id and row["lease_id"] == body.get("leaseId"):
                        conn.execute("UPDATE shares SET lease_id=NULL, lease_holder=NULL, lease_expires_at=NULL, lease_started_at=NULL WHERE id=?", (share_id,))
                    return 200, {"ok": True}
                if parts == ["v1", "shares", share_id, "auth"] and method == "PUT":
                    return self.update_auth(conn, row, device, is_owner, member)
                if parts == ["v1", "shares", share_id, "invites"] and method == "POST":
                    if not is_owner:
                        raise ApiError(403, "forbidden", "Только владелец может создать приглашение.")
                    if row["state"] != "active":
                        raise ApiError(409, "share_closed", "Общий доступ закрыт.")
                    body = self.read_json(required=False)
                    inv = make_invite(conn, share_id, body.get("ttlHours", 24), body.get("maxUses", 1))
                    return 200, {"invite": inv, "share": share_summary_owned(conn, row, dev_id)}
                if len(parts) == 5 and parts[3] == "members" and method == "PUT":
                    if not is_owner:
                        raise ApiError(403, "forbidden", "Только владелец может переименовать участника.")
                    return self.rename_member(conn, row, parts[4])
                if len(parts) == 5 and parts[3] == "members" and method == "DELETE":
                    if not is_owner:
                        raise ApiError(403, "forbidden", "Только владелец может отозвать участника.")
                    return self.revoke_member(conn, row, parts[4])
                if parts == ["v1", "shares", share_id] and method == "DELETE":
                    if not is_owner:
                        raise ApiError(403, "forbidden", "Только владелец может закрыть доступ.")
                    now = now_ts()
                    conn.execute(
                        "UPDATE shares SET state='closed', closed_at=?, auth_enc=NULL, nonce=NULL, lease_id=NULL, lease_holder=NULL, lease_expires_at=NULL, lease_started_at=NULL WHERE id=?",
                        (now, share_id),
                    )
                    conn.execute("UPDATE members SET state='revoked', revoked_at=COALESCE(revoked_at, ?) WHERE share_id=?", (now, share_id))
                    conn.execute("UPDATE invites SET revoked_at=COALESCE(revoked_at, ?) WHERE share_id=?", (now, share_id))
                    return 200, {"ok": True}

            if len(parts) == 3 and parts[0] == "v1" and parts[1] == "invites" and method == "DELETE":
                invite_id = parts[2]
                inv = conn.execute("SELECT i.*, s.owner_device_id FROM invites i JOIN shares s ON s.id=i.share_id WHERE i.id=?", (invite_id,)).fetchone()
                if inv is None:
                    raise ApiError(404, "invite_not_found", "Приглашение не найдено.")
                if inv["owner_device_id"] != dev_id:
                    raise ApiError(403, "forbidden", "Только владелец может отозвать приглашение.")
                conn.execute("UPDATE invites SET revoked_at=COALESCE(revoked_at, ?) WHERE id=?", (now_ts(), invite_id))
                return 200, {"ok": True}

        raise ApiError(404, "not_found", "Метод не найден.")

    def register(self) -> tuple[int, dict]:
        body = self.read_json(required=False)
        name = str(body.get("name") or "Vault").strip()[:64] or "Vault"
        token = secrets.token_urlsafe(32)
        device_id = "dev_" + secrets.token_hex(8)
        now = now_ts()
        with DB_LOCK, db() as conn:
            conn.execute("INSERT INTO devices(device_id, token_hash, name, created_at, last_seen_at) VALUES(?,?,?,?,?)",
                         (device_id, hash_secret(token), name, now, now))
        LOG.info("registered device %s", device_id)
        return 200, {"deviceId": device_id, "deviceToken": token, "serverTime": now}

    def create_share(self, conn: sqlite3.Connection, device: sqlite3.Row) -> tuple[int, dict]:
        body = self.read_json()
        raw, _, info = auth_from_blob(body.get("authBlob"))
        label = str(body.get("label") or "Аккаунт ChatGPT").strip()[:72] or "Аккаунт ChatGPT"
        plan = info["plan"] or str(body.get("plan") or "")
        profile_id = info["profileId"]
        now = now_ts()
        existing = conn.execute(
            "SELECT * FROM shares WHERE owner_device_id=? AND profile_id=? AND state='active' ORDER BY created_at DESC LIMIT 1",
            (device["device_id"], profile_id),
        ).fetchone()
        if existing is not None:
            share_id = existing["id"]
            if not lease_active(existing) or existing["lease_holder"] == device["device_id"]:
                cipher, nonce = encrypt_blob(share_id, raw)
                conn.execute("UPDATE shares SET label=?, plan=?, email=?, auth_enc=?, nonce=?, auth_version=auth_version+1 WHERE id=?",
                             (label, plan, info["email"], cipher, nonce, share_id))
            inv = make_invite(conn, share_id, body.get("inviteTtlHours", 24), body.get("maxUses", 1))
            row = conn.execute("SELECT * FROM shares WHERE id=?", (share_id,)).fetchone()
            return 200, {"shareId": share_id, "created": False, "invite": inv, "share": share_summary_owned(conn, row, device["device_id"])}
        share_id = "shr_" + secrets.token_hex(12)
        cipher, nonce = encrypt_blob(share_id, raw)
        conn.execute(
            "INSERT INTO shares(id, owner_device_id, profile_id, label, plan, account_id, email, auth_enc, nonce, auth_version, state, created_at) VALUES(?,?,?,?,?,?,?,?,?,1,'active',?)",
            (share_id, device["device_id"], profile_id, label, plan, info["accountId"], info["email"], cipher, nonce, now),
        )
        inv = make_invite(conn, share_id, body.get("inviteTtlHours", 24), body.get("maxUses", 1))
        row = conn.execute("SELECT * FROM shares WHERE id=?", (share_id,)).fetchone()
        LOG.info("share %s created by device %s", share_id, device["device_id"])
        return 200, {"shareId": share_id, "created": True, "invite": inv, "share": share_summary_owned(conn, row, device["device_id"])}

    def accept_invite(self, conn: sqlite3.Connection, device: sqlite3.Row) -> tuple[int, dict]:
        body = self.read_json()
        code = normalize_invite(str(body.get("code") or ""))
        if len(code) < 20 or len(code) > 200:
            raise ApiError(400, "bad_invite", "Приглашение не распознано.")
        inv = conn.execute("SELECT * FROM invites WHERE code_hash=?", (hash_secret(code),)).fetchone()
        now = now_ts()
        if inv is None or inv["revoked_at"] is not None:
            raise ApiError(404, "invite_invalid", "Приглашение недействительно или отозвано.")
        if inv["expires_at"] <= now:
            raise ApiError(410, "invite_expired", "Срок приглашения истёк.")
        if inv["uses"] >= inv["max_uses"]:
            raise ApiError(409, "invite_used", "Приглашение уже использовано.")
        row = conn.execute("SELECT * FROM shares WHERE id=?", (inv["share_id"],)).fetchone()
        if row is None or row["state"] != "active":
            raise ApiError(409, "share_closed", "Общий доступ закрыт.")
        if row["owner_device_id"] == device["device_id"]:
            return 200, {"shareId": row["id"], "owned": True, "alreadyOwner": True,
                         "label": row["label"], "plan": row["plan"], "state": "active"}
        blocked = conn.execute("SELECT 1 FROM blocked WHERE share_id=? AND device_id=?", (row["id"], device["device_id"])).fetchone()
        if blocked is not None:
            raise ApiError(403, "blocked", "Доступ этого устройства был отозван владельцем.")
        member = conn.execute("SELECT * FROM members WHERE share_id=? AND device_id=?", (row["id"], device["device_id"])).fetchone()
        if member is None:
            conn.execute("INSERT INTO members(share_id, device_id, display_name, joined_at, state) VALUES(?,?,?,?, 'active')",
                         (row["id"], device["device_id"], device["name"], now))
            conn.execute("UPDATE invites SET uses=uses+1 WHERE id=?", (inv["id"],))
        elif member["state"] != "active":
            raise ApiError(403, "blocked", "Доступ этого устройства был отозван владельцем.")
        owner = conn.execute("SELECT name FROM devices WHERE device_id=?", (row["owner_device_id"],)).fetchone()
        return 200, {"shareId": row["id"], "owned": False, "label": row["label"], "plan": row["plan"],
                     "ownerName": owner["name"] if owner else "Владелец", "state": "active"}

    def acquire_lease(self, conn: sqlite3.Connection, row: sqlite3.Row, device: sqlite3.Row, is_owner: bool, member: sqlite3.Row | None) -> tuple[int, dict]:
        share_id = row["id"]
        now = now_ts()
        if row["state"] != "active":
            raise ApiError(409, "share_closed", "Общий доступ закрыт.")
        if not is_owner:
            if member is None or member["state"] != "active":
                raise ApiError(403, "not_member", "Вы не участник этого доступа.")
            blocked = conn.execute("SELECT 1 FROM blocked WHERE share_id=? AND device_id=?", (share_id, device["device_id"])).fetchone()
            if blocked is not None:
                raise ApiError(403, "blocked", "Доступ отозван владельцем.")
            if lease_active(row, now) and row["lease_holder"] != device["device_id"]:
                holder_name = member_display_name(conn, share_id, row["lease_holder"])
                raise ApiError(409, "lease_busy", f"Аккаунт сейчас использует {holder_name}.",
                               {"holderName": holder_name, "holderIsOwner": row["lease_holder"] == row["owner_device_id"],
                                "expiresAt": row["lease_expires_at"]})
        if row["lease_id"] and row["lease_holder"] == device["device_id"] and lease_active(row, now):
            lease_id = row["lease_id"]
        else:
            lease_id = "lease_" + secrets.token_hex(12)
        auth = refresh_auth_if_needed(row)
        row = conn.execute("SELECT * FROM shares WHERE id=?", (share_id,)).fetchone()
        expires = now + LEASE_TTL
        conn.execute(
            "UPDATE shares SET lease_id=?, lease_holder=?, lease_expires_at=?, lease_started_at=? WHERE id=?",
            (lease_id, device["device_id"], expires, row["lease_started_at"] if row["lease_holder"] == device["device_id"] and row["lease_id"] == lease_id and row["lease_started_at"] else now, share_id),
        )
        owner = conn.execute("SELECT name FROM devices WHERE device_id=?", (row["owner_device_id"],)).fetchone()
        raw = json.dumps(auth, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        return 200, {
            "shareId": share_id, "leaseId": lease_id, "expiresAt": expires,
            "authVersion": row["auth_version"], "authBlob": base64.b64encode(raw).decode("ascii"),
            "label": row["label"], "plan": row["plan"], "profileId": row["profile_id"],
            "ownerName": owner["name"] if owner else "Владелец", "isOwner": is_owner,
        }

    def update_auth(self, conn: sqlite3.Connection, row: sqlite3.Row, device: sqlite3.Row, is_owner: bool, member: sqlite3.Row | None) -> tuple[int, dict]:
        share_id = row["id"]
        if row["state"] != "active":
            raise ApiError(409, "share_closed", "Общий доступ закрыт.")
        body = self.read_json()
        lease_id = body.get("leaseId")
        if is_owner:
            if lease_active(row) and row["lease_holder"] != device["device_id"]:
                raise ApiError(409, "lease_busy", "Аккаунт сейчас используется другим устройством.")
            if lease_active(row) and row["lease_holder"] == device["device_id"] and lease_id and row["lease_id"] != lease_id:
                raise ApiError(409, "lease_lost", "Аренда больше не активна.")
        else:
            if member is None or member["state"] != "active":
                raise ApiError(403, "not_member", "Вы не участник этого доступа.")
            if not (lease_active(row) and row["lease_holder"] == device["device_id"] and row["lease_id"] == lease_id):
                raise ApiError(409, "lease_lost", "Аренда больше не активна.")
        try:
            base_version = int(body.get("baseVersion"))
        except Exception:
            raise ApiError(400, "bad_version", "Не указана версия входа.")
        if base_version != row["auth_version"]:
            raise ApiError(409, "version_conflict", "Вход уже обновлён другим устройством.",
                           {"currentVersion": row["auth_version"]})
        raw, _, info = auth_from_blob(body.get("authBlob"))
        if info["profileId"] != row["profile_id"]:
            raise ApiError(409, "auth_mismatch", "Файл входа относится к другому аккаунту.")
        cipher, nonce = encrypt_blob(share_id, raw)
        conn.execute("UPDATE shares SET auth_enc=?, nonce=?, auth_version=auth_version+1, plan=? WHERE id=?",
                     (cipher, nonce, info["plan"] or row["plan"], share_id))
        return 200, {"version": row["auth_version"] + 1}

    def rename_member(self, conn: sqlite3.Connection, row: sqlite3.Row, target: str) -> tuple[int, dict]:
        share_id = row["id"]
        if not target:
            raise ApiError(400, "bad_member", "Не указано устройство.")
        member = conn.execute("SELECT * FROM members WHERE share_id=? AND device_id=?", (share_id, target)).fetchone()
        if member is None:
            raise ApiError(404, "member_not_found", "Участник не найден.")
        body = self.read_json(required=False)
        raw = body.get("label")
        label = "" if raw is None else str(raw).strip()[:64]
        conn.execute("UPDATE members SET label=? WHERE share_id=? AND device_id=?", (label or None, share_id, target))
        LOG.info("member %s renamed in share %s", target, share_id)
        return 200, {"ok": True, "deviceId": target, "label": label,
                     "name": member_display_name(conn, share_id, target)}

    def revoke_member(self, conn: sqlite3.Connection, row: sqlite3.Row, target: str) -> tuple[int, dict]:
        share_id = row["id"]
        if not target:
            raise ApiError(400, "bad_member", "Не указано устройство.")
        member = conn.execute("SELECT * FROM members WHERE share_id=? AND device_id=?", (share_id, target)).fetchone()
        if member is None:
            raise ApiError(404, "member_not_found", "Участник не найден.")
        now = now_ts()
        conn.execute("UPDATE members SET state='revoked', revoked_at=COALESCE(revoked_at, ?) WHERE share_id=? AND device_id=?", (now, share_id, target))
        conn.execute("INSERT OR REPLACE INTO blocked(share_id, device_id, blocked_at) VALUES(?,?,?)", (share_id, target, now))
        if row["lease_holder"] == target and lease_active(row):
            conn.execute("UPDATE shares SET lease_id=NULL, lease_holder=NULL, lease_expires_at=NULL, lease_started_at=NULL WHERE id=?", (share_id,))
        LOG.info("member %s revoked from share %s", target, share_id)
        return 200, {"ok": True}

    def do_GET(self):
        self.dispatch("GET")

    def do_POST(self):
        self.dispatch("POST")

    def do_PUT(self):
        self.dispatch("PUT")

    def do_DELETE(self):
        self.dispatch("DELETE")

    def dispatch(self, method: str):
        try:
            status, payload = self.handle_api(method)
            self.send_json(status, payload)
        except ApiError as exc:
            out = {"error": exc.code, "message": exc.message}
            out.update(exc.extra)
            self.send_json(exc.status, out)
        except Exception:
            LOG.exception("unhandled error on %s %s", method, self.path)
            self.send_json(500, {"error": "internal", "message": "Внутренняя ошибка сервера."})


class Server(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True


def main() -> None:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s", stream=sys.stderr)
    init_db()
    server = Server((HOST, PORT), Handler)
    LOG.info("listening on %s:%s", HOST, PORT)
    try:
        server.serve_forever(poll_interval=0.5)
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
