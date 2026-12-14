import { app } from "../../scripts/app.js";
import { api } from "../../scripts/api.js";

const local = ["localhost", "127.0.0.1", "[::1]"].includes(location.hostname);
let revision = null;
let queue = Promise.resolve();

async function state(action = "status") {
    const query = action === "status";
    const r = await api.fetchApi("/ce-faststart/" + (query ? "status" : "control"), {
        method: query ? "GET" : "POST", cache: "no-store",
        headers: query ? {} : { "X-CE-Action": action }
    });
    if (!r.ok) throw new Error("HTTP " + r.status);
    const result = await r.json();
    if (result.plugin !== "CE-FastStart") throw new Error("missing");
    return result;
}

async function update(action) {
    if (action === "refresh") await state("clear");
    if (action === "resume" || action === "watch") {
        const current = await state();
        if (revision === null) revision = current.revision;
        if (!current.enabled || current.bypass ||
            (current.ready && current.revision === revision) ||
            (!current.ready && !["changed", "changed_during_build"].includes(current.reason))) {
            return current;
        }
    }
    if (typeof app.refreshComboInNodes !== "function") throw new Error("unavailable");
    // Same in-place refresh as the node library. Never reload or replace the workflow.
    const commands = app.extensionManager?.command;
    const result = typeof commands?.execute === "function"
        ? await commands.execute("Comfy.RefreshNodeDefinitions")
        : await app.refreshComboInNodes();
    if (result === false) throw new Error("refused");
    const fresh = await state();
    revision = fresh.revision;
    return fresh;
}

async function execute(action) {
    if (["resume", "watch", "refresh"].includes(action)) return update(action);
    if (!["status", "clear", "disable", "enable"].includes(action)) throw new Error("unknown");
    return state(action);
}

function run(action) {
    const result = queue.then(() => execute(action));
    queue = result.catch(() => {});
    return result;
}

if (window.ceMobileCache) app.registerExtension({
    name: "ComfyEverywhere.MobileFastStart",
    setup() {
        window.ceMobileCache.attach(async () => {
            const commands = app.extensionManager?.command;
            const result = typeof commands?.execute === "function"
                ? await commands.execute("Comfy.RefreshNodeDefinitions")
                : await app.refreshComboInNodes();
            if (result === false) throw new Error("refused");
        });
    }
});
else if (local) app.registerExtension({
    name: "ComfyEverywhere.FastStart",
    commands: [{
        id: "ComfyEverywhere.RebuildNodeCache",
        label: "极速启动 · 重建节点缓存",
        function: () => run("refresh")
    }],
    menuCommands: [{ path: ["ComfyEverywhere"], commands: ["ComfyEverywhere.RebuildNodeCache"] }],
    setup() {
        window.ceFastStart = run;
        if (window.__ceWorkspaceInitDone) {
            window.addEventListener("keydown", event => {
                if (event.ctrlKey && event.key === "F5" && !event.shiftKey && !event.altKey) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                    if (!event.repeat) run("refresh").catch(console.error);
                }
            }, true);
        }
        // Queue only one background check at a time. Do not reload a cleared cache.
        let checking = false;
        async function check() {
            if (document.hidden || checking || !window.app) return;
            checking = true;
            try { await run("watch"); } catch { /* reconnect on the next check */ }
            finally { checking = false; }
        }
        setTimeout(check, 1500);
        setInterval(check, 12000);
        document.addEventListener("visibilitychange", check);
    }
});
