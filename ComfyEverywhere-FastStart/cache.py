"""Incremental backend catalogue for local ComfyUI."""
import asyncio
import ipaddress
import json
import logging
from pathlib import Path
import re
import sqlite3
import time
from urllib.parse import urlsplit

from aiohttp import web
from . import storage
from .inventory import classify, split

VERSION = "1.2.0"
LOG = logging.getLogger("ComfyEverywhere.FastStart")
ASSET = re.compile(r"/assets/[^/]+-[A-Za-z0-9_-]{8}\.(js|css)$")


def local(request):
    try:
        address = ipaddress.ip_address(request.remote)
        host = urlsplit("//" + request.host).hostname
        return (getattr(address, "ipv4_mapped", None) or address).is_loopback and (
            host == "localhost" or ipaddress.ip_address(host).is_loopback
        ) and request.headers.get("Comfy-User", "") in ("", "default") and not any(k in request.headers for k in (
            "Forwarded", "X-Forwarded-For", "X-Real-IP", "Authorization", "X-API-Key"
        ))
    except (ValueError, TypeError):
        return False


LAN = tuple(map(ipaddress.ip_network, ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7")))


def mobile(request):
    """Read-only opt-in for direct single-user connections. Never authorizes control."""
    if request.headers.get("X-CE-Mobile") != "1" or request.headers.get("Comfy-User", "") not in ("", "default"):
        return False
    if any(k.lower() in ("forwarded", "x-real-ip", "authorization", "cookie", "x-api-key")
           or k.lower().startswith("x-forwarded-") for k in request.headers):
        return False
    try:
        peer = ipaddress.ip_address(request.remote)
        peer = getattr(peer, "ipv4_mapped", None) or peer
        return peer.is_loopback or any(peer in net for net in LAN)
    except (ValueError, TypeError):
        return False


def merge(entry, snap, changed, delta, observed):
    deps = {k: set(v) for k, v in entry.meta["deps"].items()}
    records = entry.records.copy()
    updated = set()
    for name, raw in delta.items():
        node = json.loads(raw)[name]
        if not isinstance(node, dict):
            raise ValueError("invalid single node")
        deps.setdefault(name, set()).update(observed.get(name, ()))
        classify(name, node, snap, deps)
        new = storage.encode(node)
        if new != records[name]:
            records[name] = new
            updated.add(name)
    return storage.build(snap, records, deps, changed, len(updated)), updated


class Catalogue:
    def __init__(self, directory, snapshot, refresh, observer, single_user=True, on_hit=None):
        self.path = Path(directory) / "catalogue.sqlite3"
        self.off = self.path.with_name("disabled")
        self.enabled = not self.off.exists()
        self.single_user = single_user
        self.snapshot, self.refresh, self.observer = snapshot, refresh, observer
        self.on_hit = on_hit
        self.lock = asyncio.Lock()
        self.entry = None
        self.try_disk = True
        self.hits = self.builds = self.patches = self.last_ms = 0
        self.reason = "cold"
        self.disk_ok = True
        self.skipped = []
        self.source = "empty"
        self.pending = set()

    async def drop(self, reason):
        self.entry, self.try_disk, self.reason = None, False, reason
        self.source = "empty"
        self.pending.clear()
        self.disk_ok = True
        for path in (self.path, self.path.with_name("nodes.bin")):
            try:
                await asyncio.to_thread(path.unlink, missing_ok=True)
            except OSError:
                self.disk_ok = False
                LOG.warning("Cannot remove disk cache", exc_info=True)

    async def validate(self):
        try:
            snap = await self.snapshot()
        except Exception:
            LOG.warning("Inventory unavailable; retaining the previous snapshot", exc_info=True)
            self.reason = "scan_error"
            return None
        if snap.skipped != self.skipped:
            self.skipped = snap.skipped
            if self.skipped:
                LOG.warning("[CE FastStart] Skipped %d inaccessible entries, first: %s", len(self.skipped), self.skipped[0])
        if self.try_disk:
            self.try_disk = False
            try:
                self.entry = await asyncio.to_thread(storage.load, self.path, snap)
                if self.entry:
                    self.reason = self.source = "disk"
                    LOG.info("[CE FastStart] Restored %d persistent records", len(self.entry.records))
            except sqlite3.OperationalError:
                self.disk_ok = False
                LOG.warning("Disk cache temporarily unavailable", exc_info=True)
            except (sqlite3.DatabaseError, ValueError, TypeError, KeyError, OSError):
                LOG.warning("Damaged snapshot, recovering from ComfyUI", exc_info=True)
                await self.drop("corrupt")
        self.pending.clear()
        if self.entry:
            previous = self.entry.meta
            if previous["static"] != snap.static:
                self.pending.add("code")
            before = previous["groups"]
            self.pending.update(k for k in before.keys() | snap.groups.keys() if before.get(k) != snap.groups.get(k))
            self.reason = "changed" if self.pending else self.source
        return snap

    async def commit(self, entry, source, updated=None):
        self.entry = entry
        self.source = self.reason = source
        self.pending.clear()
        try:
            await asyncio.to_thread(storage.save, self.path, entry, updated if self.disk_ok and self.path.exists() else None)
            self.disk_ok = True
        except (OSError, sqlite3.Error):
            self.disk_ok = False
            LOG.warning("Disk cache unavailable, using RAM", exc_info=True)

    async def patch(self, snap):
        groups = self.pending.copy()
        names = [name for name, used in self.entry.meta["deps"].items() if groups.intersection(used)]
        observed = {}
        delta = await self.refresh(names, groups, observed) if names else {}
        if delta.keys() != set(names):
            raise ValueError("incomplete delta")
        entry, updated = await asyncio.to_thread(merge, self.entry, snap, groups, delta, observed)
        after = await self.snapshot()
        if after.static != snap.static or after.groups != snap.groups:
            raise ValueError("inventory changed during update")
        # Keep the previous revision's delta across server restarts.
        entry.meta.update(parent=self.entry.revision, changed_nodes=sorted(updated))
        await self.commit(entry, "incremental", updated)
        self.patches += 1
        LOG.info("[CE FastStart] %s: checked %d, changed %d of %d records",
                 ", ".join(sorted(groups)), len(names), len(updated), len(entry.records))

    async def mobile_status(self, request):
        if not self.single_user or not mobile(request):
            raise web.HTTPForbidden()
        async with self.lock:
            if self.enabled and await self.validate() is None:
                raise web.HTTPServiceUnavailable()
            return web.json_response(dict(enabled=self.enabled, changed=bool(self.pending),
                revision=self.entry.revision if self.entry else ""), headers={"Cache-Control": "no-store"})

    def reply(self, request, mode):
        entry = self.entry
        headers = {"X-CE-Cache": mode, "Cache-Control": "private, no-store"}
        body = entry.body
        phone = mobile(request)
        if phone:
            prior = request.headers.get("X-CE-Revision")
            headers.update({"X-CE-Revision": entry.revision, "X-CE-Nodes": str(len(entry.records))})
            if prior == entry.revision:
                return web.Response(status=304, headers=headers)
            if prior and prior == entry.meta.get("parent"):
                headers["X-CE-Delta"] = prior
                body = b"{" + b",".join(storage.encode(k) + b":" + entry.records[k]
                                         for k in entry.meta["changed_nodes"]) + b"}"
        response = web.Response(body=body, content_type="application/json", charset="utf-8", headers=headers,
                                zlib_executor_size=1024 * 256)
        if phone:
            response.enable_compression()
        return response

    async def serve(self, request, handler):
        async with self.lock:
            if not self.enabled:
                return await handler(request)
            start = time.perf_counter()
            snap = await self.validate()
            if snap is None:
                return await handler(request)
            if self.entry and "code" not in self.pending:
                mode = "HIT"
                if self.pending:
                    try:
                        await self.patch(snap)
                        mode = "PATCH"
                    except Exception:
                        LOG.warning("Cannot update individual nodes; refreshing from ComfyUI", exc_info=True)
                        mode = None
                if mode:
                    if self.on_hit:
                        self.on_hit()
                    if mode == "HIT":
                        self.hits += 1
                    self.last_ms = round(1000 * (time.perf_counter() - start))
                    return self.reply(request, mode)
            deps = {}
            with self.observer(deps):
                response = await handler(request)
            if not isinstance(response, web.Response) or response.status != 200 or response.prepared:
                return response
            body = response.body
            response.headers["X-CE-Cache"] = "BYPASS"
            if (response.content_type != "application/json" or response.cookies
                    or "Content-Encoding" in response.headers or "Set-Cookie" in response.headers
                    or not isinstance(body, bytes) or not 0 < len(body) <= storage.MAX_BYTES):
                self.reason = "incomplete"
                return response
            try:
                entry = await asyncio.to_thread(split, body, snap, deps)
                after = await self.snapshot()
                if after.static != snap.static or after.groups != snap.groups:
                    self.reason = "changed_during_build"
                    return response
                await self.commit(entry, "built")
            except Exception:
                self.reason = "incomplete"
                LOG.warning("Cannot persist catalogue; original response preserved", exc_info=True)
                return response
            self.builds += 1
            self.last_ms = round(1000 * (time.perf_counter() - start))
            if mobile(request):
                return self.reply(request, "MISS")
            response.headers.update({"X-CE-Cache": "MISS", "Cache-Control": "private, no-store"})
            return response

    @web.middleware
    async def middleware(self, request, handler):
        path = request.path
        if self.single_user and self.enabled and request.method == "GET" and (local(request) or mobile(request)):
            if path in ("/api/object_info", "/object_info") and not request.query_string and "Cookie" not in request.headers:
                return await self.serve(request, handler)
            if local(request) and (ASSET.fullmatch(path) or (path.startswith("/extensions/") and path.endswith((".js", ".css")))):
                response = await handler(request)
                if isinstance(response, web.FileResponse) and response.status == 200:
                    policy = "private, max-age=31536000, immutable" if ASSET.fullmatch(path) else "private, no-cache"
                    response.headers.setdefault("Cache-Control", policy)
                return response
        return await handler(request)

    async def control(self, request):
        if not local(request) or not self.single_user:
            raise web.HTTPForbidden()
        async with self.lock:
            if request.method == "POST":
                origin = request.headers.get("Origin")
                if origin and origin != f"{request.scheme}://{request.host}":
                    raise web.HTTPForbidden()
                action = request.headers.get("X-CE-Action")
                if action not in ("clear", "enable", "disable"):
                    raise web.HTTPBadRequest()
                if action == "disable":
                    storage.atomic_write(self.off, b"disabled")
                    self.enabled = False
                elif action == "enable":
                    self.off.unlink(missing_ok=True)
                    self.enabled = True
                await self.drop("manual")
            elif self.enabled:
                await self.validate()
            e = self.entry
            ready = bool(e) and not self.pending and self.reason != "scan_error"
            return web.json_response(dict(plugin="CE-FastStart", version=VERSION, enabled=self.enabled,
                bypass="Cookie" in request.headers, ready=ready,
                bytes=len(e.body) if e else 0, age=int(time.time()-e.meta["created"]) if e else 0,
                revision=e.revision if e else "", hits=self.hits, builds=self.builds, reason=self.reason,
                disk=self.disk_ok, last_ms=self.last_ms, persistent=True, patches=self.patches,
                nodes=len(e.records) if e else 0, pending=sorted(self.pending), source=self.source,
                updated=e.meta["updated"] if e else 0, changes=e.meta["changes"] if e else [],
                skipped=len(self.skipped)), headers={"Cache-Control": "no-store"})
