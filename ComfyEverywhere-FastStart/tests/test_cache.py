"""Run with the ComfyUI interpreter using -B tests/test_cache.py."""
import asyncio
from contextlib import nullcontext, closing
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import types
import unittest
from unittest.mock import patch
from aiohttp import web
from aiohttp.test_utils import TestClient, TestServer

package = types.ModuleType("test_plugin")
package.__path__ = [str(Path(__file__).resolve().parents[1])]
sys.modules["test_plugin"] = package
from test_plugin.cache import Catalogue, mobile, local
from test_plugin.inventory import inventory, scan
from test_plugin import storage


class CacheTest(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.folder = Path(self.tmp.name)
        self.path = self.folder / "models"
        self.path.mkdir()
        self.calls = 0
        self.updated = []
        self.data = {"Loader": {"input": {"required": {"lora_name": [[], {}]}}}, "Other": {"value": 1}}
        self.cache = Catalogue(self.folder / "cache", self.snapshot, self.refresh, lambda d: nullcontext())
        app = web.Application(middlewares=[self.cache.middleware])
        app.router.add_get("/api/object_info", self.handler)
        app.router.add_post("/control", self.cache.control)
        app.router.add_get("/mobile", self.cache.mobile_status)
        self.cli = TestClient(TestServer(app))
        await self.cli.start_server()
        self.addAsyncCleanup(self.cli.close)

    async def snapshot(self):
        return inventory([], [], [("Loader","demo"),("Other","demo")],
                         {"loras": ((str(self.path),), (".safetensors",))}, "v1", "")

    async def refresh(self, names, groups, deps):
        self.updated.extend(names)
        return {n:storage.encode({n:self.data[n]}) for n in names}

    async def handler(self, request):
        self.calls += 1
        await asyncio.sleep(0.01)
        return web.json_response(self.data)

    async def fetch(self, **kw):
        async with self.cli.get("/api/object_info", **kw) as r:
            self.assertEqual(await r.json(), self.data)
            return r.headers.get("X-CE-Cache")

    def test_lan_scope(self):
        headers = {"X-CE-Mobile": "1"}
        req = types.SimpleNamespace(remote="192.168.1.5", host="192.168.1.10", headers=headers)
        self.assertTrue(mobile(req))
        self.assertFalse(local(req))
        for header in ("Authorization", "Comfy-User", "X-Forwarded-For", "Cookie", "X-API-Key"):
            req.headers = {**headers, header: "other"}
            self.assertFalse(mobile(req))
        req.headers = headers
        req.remote = "203.0.113.1"
        self.assertFalse(mobile(req))

    async def test_mobile(self):
        headers = {"X-CE-Mobile": "1"}
        async with self.cli.get("/api/object_info", headers=headers) as r:
            self.assertEqual(await r.json(), self.data)
            first = r.headers["X-CE-Revision"]
        headers["X-CE-Revision"] = first
        async with self.cli.get("/api/object_info", headers=headers) as r:
            self.assertEqual(r.status, 304)
            self.assertFalse(await r.read())
        (self.path / "new.safetensors").touch()
        self.data["Loader"]["input"]["required"]["lora_name"][0] = ["new.safetensors"]
        async with self.cli.get("/mobile", headers=headers) as r:
            self.assertTrue((await r.json())["changed"])
        self.assertEqual(await self.fetch(), "PATCH")
        self.cache.try_disk, self.cache.entry = True, None
        async with self.cli.get("/api/object_info", headers=headers) as r:
            self.assertEqual(r.headers["X-CE-Delta"], first)
            self.assertEqual(await r.json(), {"Loader": self.data["Loader"]})
        headers["X-CE-Revision"] = "unknown"
        self.assertEqual(await self.fetch(headers=headers), "HIT")
        self.cache.single_user = False
        async with self.cli.get("/mobile", headers=headers) as r:
            self.assertEqual(r.status, 403)
        self.assertIsNone(await self.fetch(headers=headers))

    async def test_parallel(self):
        results = await asyncio.gather(*(self.fetch() for _ in range(6)))
        self.assertEqual(results.count("HIT"), 5)
        self.assertEqual(self.calls, 1)

    async def test_cold_delta(self):
        self.assertEqual(await self.fetch(), "MISS")
        first = self.cache.entry
        first.meta["created"] -= 365 * 86400
        storage.save(self.cache.path, first)
        self.cache.try_disk, self.cache.entry = True, None
        self.assertEqual(await self.fetch(), "HIT")
        self.assertEqual(self.cache.source, "disk")
        for op in ("add", "delete"):
            p = self.path / "new.safetensors"
            if op == "add":
                p.touch()
            else:
                p.unlink()
            self.data["Loader"]["input"]["required"]["lora_name"][0] = [p.name] if p.exists() else []
            self.assertEqual(await self.fetch(), "PATCH")
            with closing(sqlite3.connect(self.cache.path)) as db, db:
                row = db.execute("select revision from nodes where name='Other'").fetchone()
            self.assertEqual(row[0], first.revision)
        self.assertEqual(self.updated, ["Loader", "Loader"])
        self.assertEqual(self.calls, 1)

    async def test_control(self):
        await self.fetch()
        for action in ("clear", "disable", "enable"):
            async with self.cli.post("/control", headers={"X-CE-Action": action}) as r:
                self.assertEqual(r.status, 200)
                self.assertFalse((await r.json())["ready"])
            self.assertFalse(self.cache.path.exists())
            self.assertEqual(await self.fetch(), None if action == "disable" else "MISS")

    async def test_bypass(self):
        self.assertIsNone(await self.fetch(headers={"Cookie": "x=y"}))
        self.assertIsNone(await self.fetch(params={"other": "yes"}))
        self.cache.single_user = False
        self.assertIsNone(await self.fetch())
        self.assertFalse(self.cache.path.exists())

    async def test_damage(self):
        await self.fetch()
        with closing(sqlite3.connect(self.cache.path)) as db, db:
            db.execute("UPDATE nodes SET data=? WHERE name='Other'",(b"bad",))
        self.cache.try_disk, self.cache.entry = True, None
        with self.assertLogs("ComfyEverywhere.FastStart", level="WARNING"):
            self.assertEqual(await self.fetch(), "MISS")
        self.assertEqual(self.calls, 2)

    def test_rewritten_version(self):
        import os
        js = self.path / "version.js"
        js.write_text("v1")
        first = scan([str(self.path)], code=True)
        os.utime(js, (100, 100))
        self.assertEqual(first, scan([str(self.path)], code=True))
        js.write_text("v2")
        os.utime(js, (100, 100))
        self.assertNotEqual(first, scan([str(self.path)], code=True))

    def test_bad_link(self):
        bad = OSError(448, "link unavailable")
        item = unittest.mock.Mock()
        item.name, item.path = "wildcards", "offline/wildcards"
        item.is_dir.side_effect = bad
        with patch("os.scandir") as scandir:
            scandir.return_value.__enter__.return_value = [item]
            skipped = []
            scan([str(self.path)], code=True, skipped=skipped)
            self.assertEqual(skipped, [(item.path,448)])


if __name__ == "__main__":
    unittest.main()
