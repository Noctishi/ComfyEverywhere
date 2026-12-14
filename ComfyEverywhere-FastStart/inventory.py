"""Observe the files and folders used by the catalogue without reading model weights."""
from dataclasses import dataclass, field
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import sys
import threading

from .storage import digest, encode

SKIP = {".git", "__pycache__", ".venv", "venv", "node_modules", ".pytest_cache"}
CODE = (".py", ".pyi", ".js", ".mjs", ".css", ".yaml", ".yml", ".toml", ".json", ".txt", ".ini", ".csv", ".pyd")
# Updated on every boot by Prompt Assistant, Danbooru and RES4LYF.
# Compare contents instead of their constantly changing mtimes.
VOLATILE = {"version.js", "_lang_cache.json", ".gelbooru_lang.json", "res4lyf.config.json"}


@dataclass
class Snapshot:
    static: str
    groups: dict
    names: set
    skipped: list = field(default_factory=list)
    lookup: dict = field(default_factory=dict)


def scan(paths, code=False, extensions=(), skipped=None, lookup=None, group=None):
    hasher = hashlib.sha256()
    seen = set()
    def put(item):
        hasher.update(repr(item).encode("utf8", "surrogatepass") + b"\0")

    def skip(path, err):
        number = getattr(err, "winerror", None) or err.errno
        put(("unavailable", path, number))
        if skipped is not None:
            skipped.append((path, number))

    def visit(folder, root, depth):
        if depth > 90:
            skip(folder, OSError(40, "directory loop"))
            return
        try:
            # Visit accessible linked directories once. An offline mount, dangling
            # link or denied directory must never abort its siblings' inventory.
            real = os.path.normcase(os.path.realpath(folder)) if os.path.islink(folder) or getattr(os.path, "isjunction", lambda p: False)(folder) else os.path.normcase(folder)
            put((folder, real))
            if real in seen:
                return
            seen.add(real)
            with os.scandir(folder) as it:
                entries = sorted(it, key=lambda e: e.name)
        except (FileNotFoundError, NotADirectoryError) as e:
            if depth or os.path.islink(folder):
                skip(folder, e)
            else:
                put(("absent", folder))
            return
        except OSError as e:
            skip(folder, e)
            return
        for item in entries:
            if item.name in SKIP:
                continue
            try:
                if item.is_dir():
                    visit(item.path, root, depth+1)
                    continue
                low = item.name.lower()
                if code and not low.endswith(CODE):
                    continue
                if not code and extensions and "folder" not in extensions and os.path.splitext(low)[1] not in extensions:
                    continue
                st = item.stat()
                if code and low in VOLATILE and st.st_size <= 1048576:
                    put((item.name, digest(Path(item.path).read_bytes())))
                else:
                    put((item.name, st.st_size, st.st_mtime_ns))
                if lookup is not None:
                    relative = item.path[len(root.rstrip(os.sep))+1:].replace("\\", "/")
                    lookup.setdefault(relative, set()).add(group)
            except OSError as e:
                skip(item.path, e)
    for path in sorted(set(paths)):
        visit(path, path, 0)
    return hasher.hexdigest()


def inventory(code_dirs, important, registry, folders, version, boot):
    skipped, lookup, groups = [], {}, {}
    code = scan(code_dirs, code=True, skipped=skipped)
    stamps = []
    for path in important:
        try:
            st = path.stat()
            stamps.append((str(path), st.st_size, st.st_mtime_ns))
        except OSError as err:
            stamps.append((str(path), err.errno))
    static = digest(encode((version, boot, code, registry, stamps)))
    for group, (paths, extensions) in folders.items():
        stamp = scan(paths, extensions=extensions, skipped=skipped, lookup=lookup, group=group)
        groups[group] = digest(encode((paths, extensions, stamp)))
    return Snapshot(static, groups, {pair[0] for pair in registry}, skipped, lookup)


@contextmanager
def observe(deps, paths):
    """Observe calls during the synchronous native enumeration. No core or node methods are replaced."""
    calls = {}
    for attr in ("get_filename_list", "get_filename_list_", "get_folder_paths", "get_full_path", "get_input_directory"):
        fn = getattr(paths, attr, None)
        if hasattr(fn, "__code__"):
            calls[fn.__code__] = attr
    def record(frame):
        target = frame.f_back
        while target is not None and target.f_code.co_name != "node_info":
            target = target.f_back
        if target is None:
            return
        name = target.f_locals.get("node_class")
        group = "input" if calls[frame.f_code] == "get_input_directory" else frame.f_locals.get("folder_name")
        if isinstance(group, str) and isinstance(name, str):
            group = getattr(paths, "map_legacy", lambda key: key)(group)
            deps.setdefault(name, set()).add(group)
    # On Python 3.12+ subscribe only to the five path helpers. A global
    # profiler adds considerable overhead to the thousands of INPUT_TYPES calls.
    mon = getattr(sys, "monitoring", None)
    if mon is not None:
        thread = threading.get_ident()
        def on_start(code, offset):
            if threading.get_ident() == thread:
                record(sys._getframe(1))
        slot = None
        for candidate in (4, 3):
            try:
                mon.use_tool_id(candidate, "CE FastStart catalogue")
                slot = candidate
                break
            except ValueError:
                continue
        if slot is not None:
            active = []
            try:
                mon.register_callback(slot, mon.events.PY_START, on_start)
                for code in calls:
                    mon.set_local_events(slot, code, mon.events.PY_START)
                    active.append(code)
                yield
            finally:
                for code in active:
                    mon.set_local_events(slot, code, 0)
                mon.register_callback(slot, mon.events.PY_START, None)
                mon.free_tool_id(slot)
            return
    def trace(frame, event, arg):
        if event == "call" and frame.f_code in calls:
            record(frame)
    if sys.getprofile() is not None:
        yield
        return
    try:
        sys.setprofile(trace)
        yield
    finally:
        sys.setprofile(None)


KEYS = {
    "loras": ("lora", "lycoris"),
    "checkpoints": ("ckpt", "checkpoint"),
    "vae": ("vae_name", "vae_file"),
    "controlnet": ("control_net_name", "controlnet_name"),
    "diffusion_models": ("unet_name", "diffusion_model_name"),
    "text_encoders": ("clip_name", "text_encoder_name"),
    "upscale_models": ("upscale_model", "upscaler_name"),
    "clip_vision": ("clip_vision",),
    "embeddings": ("embedding_name",),
    "input": ("image", "audio", "video", "input_file"),
}


def classify(name, node, snapshot, deps):
    # Also pick up extensions building lists without folder_paths, including V3 COMBO.
    found = deps.setdefault(name, set())
    for section in (node.get("input") or {}).values():
        if not isinstance(section, dict):
            continue
        for field, spec in section.items():
            if not isinstance(spec, list) or not spec:
                continue
            options = spec[0]
            if options == "COMBO" and len(spec) > 1 and isinstance(spec[1], dict):
                options = spec[1].get("options", [])
            if not isinstance(options, list):
                continue
            token = str(field).lower()
            for key, hints in KEYS.items():
                if key in snapshot.groups and any(h in token for h in hints):
                    if key != "input" or token in hints:
                        found.add(key)
            for choice in options:
                if isinstance(choice, str):
                    groups = snapshot.lookup.get(choice.replace("\\", "/"))
                    if groups:
                        found.update(groups)
    if "loras" in snapshot.groups and "lora" in name.lower() and any(
        isinstance(spec, list) and spec and (isinstance(spec[0], list) or spec[0] == "COMBO")
        for section in (node.get("input") or {}).values() if isinstance(section, dict)
        for spec in section.values()
    ):
        found.add("loras")


def split(body, snap, deps):
    nodes = json.loads(body)
    if not isinstance(nodes, dict) or nodes.keys() != snap.names or not nodes:
        raise ValueError("incomplete node catalogue")
    records = {}
    for name, node in nodes.items():
        if not isinstance(node, dict):
            raise ValueError("invalid node")
        classify(name, node, snap, deps)
        records[name] = encode(node)
    from .storage import build
    return build(snap, records, deps, [], len(records))
