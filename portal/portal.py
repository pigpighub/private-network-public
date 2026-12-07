import argparse
import hashlib
import hmac
import json
import os
import re
import secrets
import sqlite3
import time
from contextlib import contextmanager
from pathlib import Path

from flask import Flask, Response, abort, g, jsonify, redirect, render_template, request, session, url_for
from werkzeug.security import check_password_hash, generate_password_hash


BASE = "/join"
INVITE_LIFETIME = 7 * 86400
DEVICE_SESSION_LIFETIME = 90 * 86400
INVITE_ALPHABET = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"
SHORT_INVITE = re.compile(r"[A-Za-z2-9]{4}[- ]?[A-Za-z2-9]{4}")
USERNAME = re.compile(r"[a-z0-9][a-z0-9_.-]{2,31}")
HOST_ID = re.compile(r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}", re.I)
SHA256 = re.compile(r"[0-9a-f]{64}")
DATABASE_SCHEMA = """
CREATE TABLE IF NOT EXISTS accounts (
    id INTEGER PRIMARY KEY,
    username TEXT NOT NULL UNIQUE,
    password_hash TEXT NOT NULL,
    is_owner INTEGER NOT NULL CHECK (is_owner IN (0, 1)),
    network_name TEXT NOT NULL UNIQUE,
    network_secret TEXT NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS one_owner ON accounts(is_owner) WHERE is_owner = 1;
CREATE TABLE IF NOT EXISTS invites (
    digest TEXT PRIMARY KEY,
    issuer_id INTEGER REFERENCES accounts(id),
    expires_at INTEGER NOT NULL,
    used_by INTEGER REFERENCES accounts(id)
);
CREATE TABLE IF NOT EXISTS device_sessions (
    digest TEXT PRIMARY KEY,
    account_id INTEGER NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    expires_at INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS sunshine_hosts (
    account_id INTEGER NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    host_id TEXT NOT NULL,
    name TEXT NOT NULL,
    mesh_name TEXT NOT NULL,
    certificate_sha256 TEXT NOT NULL,
    PRIMARY KEY (account_id, host_id)
);
"""


class RegistrationError(Exception):
    pass


@contextmanager
def database(path):
    connection = sqlite3.connect(path, timeout=5)
    connection.row_factory = sqlite3.Row
    connection.execute("PRAGMA foreign_keys = ON")
    try:
        with connection:
            yield connection
    finally:
        connection.close()


def initialize(path):
    with database(path) as db:
        db.execute("PRAGMA journal_mode = WAL")
        db.executescript(DATABASE_SCHEMA)


def invite_digest(code):
    if SHORT_INVITE.fullmatch(code):
        code = code.replace("-", "").replace(" ", "").upper()
    return hashlib.sha256(code.encode()).hexdigest()


def create_invite(db, issuer_id):
    expires_at = int(time.time()) + INVITE_LIFETIME
    for _ in range(8):
        code = "".join(secrets.choice(INVITE_ALPHABET) for _ in range(8))
        inserted = db.execute(
            "INSERT INTO invites(digest, issuer_id, expires_at) VALUES (?, ?, ?) "
            "ON CONFLICT(digest) DO NOTHING",
            (invite_digest(code), issuer_id, expires_at),
        )
        if inserted.rowcount:
            return f"{code[:4]}-{code[4:]}"
    raise RuntimeError("Could not issue a unique invite")


def create_owner_invite(path):
    with database(path) as db:
        db.execute("BEGIN IMMEDIATE")
        if db.execute("SELECT 1 FROM accounts WHERE is_owner = 1").fetchone():
            raise RegistrationError("Owner already exists")
        db.execute("DELETE FROM invites WHERE issuer_id IS NULL AND used_by IS NULL")
        return create_invite(db, None)


def register_account(db_path, username, password, code):
    if not USERNAME.fullmatch(username):
        raise RegistrationError("用户名需为 3–32 位小写字母、数字、点、下划线或短横线，并以字母或数字开头。")
    if not 8 <= len(password) <= 128:
        raise RegistrationError("请输入至少 8 个字符的密码。")
    digest = invite_digest(code)
    with database(db_path) as db:
        if not db.execute(
            "SELECT 1 FROM invites WHERE digest = ? AND used_by IS NULL AND expires_at > ?",
            (digest, int(time.time())),
        ).fetchone():
            raise RegistrationError("邀请码无效、已使用或已过期。")
    password_hash = generate_password_hash(password)
    with database(db_path) as db:
        db.execute("BEGIN IMMEDIATE")
        invite = db.execute(
            "SELECT issuer_id FROM invites WHERE digest = ? AND used_by IS NULL AND expires_at > ?",
            (digest, int(time.time())),
        ).fetchone()
        if invite is None:
            raise RegistrationError("邀请码无效、已使用或已过期。")
        if db.execute("SELECT 1 FROM accounts WHERE username = ?", (username,)).fetchone():
            raise RegistrationError("这个用户名已被使用。")
        account = db.execute(
            """INSERT INTO accounts(username, password_hash, is_owner, network_name, network_secret)
               VALUES (?, ?, ?, ?, ?)""",
            (username, password_hash, invite["issuer_id"] is None,
             "cna-" + secrets.token_hex(12), secrets.token_urlsafe(32)),
        ).lastrowid
        db.execute("UPDATE invites SET used_by = ? WHERE digest = ?", (account, digest))
        return account


def profile(account, peers):
    lines = ["dhcp = true", "", "[network_identity]",
             "network_name = " + json.dumps(account["network_name"]),
             "network_secret = " + json.dumps(account["network_secret"])]
    for peer in peers:
        lines.extend(("", "[[peer]]", "uri = " + json.dumps(peer)))
    return "\n".join(lines) + "\n"


def relay_ticket(account):
    return hmac.new(account["network_secret"].encode(), b"private-network-hk-relay:v1", hashlib.sha256).hexdigest()


def session_digest(token):
    return hashlib.sha256(token.encode("ascii")).hexdigest()


def create_app(db_path=None, secret_key=None, secure_cookie=True):
    state = Path(os.environ.get("MESH_STATE_DIR", "/var/lib/private-network"))
    db_path = db_path or state / "portal.sqlite3"
    base = os.environ.get("MESH_BASE", BASE)
    peers = os.environ.get("MESH_PEERS", "").split()
    relay_url = os.environ.get("MESH_RELAY_URL", "").rstrip("/")
    relay_auth = (state / "relay.key").read_text().strip() if relay_url else ""
    assist_file = state / "assist-profile.json"
    assist = json.loads(assist_file.read_text(encoding="utf-8")) if assist_file.is_file() else None
    app = Flask(__name__, static_url_path=base + "/assets")
    app.jinja_env.globals["download_page"] = os.environ.get("MESH_DOWNLOAD_PAGE", "")
    app.config.update(
        SECRET_KEY=secret_key or (state / "session.key").read_bytes(),
        SESSION_COOKIE_NAME="cna_mesh_session",
        SESSION_COOKIE_PATH=base + "/",
        SESSION_COOKIE_HTTPONLY=True,
        SESSION_COOKIE_SECURE=secure_cookie,
        SESSION_COOKIE_SAMESITE="Lax",
        MAX_CONTENT_LENGTH=4096,
    )
    initialize(db_path)
    dummy_password = generate_password_hash(secrets.token_hex(16))

    def authenticate(username, password):
        if not isinstance(username, str) or not isinstance(password, str) or len(password) > 128:
            return None
        with database(db_path) as db:
            account = db.execute("SELECT * FROM accounts WHERE username = ?", (username.strip().lower(),)).fetchone()
        password_hash = account["password_hash"] if account else dummy_password
        if check_password_hash(password_hash, password):
            return account
        return None

    def account_peers(account):
        if not relay_url:
            return peers
        return [*peers, f'{relay_url}/r/{account["network_name"]}/{relay_ticket(account)}']

    def device_profile(account):
        account_endpoints = account_peers(account)
        result = {
            "username": account["username"],
            "network_name": account["network_name"],
            "network_secret": account["network_secret"],
            "peers": account_endpoints,
            "toml": profile(account, account_endpoints),
        }
        if assist is not None:
            result["assist_toml"] = (
                profile(assist, assist["peers"]).replace("dhcp = true", "dhcp = false", 1)
                + '\n[flags]\nno_tun = true\nrelay_all_peer_rpc = true\nrelay_network_whitelist = ""\n'
            )
        return result

    def device_session_digest():
        match = re.fullmatch(r"Bearer ([A-Za-z0-9_-]{43})", request.headers.get("Authorization", ""))
        return session_digest(match[1]) if match else None

    def device_account(db, digest):
        return db.execute(
            "SELECT accounts.* FROM accounts JOIN device_sessions ON accounts.id = device_sessions.account_id "
            "WHERE device_sessions.digest = ? AND device_sessions.expires_at > ?",
            (digest, int(time.time())),
        ).fetchone()

    @app.before_request
    def session_state():
        if request.endpoint in ("relay_identity", "device_session", "sunshine_hosts", "sunshine_host"):
            return
        token = session.setdefault("csrf", secrets.token_hex(24))
        if request.method == "POST" and not hmac.compare_digest(token.encode(), request.form.get("csrf", "").encode()):
            abort(400)
        g.account = None
        if "account" in session:
            with database(db_path) as db:
                g.account = db.execute("SELECT * FROM accounts WHERE id = ?", (session["account"],)).fetchone()

    @app.after_request
    def response_headers(response):
        response.headers["Cache-Control"] = "no-store"
        response.headers["X-Content-Type-Options"] = "nosniff"
        response.headers["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; form-action 'self'"
        return response

    def signed_in(account):
        session.clear()
        session["account"] = account
        return redirect(url_for("home"), code=303)

    @app.route(base + "/")
    def home():
        if not g.account:
            return redirect(url_for("login"))
        return render_template("portal.html", view="home", peers=account_peers(g.account))

    @app.route(base + "/login", methods=("GET", "POST"))
    def login():
        error = None
        if request.method == "POST":
            username = request.form.get("username", "")
            password = request.form.get("password", "")
            account = authenticate(username, password)
            if account:
                return signed_in(account["id"])
            error = "用户名或密码不正确。"
        return render_template("portal.html", view="login", error=error)

    @app.route(base + "/register", methods=("GET", "POST"))
    def register():
        error = None
        if request.method == "POST":
            try:
                account = register_account(
                    db_path, request.form.get("username", "").strip().lower(),
                    request.form.get("password", ""), request.form.get("invite", "").strip(),
                )
            except RegistrationError as problem:
                error = str(problem)
            else:
                return signed_in(account)
        return render_template("portal.html", view="register", error=error)

    @app.post(base + "/invites")
    def issue_invite():
        if not g.account or not g.account["is_owner"]:
            abort(403)
        with database(db_path) as db:
            code = create_invite(db, g.account["id"])
        return render_template("portal.html", view="home", peers=account_peers(g.account), new_code=code)

    @app.get(base + "/easytier.toml")
    def download():
        if not g.account:
            return redirect(url_for("login"))
        return Response(profile(g.account, account_peers(g.account)), mimetype="application/toml", headers={
            "Content-Disposition": 'attachment; filename="easytier.toml"',
        })

    @app.route(base + "/api/v1/session", methods=("POST", "GET", "DELETE"))
    def device_session():
        now = int(time.time())
        if request.method == "POST":
            submitted = request.get_json(silent=True)
            if not isinstance(submitted, dict):
                return jsonify(error="invalid_request"), 400
            account = authenticate(submitted.get("username"), submitted.get("password"))
            if account is None:
                return jsonify(error="invalid_credentials"), 401
            token = secrets.token_urlsafe(32)
            expires = now + DEVICE_SESSION_LIFETIME
            with database(db_path) as db:
                db.execute("DELETE FROM device_sessions WHERE expires_at <= ?", (now,))
                db.execute(
                    "INSERT INTO device_sessions(digest, account_id, expires_at) VALUES (?, ?, ?)",
                    (session_digest(token), account["id"], expires),
                )
            return jsonify(token=token, expires_at=expires, profile=device_profile(account)), 201

        digest = device_session_digest()
        if digest is None:
            return jsonify(error="sign_in_required"), 401
        with database(db_path) as db:
            if request.method == "DELETE":
                db.execute("DELETE FROM device_sessions WHERE digest = ?", (digest,))
                return "", 204
            account = device_account(db, digest)
        if account is None:
            return jsonify(error="sign_in_required"), 401
        return jsonify(profile=device_profile(account))

    @app.get(base + "/api/v1/hosts")
    def sunshine_hosts():
        with database(db_path) as db:
            account = device_account(db, device_session_digest())
            if account is None:
                return jsonify(error="sign_in_required"), 401
            rows = db.execute(
                "SELECT host_id, name, mesh_name, certificate_sha256 FROM sunshine_hosts WHERE account_id = ? ORDER BY name",
                (account["id"],),
            )
            return jsonify(hosts=[dict(row) for row in rows])

    @app.route(base + "/api/v1/hosts/<host_id>", methods=("PUT", "DELETE"))
    def sunshine_host(host_id):
        if not HOST_ID.fullmatch(host_id):
            return jsonify(error="invalid_host"), 400
        host_id = host_id.lower()
        with database(db_path) as db:
            db.execute("BEGIN IMMEDIATE")
            account = device_account(db, device_session_digest())
            if account is None:
                return jsonify(error="sign_in_required"), 401
            if request.method == "DELETE":
                db.execute("DELETE FROM sunshine_hosts WHERE account_id = ? AND host_id = ?", (account["id"], host_id))
                return "", 204
            body = request.get_json(silent=True)
            if not isinstance(body, dict):
                return jsonify(error="invalid_host"), 400
            name, mesh_name, certificate = (body.get(key) for key in ("name", "mesh_name", "certificate_sha256"))
            if (not all(isinstance(value, str) for value in (name, mesh_name, certificate))
                    or not 1 <= len(name.strip()) <= 80 or not 1 <= len(mesh_name.strip()) <= 80
                    or not SHA256.fullmatch(certificate)):
                return jsonify(error="invalid_host"), 400
            db.execute(
                "INSERT INTO sunshine_hosts(account_id, host_id, name, mesh_name, certificate_sha256) VALUES (?, ?, ?, ?, ?) "
                "ON CONFLICT(account_id, host_id) DO UPDATE SET "
                "name=excluded.name, mesh_name=excluded.mesh_name, certificate_sha256=excluded.certificate_sha256",
                (account["id"], host_id, name.strip(), mesh_name.strip(), certificate),
            )
        return "", 204

    @app.get(base + "/relay/<network>/<ticket>")
    def relay_identity(network, ticket):
        authorization = request.headers.get("Authorization", "")
        if not relay_auth or not hmac.compare_digest(authorization.encode(), ("Bearer " + relay_auth).encode()):
            abort(404)
        with database(db_path) as db:
            account = db.execute("SELECT network_name, network_secret FROM accounts WHERE network_name = ?", (network,)).fetchone()
        if account is None or not hmac.compare_digest(ticket.encode(), relay_ticket(account).encode()):
            abort(404)
        return jsonify(dict(account))

    @app.post(base + "/logout")
    def logout():
        session.clear()
        return redirect(url_for("login"), code=303)

    return app


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=("owner-invite",))
    parser.add_argument("--state-dir", type=Path, required=True)
    args = parser.parse_args()
    db_path = args.state_dir / "portal.sqlite3"
    initialize(db_path)
    try:
        print(create_owner_invite(db_path))
    except RegistrationError as error:
        parser.exit(1, str(error) + "\n")
