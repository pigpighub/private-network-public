"""Initialize a self-hosted deployment and run its account portal."""

import argparse
import os
import secrets
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "portal"))

from portal import create_app, create_owner_invite, initialize


def state_directory() -> Path:
    return Path(os.environ.get("MESH_STATE_DIR", Path.home() / ".local/share/private-network")).resolve()


def initialize_state(path: Path) -> None:
    path.mkdir(parents=True, mode=0o700, exist_ok=True)
    for name in ("session.key", "relay.key"):
        try:
            fd = os.open(path / name, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        except FileExistsError:
            continue
        with os.fdopen(fd, "w", encoding="ascii") as stream:
            stream.write(secrets.token_urlsafe(48) + "\n")
    initialize(path / "portal.sqlite3")


def app():
    state = state_directory()
    os.environ["MESH_STATE_DIR"] = str(state)
    if not os.environ.get("MESH_PEERS", "").split():
        raise RuntimeError("Set MESH_PEERS to at least one reachable EasyTier coordinator")
    initialize_state(state)
    return create_app()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=("init", "owner-invite", "serve"))
    args = parser.parse_args()
    os.umask(0o077)
    state = state_directory()
    initialize_state(state)
    if args.command == "owner-invite":
        print(create_owner_invite(state / "portal.sqlite3"))
    elif args.command == "serve":
        from gunicorn.app.wsgiapp import run
        sys.argv = ["gunicorn", "--bind", "127.0.0.1:18787", "server.manage:app()"]
        run()


if __name__ == "__main__":
    main()
