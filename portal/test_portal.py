import re
import tempfile
import time
import tomllib
import unittest
from pathlib import Path

from portal import INVITE_ALPHABET, create_app, create_owner_invite, database, invite_digest


class TestPersonalNetworks(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.db = Path(tmp.name) / "test.db"
        self.app = create_app(self.db, secret_key="test-only-key", secure_cookie=False)

    def submit(self, client, path, **fields):
        page = client.get("/join/login")
        token = re.search(rb'name="csrf" value="([a-f0-9]+)"', page.data).group(1).decode()
        return client.post("/join/" + path, data={"csrf": token, **fields})

    def test_invite_only_registration_and_network_scope(self):
        owner, member, other = (self.app.test_client() for _ in range(3))
        self.assertEqual(self.submit(member, "register", username="member", password="test-pass", invite="fake").status_code, 200)
        self.assertEqual(member.get("/join/easytier.toml").status_code, 302)
        code = create_owner_invite(self.db)
        self.assertEqual(self.submit(owner, "register", username="owner", password="test-pass", invite=code).status_code, 303)

        for client, name in ((member, "member"), (other, "other")):
            issued = self.submit(owner, "invites")
            code = re.search(rb'id="code".*?value="([A-Za-z0-9_-]+)"', issued.data).group(1).decode()
            self.assertRegex(code, rf"^[{INVITE_ALPHABET}]{{4}}-[{INVITE_ALPHABET}]{{4}}$")
            typed = code.lower().replace("-", " " if name == "member" else "")
            self.assertEqual(self.submit(client, "register", username=name, password="test-pass", invite=typed).status_code, 303)
            replay = self.app.test_client()
            self.assertEqual(self.submit(replay, "register", username="replay", password="test-pass", invite=code).status_code, 200)
            self.assertEqual(replay.get("/join/easytier.toml").status_code, 302)

        self.assertEqual(self.submit(member, "invites").status_code, 403)
        def config(client):
            return tomllib.loads(client.get("/join/easytier.toml").get_data(as_text=True))["network_identity"]

        current = config(member)
        self.assertNotEqual(current["network_name"], config(other)["network_name"])
        self.assertNotEqual(current["network_secret"], config(other)["network_secret"])
        self.assertNotEqual(current["network_name"], config(owner)["network_name"])

        second_device = self.app.test_client()
        self.assertEqual(self.submit(second_device, "login", username="member", password="test-pass").status_code, 303)
        self.assertEqual(current, config(second_device))

    def test_legacy_invite_still_redeems(self):
        code = "aBcDeFgHiJkLmNoPqRs-Tu_V"
        with database(self.db) as db:
            db.execute(
                "INSERT INTO invites(digest, expires_at) VALUES (?, ?)",
                (invite_digest(code), int(time.time()) + 3600),
            )
        client = self.app.test_client()
        response = self.submit(client, "register", username="owner", password="test-pass", invite=code)
        self.assertEqual(response.status_code, 303)

    def test_device_session_uses_only_its_accounts_profile(self):
        owner, other = (self.app.test_client() for _ in range(2))
        owner_code = create_owner_invite(self.db)
        self.assertEqual(self.submit(owner, "register", username="owner", password="test-pass", invite=owner_code).status_code, 303)
        issued = self.submit(owner, "invites")
        code = re.search(rb'id="code".*?value="([A-Za-z0-9_-]+)"', issued.data).group(1).decode()
        self.assertEqual(self.submit(other, "register", username="other", password="test-pass", invite=code).status_code, 303)

        api = "/join/api/v1/session"
        device = self.app.test_client()
        self.assertEqual(owner.get(api).status_code, 401)
        self.assertEqual(device.post(api, json={"username": "owner", "password": "wrong"}).status_code, 401)
        enrolled = device.post(api, json={"username": " OWNER ", "password": "test-pass"})
        self.assertEqual(enrolled.status_code, 201)
        self.assertEqual(enrolled.headers["Cache-Control"], "no-store")
        first = enrolled.get_json()
        self.assertEqual(first["profile"]["username"], "owner")
        same_account = device.post(api, json={"username": "owner", "password": "test-pass"}).get_json()
        other_account = device.post(api, json={"username": "other", "password": "test-pass"}).get_json()
        self.assertEqual(first["profile"], same_account["profile"])
        self.assertNotEqual(first["profile"]["network_secret"], other_account["profile"]["network_secret"])
        self.assertNotEqual(first["profile"]["network_name"], other_account["profile"]["network_name"])
        self.assertEqual(
            first["profile"]["toml"],
            owner.get("/join/easytier.toml").get_data(as_text=True),
        )
        headers = {"Authorization": "Bearer " + first["token"]}
        self.assertEqual(device.get(api, headers=headers).get_json()["profile"], first["profile"])
        hosts = "/join/api/v1/hosts"
        host_id = "A13212EF-1353-424D-9D0B-4927F63AF225"
        host = {"name": "Workstation", "mesh_name": "workstation", "certificate_sha256": "a" * 64}
        other_headers = {"Authorization": "Bearer " + other_account["token"]}
        self.assertEqual(device.put(hosts + "/" + host_id, json=host).status_code, 401)
        self.assertEqual(device.put(hosts + "/" + host_id, headers=headers, json=host).status_code, 204)
        self.assertEqual(device.get(hosts, headers=other_headers).get_json(), {"hosts": []})
        self.assertEqual(device.delete(hosts + "/" + host_id, headers=other_headers).status_code, 204)
        self.assertEqual(device.get(hosts, headers=headers).get_json()["hosts"], [{**host, "host_id": host_id.lower()}])
        self.assertEqual(device.delete(api, headers=headers).status_code, 204)
        self.assertEqual(device.get(api, headers=headers).status_code, 401)
        self.assertEqual(device.get(hosts, headers=headers).status_code, 401)


if __name__ == "__main__":
    unittest.main()
