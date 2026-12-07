"""Route authorized EasyTier WebSockets to an isolated private relay per active network."""

import asyncio
import contextlib
import json
import os
import re
import socket
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from pathlib import Path


REQUEST = re.compile(rb"GET /r/(cna-[0-9a-f]{24})/([0-9a-f]{64}) HTTP/1\.1")


@dataclass
class Instance:
    process: asyncio.subprocess.Process
    config: Path
    port: int
    connections: int = 0
    last_activity: float = 0.0


class Relay:
    def __init__(self):
        self.state = Path(os.environ["RELAY_STATE"])
        self.endpoint = os.environ["RELAY_ACCOUNT_ENDPOINT"].rstrip("/")
        self.token = (self.state / "relay.key").read_text().strip()
        self.core = os.environ.get("RELAY_CORE", "easytier-core")
        self.max_instances = int(os.environ.get("RELAY_MAX_INSTANCES", "4"))
        self.instances = {}
        self.lock = asyncio.Lock()

    def resolve(self, network, ticket):
        request = urllib.request.Request(f"{self.endpoint}/{network}/{ticket}", headers={"Authorization": "Bearer " + self.token})
        try:
            with urllib.request.urlopen(request, timeout=5) as response:
                account = json.load(response)
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None
            raise
        if account.get("network_name") != network or not re.fullmatch(r"[A-Za-z0-9_-]{43}", account.get("network_secret", "")):
            raise ValueError("Invalid account registry response")
        return account["network_secret"]

    async def new_instance(self, network, secret):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = listener.getsockname()[1]
        config = self.state / (network + ".toml")
        config.write_text(
            f'hostname = "private-network-relay"\nlisteners = ["ws://127.0.0.1:{port}"]\n\n'
            f'[network_identity]\nnetwork_name = "{network}"\nnetwork_secret = "{secret}"\n\n'
            '[flags]\nno_tun = true\nprivate_mode = true\n',
            encoding="utf-8",
        )
        process = await asyncio.create_subprocess_exec(self.core, "-c", str(config), stdout=asyncio.subprocess.DEVNULL, stderr=asyncio.subprocess.DEVNULL)
        return Instance(process, config, port, last_activity=time.monotonic())

    async def checkout(self, network, secret):
        async with self.lock:
            instance = self.instances.get(network)
            if instance and instance.process.returncode is not None:
                await self.stop_instance(network)
                instance = None
            if instance is None:
                if len(self.instances) >= self.max_instances:
                    idle = [(item.last_activity, name) for name, item in self.instances.items() if not item.connections]
                    if not idle:
                        return None
                    await self.stop_instance(min(idle)[1])
                instance = self.instances[network] = await self.new_instance(network, secret)
            instance.connections += 1
            return instance

    async def stop_instance(self, network):
        instance = self.instances.pop(network)
        if instance.process.returncode is None:
            with contextlib.suppress(ProcessLookupError):
                instance.process.terminate()
            await instance.process.wait()
        instance.config.unlink(missing_ok=True)

    async def sweep(self):
        while True:
            await asyncio.sleep(20)
            async with self.lock:
                expired = [name for name, item in self.instances.items()
                           if not item.connections and time.monotonic() - item.last_activity > 90]
                for name in expired:
                    await self.stop_instance(name)

    async def handle(self, reader, writer):
        instance = None
        backend = None
        try:
            async with asyncio.timeout(10):
                raw = await reader.readuntil(b"\r\n\r\n")
                first, _, headers = raw.partition(b"\r\n")
                if first in (b"GET /health HTTP/1.1", b"GET /health HTTP/1.0"):
                    await status(writer, "200 OK")
                    return
                match = REQUEST.fullmatch(first)
                if not match or not re.search(rb"^upgrade:[ \t]*websocket\s*$", headers, re.I | re.M):
                    await status(writer, "404 Not Found")
                    return
                network, ticket = (part.decode() for part in match.groups())
                secret = await asyncio.to_thread(self.resolve, network, ticket)
                if secret is None:
                    await status(writer, "404 Not Found")
                    return
                instance = await self.checkout(network, secret)
                if instance is None:
                    await status(writer, "503 Service Unavailable")
                    return
                for _ in range(20):
                    try:
                        upstream, backend = await asyncio.open_connection("127.0.0.1", instance.port)
                        break
                    except ConnectionRefusedError:
                        await asyncio.sleep(0.1)
                if backend is None:
                    await status(writer, "502 Bad Gateway")
                    return
                backend.write(b"GET / HTTP/1.1\r\n" + headers)
                await backend.drain()
            await bridge(reader, writer, upstream, backend)
        except (OSError, ValueError, asyncio.IncompleteReadError, asyncio.LimitOverrunError):
            pass
        finally:
            if instance is not None:
                instance.connections -= 1
                instance.last_activity = time.monotonic()
            if backend is not None:
                backend.close()
            writer.close()


async def status(writer, message):
    writer.write(f"HTTP/1.1 {message}\r\nContent-Length: 0\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n".encode())
    await writer.drain()


async def bridge(reader, writer, upstream, backend):
    async def pipe(source, destination):
        while data := await source.read(32768):
            destination.write(data)
            await destination.drain()

    tasks = [asyncio.create_task(pipe(reader, backend)), asyncio.create_task(pipe(upstream, writer))]
    try:
        await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
    finally:
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)


async def main():
    os.umask(0o077)
    relay = Relay()
    server = await asyncio.start_server(relay.handle, "127.0.0.1", int(os.environ["RELAY_PORT"]), limit=8192)
    async with server:
        await asyncio.gather(server.serve_forever(), relay.sweep())


if __name__ == "__main__":
    asyncio.run(main())
