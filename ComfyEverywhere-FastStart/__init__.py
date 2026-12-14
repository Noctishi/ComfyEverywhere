"""FastStart for local, single-user ComfyUI. No modifications to core files."""
import asyncio
import os
from pathlib import Path
import sys
from types import SimpleNamespace

import folder_paths
import nodes
from comfy.cli_args import args
from server import PromptServer
from .cache import Catalogue, LOG, VERSION
from .inventory import inventory, scan, observe

NODE_CLASS_MAPPINGS = {}
WEB_DIRECTORY = "./web"
server = PromptServer.instance
core = Path(folder_paths.__file__).parent
boot_code = ""
single = None


def snapshot():
    # Take a quick immutable copy on the server thread; scan the filesystem on a worker.
    registry = sorted((str(name), str(getattr(cls, "RELATIVE_PYTHON_MODULE", "")))
                      for name, cls in nodes.NODE_CLASS_MAPPINGS.copy().items())
    folders = {}
    for name, (items, extensions) in list(folder_paths.folder_names_and_paths.items()):
        if name == "custom_nodes":
            continue
        if isinstance(items, (str, os.PathLike)):
            items = [items]
        paths = tuple(os.path.abspath(x) for x in items if isinstance(x, (str, os.PathLike)) and x)
        folders[str(name)] = (paths, tuple(sorted(str(x).lower() for x in (extensions or ()))))
    folders["input"] = ((os.path.abspath(folder_paths.get_input_directory()),), ())
    important = [core / n for n in ("server.py", "comfyui_version.py", "nodes.py", "folder_paths.py",
                                     "extra_model_paths.yaml", "requirements.txt")]
    important.append(Path(server.web_root) / "index.html")
    roots = list(folder_paths.get_folder_paths("custom_nodes"))
    version = (VERSION, sys.version, sys.executable)
    return asyncio.to_thread(inventory, roots, important, registry, folders, version, boot_code)


async def refresh(names, groups, deps):
    # Use the same registered single-node handler as ComfyUI, including its V3 path.
    if single is None:
        raise RuntimeError("single-node route unavailable")
    for key in groups:
        getattr(folder_paths, "filename_list_cache", {}).pop(key, None)
    changes = {}
    with folder_paths.cache_helper, observe(deps, folder_paths):
        for name in names:
            result = await single(SimpleNamespace(match_info={"node_class": name}))
            if result.status != 200:
                raise RuntimeError("single-node lookup failed")
            changes[name] = result.body
    return changes


directory = folder_paths.get_system_user_directory("ce_faststart") if hasattr(folder_paths, "get_system_user_directory") else os.path.join(folder_paths.get_user_directory(), "__ce_faststart")
cache = Catalogue(directory, snapshot, refresh, lambda deps: observe(deps, folder_paths),
                  single_user=not getattr(args, "multi_user", False),
                  on_hit=getattr(getattr(server, "asset_manager", None), "ensure_scan_started", None))


async def install(app):
    global boot_code, single
    if cache.single_user:
        try:
            boot_code = await asyncio.to_thread(scan, folder_paths.get_folder_paths("custom_nodes"), True)
        except Exception:
            LOG.warning("Unable to check imported code, skipping cross-process reuse", exc_info=True)
            boot_code = os.urandom(16).hex()
        single = next((r.handler for r in server.routes if getattr(r, "path", "") == "/object_info/{node_class}"
                       and getattr(r, "method", "") == "GET"), None)
    app.middlewares.append(cache.middleware)
    LOG.info("[CE FastStart %s] persistent=%s incremental=%s", VERSION,
             cache.enabled and cache.single_user, single is not None)


server.app.on_startup.append(install)
server.routes.get("/ce-faststart/mobile")(cache.mobile_status)
server.routes.get("/ce-faststart/status")(cache.control)
server.routes.post("/ce-faststart/control")(cache.control)
