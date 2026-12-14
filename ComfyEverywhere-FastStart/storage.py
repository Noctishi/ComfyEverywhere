"""Persistent node records. A delta commits changed records and the new manifest together."""
from contextlib import closing
from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import tempfile
import time
import uuid

MAX_BYTES = 128 * 1024 * 1024


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encode(data):
    return json.dumps(data).encode("utf8")


def atomic_write(path, body):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
        name = f.name
        try:
            f.write(body)
            f.close()
            os.replace(name, path)
        finally:
            f.close()
            Path(name).unlink(missing_ok=True)


@dataclass
class Entry:
    meta: dict
    records: dict
    body: bytes

    @property
    def revision(self):
        return self.meta["revision"]


def assemble(meta, records):
    body = b"{" + b", ".join(encode(k) + b": " + v for k, v in records.items()) + b"}"
    if not 2 < len(body) <= MAX_BYTES:
        raise ValueError("invalid catalogue size")
    return Entry(meta, records, body)


def build(snapshot, records, deps, changes, count):
    meta = dict(schema=2, static=snapshot.static, groups=snapshot.groups,
                deps={k: sorted(v) for k, v in deps.items() if v}, created=time.time(),
                revision=uuid.uuid4().hex, changes=sorted(changes), updated=count)
    return assemble(meta, records)


def save(path, entry, changed=None):
    path.parent.mkdir(parents=True, exist_ok=True)
    with closing(sqlite3.connect(path, timeout=3)) as db, db:
        db.execute("CREATE TABLE IF NOT EXISTS nodes(name TEXT PRIMARY KEY, data BLOB NOT NULL, checksum TEXT, revision TEXT)")
        db.execute("CREATE TABLE IF NOT EXISTS manifest(id INTEGER PRIMARY KEY, data BLOB, checksum TEXT)")
        if changed is None:
            db.execute("DELETE FROM nodes")
        keys = entry.records if changed is None else sorted(changed)
        db.executemany("INSERT INTO nodes VALUES(?,?,?,?) ON CONFLICT(name) DO UPDATE SET data=excluded.data, checksum=excluded.checksum, revision=excluded.revision",
                       ((k, entry.records[k], digest(entry.records[k]), entry.revision) for k in keys))
        raw = encode(entry.meta)
        db.execute("INSERT OR REPLACE INTO manifest VALUES(1,?,?)", (raw, digest(raw)))


def load(path, snapshot):
    if not path.is_file():
        return None
    with closing(sqlite3.connect(path, timeout=3)) as db, db:
        db.execute("BEGIN")
        row = db.execute("SELECT data, checksum FROM manifest WHERE id=1").fetchone()
        if not row or digest(row[0]) != row[1]:
            raise ValueError("manifest checksum mismatch")
        meta = json.loads(row[0])
        if meta["schema"] != 2 or meta["static"] != snapshot.static:
            return None
        records = {}
        total = 0
        for name, data, sha in db.execute("SELECT name, data, checksum FROM nodes ORDER BY rowid"):
            total += len(data)
            if total > MAX_BYTES or digest(data) != sha:
                raise ValueError("node checksum mismatch")
            records[name] = data
        if records.keys() != snapshot.names:
            return None
        return assemble(meta, records)
