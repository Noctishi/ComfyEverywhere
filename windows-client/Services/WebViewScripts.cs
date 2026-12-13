using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public static class WebViewScripts
{
    /// <summary>
    /// Runs BEFORE page scripts execute on ComfyUI Workspace WebView2.
    /// Includes:
    /// 1. Built-in Graph Turbo Engine (DPR clamping, Canvas2D shadowBlur bypass,
    ///    backdrop-filter removal, LiteGraph LOD/Straight links, Pan/Zoom DOM-widget freeze,
    ///    background tab render sleep, optional live FPS HUD).
    /// 2. Auth & Custom Header Shim.
    /// 3. WebSocket Observer (hooked BEFORE ComfyUI opens /ws).
    /// 4. App Mode Auto-Switch (Edit & Run -> Output -> back to Edit & Run).
    /// 5. One-shot LoRA Manager 'L' toolbar button hook (auto-disconnects observer).
    /// </summary>
    public static string BuildWorkspaceInitScript(
        Dictionary<string, string> extraHeaders,
        bool autoSwitchOutputEnabled,
        PerformanceMode perfMode,
        bool showFpsHud,
        bool hideDomWidgetsOnPan)
    {
        var headersJson = JsonSerializer.Serialize(extraHeaders ?? new Dictionary<string, string>());
        var autoSwitchLit = autoSwitchOutputEnabled ? "true" : "false";
        var modeStr = perfMode.ToString();
        var hudLit = showFpsHud ? "true" : "false";
        var hideDomLit = hideDomWidgetsOnPan ? "true" : "false";

        return $$"""
(function() {
    if (window.__ceWorkspaceInitDone) return;
    window.__ceWorkspaceInitDone = true;
    window.__cfAutoSwitchOutputEnabled = {{autoSwitchLit}};

    function postToHost(payload) {
        try {
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage(JSON.stringify(payload));
            }
        } catch (e) {}
    }

    // =========================================================================
    // 0. ComfyEverywhere Graph Turbo Engine (Built-in Performance Optimizer)
    // =========================================================================
    var origDpr = Math.max(window.devicePixelRatio || 1, 1);
    var perfState = {
        mode: '{{modeStr}}', // 'Quality' | 'Balanced' | 'Turbo'
        showHud: {{hudLit}},
        hideDomOnPan: {{hideDomLit}},
        tabHidden: false,
        interacting: false,
        attachedCanvas: null,
        origSettings: null
    };

    function computeEffectiveDpr(mode) {
        if (mode === 'Turbo') return Math.min(origDpr, 0.78);
        if (mode === 'Balanced') return Math.min(origDpr, 1.0);
        return origDpr;
    }

    // Override devicePixelRatio BEFORE LiteGraph initializes so canvas backing resolution
    // & ctx.scale & pointer hit-testing stay 100% pixel-synchronized!
    try {
        Object.defineProperty(window, 'devicePixelRatio', {
            configurable: true,
            get: function() { return computeEffectiveDpr(perfState.mode); }
        });
    } catch (e) {}

    // Patch Canvas2D shadowBlur on the graph canvas ONLY -> eliminates #1 Canvas2D Gaussian blur bottleneck!
    try {
        var ctxProto = CanvasRenderingContext2D && CanvasRenderingContext2D.prototype;
        if (ctxProto) {
            var blurDesc = Object.getOwnPropertyDescriptor(ctxProto, 'shadowBlur');
            if (blurDesc && blurDesc.set) {
                Object.defineProperty(ctxProto, 'shadowBlur', {
                    configurable: true,
                    get: function() { return blurDesc.get ? blurDesc.get.call(this) : 0; },
                    set: function(val) {
                        if (perfState.mode !== 'Quality' && this.canvas &&
                            (this.canvas.id === 'graph-canvas' || this.canvas.classList.contains('litegraph') || this.__ceGraphCtx)) {
                            blurDesc.set.call(this, 0);
                            return;
                        }
                        blurDesc.set.call(this, val);
                    }
                });
            }
        }
    } catch (e) {}

    function updatePerfCss() {
        try {
            if (!document.head) return;
            var styleEl = document.getElementById('ce-perf-style');
            if (!styleEl) {
                styleEl = document.createElement('style');
                styleEl.id = 'ce-perf-style';
                document.head.appendChild(styleEl);
            }
            if (perfState.mode === 'Quality') {
                styleEl.textContent = '';
                return;
            }
            // Kill expensive backdrop-filter blur over animating canvas & isolate DOM widgets
            styleEl.textContent =
                '*, *::before, *::after { backdrop-filter: none !important; -webkit-backdrop-filter: none !important; }\n' +
                '#graph-canvas, canvas.litegraph { will-change: transform; }\n' +
                '.dom-widget { contain: layout style; }\n' +
                'html.ce-pan-turbo .dom-widget { visibility: hidden !important; pointer-events: none !important; }\n' +
                'html.ce-pan-turbo * { transition: none !important; }\n';
        } catch (e) {}
    }

    function applyCanvasSettings() {
        var c = perfState.attachedCanvas;
        if (!c) return;
        if (!perfState.origSettings) {
            perfState.origSettings = {
                render_shadows: c.render_shadows,
                highquality_render: c.highquality_render,
                render_connection_arrows: c.render_connection_arrows,
                render_canvas_border: c.render_canvas_border,
                always_render_background: c.always_render_background,
                background_image: c.background_image,
                links_render_mode: typeof c.links_render_mode === 'number' ? c.links_render_mode : 2,
                low_quality_zoom_threshold: typeof c.low_quality_zoom_threshold === 'number' ? c.low_quality_zoom_threshold : 0.6,
                render_connections_border: c.render_connections_border,
                use_gradients: c.use_gradients,
                round_radius: typeof c.round_radius === 'number' ? c.round_radius : 8
            };
        }
        var o = perfState.origSettings;
        if (perfState.mode === 'Quality') {
            c.render_shadows = o.render_shadows;
            c.highquality_render = o.highquality_render;
            c.render_connection_arrows = o.render_connection_arrows;
            c.render_canvas_border = o.render_canvas_border;
            c.always_render_background = o.always_render_background;
            c.background_image = o.background_image;
            c.links_render_mode = o.links_render_mode;
            c.low_quality_zoom_threshold = o.low_quality_zoom_threshold;
            c.render_connections_border = o.render_connections_border;
            c.use_gradients = o.use_gradients;
            c.round_radius = o.round_radius;
            c.render_connections = true;
        } else if (perfState.mode === 'Balanced') {
            c.render_shadows = false;
            c.highquality_render = false;
            c.render_connection_arrows = false;
            c.render_canvas_border = false;
            c.always_render_background = false;
            c.clear_background = true;
            c.background_image = null;
            c.use_gradients = false;
            c.round_radius = o.round_radius;
            c.links_render_mode = perfState.interacting ? 0 : o.links_render_mode;
            c.low_quality_zoom_threshold = 0.72;
            c.render_connections_border = false;
            c.render_connections = true;
        } else { // Turbo
            c.render_shadows = false;
            c.highquality_render = false;
            c.render_connection_arrows = false;
            c.render_canvas_border = false;
            c.always_render_background = false;
            c.clear_background = true;
            c.background_image = null;
            c.use_gradients = false;
            c.round_radius = 2;
            c.links_render_mode = 0; // STRAIGHT_LINK -> 3x faster wire rendering
            c.low_quality_zoom_threshold = 1.05; // Aggressive native LOD while keeping titles & widgets legible
            c.render_connections_border = false;
            c.render_connections = !perfState.interacting;
        }

        try {
            if (c.ctx) {
                c.ctx.__ceGraphCtx = true;
                c.ctx.imageSmoothingQuality = perfState.mode === 'Quality' ? 'high' : 'low';
            }
            if (c.bgctx) {
                c.bgctx.__ceGraphCtx = true;
                c.bgctx.imageSmoothingQuality = perfState.mode === 'Quality' ? 'high' : 'low';
            }
        } catch (e) {}

        try {
            if (typeof c.resize === 'function') c.resize();
            if (typeof c.setDirty === 'function') c.setDirty(true, true);
        } catch (e) {}
    }

    var interactTimer = null;
    function beginCanvasInteraction() {
        if (perfState.mode === 'Quality') return;
        if (!perfState.interacting) {
            perfState.interacting = true;
            if (perfState.hideDomOnPan && document.documentElement) {
                document.documentElement.classList.add('ce-pan-turbo');
            }
            var c = perfState.attachedCanvas;
            if (c) {
                if (perfState.mode === 'Turbo') c.render_connections = false;
                else if (perfState.mode === 'Balanced') c.links_render_mode = 0;
            }
        }
        clearTimeout(interactTimer);
        interactTimer = setTimeout(endCanvasInteraction, 140);
    }

    function endCanvasInteraction() {
        if (!perfState.interacting) return;
        perfState.interacting = false;
        if (document.documentElement) document.documentElement.classList.remove('ce-pan-turbo');
        var c = perfState.attachedCanvas;
        if (c) {
            c.render_connections = true;
            if (perfState.mode === 'Balanced' && perfState.origSettings) {
                c.links_render_mode = perfState.origSettings.links_render_mode;
            }
            try { c.setDirty(true, true); } catch (e) {}
        }
    }

    // Lightweight FPS HUD
    var hudEl = null;
    var hudRafId = 0;
    var hudFrames = 0;
    var hudLastTs = 0;

    function stopHud() {
        if (hudRafId) { cancelAnimationFrame(hudRafId); hudRafId = 0; }
        if (hudEl && hudEl.parentNode) hudEl.parentNode.removeChild(hudEl);
        hudEl = null;
    }

    function startHud() {
        if (!perfState.showHud || perfState.tabHidden) { stopHud(); return; }
        if (!document.body) return;
        if (!hudEl) {
            hudEl = document.createElement('div');
            hudEl.id = 'ce-fps-hud';
            hudEl.style.cssText =
                'position:fixed;right:14px;bottom:14px;z-index:99999;pointer-events:none;' +
                'background:rgba(14,18,31,0.84);color:#E2E8F0;border:1px solid rgba(124,108,255,0.55);' +
                'border-radius:14px;padding:5px 11px;font:600 11.5px/1.3 "Segoe UI",system-ui,sans-serif;' +
                'letter-spacing:0.2px;box-shadow:0 4px 12px rgba(0,0,0,0.35);';
            document.body.appendChild(hudEl);
        }
        hudFrames = 0;
        hudLastTs = performance.now();
        if (!hudRafId) {
            var tick = function(now) {
                if (!perfState.showHud || perfState.tabHidden) { stopHud(); return; }
                hudFrames++;
                var dt = now - hudLastTs;
                if (dt >= 500) {
                    var fps = Math.round((hudFrames * 1000) / dt);
                    hudFrames = 0;
                    hudLastTs = now;
                    var nodeCount = 0;
                    try {
                        var g = window.app && window.app.graph;
                        if (g && Array.isArray(g._nodes)) nodeCount = g._nodes.length;
                    } catch (e) {}
                    var modeLbl = perfState.mode === 'Turbo' ? '极速' : (perfState.mode === 'Balanced' ? '平衡' : '画质');
                    var dprLbl = computeEffectiveDpr(perfState.mode).toFixed(2);
                    if (hudEl) {
                        hudEl.textContent = '⚡ ' + modeLbl + ' · ' + fps + ' FPS · ' + nodeCount + ' 节点 · ' + dprLbl + '×';
                    }
                }
                hudRafId = requestAnimationFrame(tick);
            };
            hudRafId = requestAnimationFrame(tick);
        }
    }

    function attachToLiteGraph() {
        try {
            var c = window.app && window.app.canvas;
            if (!c) return false;
            if (perfState.attachedCanvas === c) return true;
            perfState.attachedCanvas = c;

            // Wrap draw() to skip painting when tab is hidden & coalesce synchronous draw storms (e.g. 1000Hz mouse)
            if (!c.__ceDrawWrapped && typeof c.draw === 'function') {
                c.__ceDrawWrapped = true;
                var origDraw = c.draw;
                var lastDrawTs = 0;
                var trailingRaf = 0;
                c.draw = function(force_canvas, force_bgcanvas) {
                    if (perfState.tabHidden) return;
                    if (perfState.mode !== 'Quality') {
                        var now = performance.now();
                        var minInterval = perfState.mode === 'Turbo' ? 16 : 13;
                        if (now - lastDrawTs < minInterval) {
                            if (!trailingRaf) {
                                var self = this;
                                var args = arguments;
                                trailingRaf = requestAnimationFrame(function() {
                                    trailingRaf = 0;
                                    if (!perfState.tabHidden) {
                                        lastDrawTs = performance.now();
                                        origDraw.apply(self, args);
                                    }
                                });
                            }
                            return;
                        }
                        lastDrawTs = now;
                    }
                    return origDraw.apply(this, arguments);
                };
            }

            // Listen to canvas-only pointer/wheel events for Pan/Zoom Turbo
            var canvasEl = c.canvas || document.getElementById('graph-canvas');
            if (canvasEl && !canvasEl.__ceTurboEvents) {
                canvasEl.__ceTurboEvents = true;
                var draggingCanvas = false;
                canvasEl.addEventListener('pointerdown', function(ev) {
                    // Only trigger turbo when interacting with canvas itself (never DOM textareas)
                    if (ev.target === canvasEl) draggingCanvas = true;
                }, { passive: true });
                window.addEventListener('pointermove', function() {
                    if (draggingCanvas) beginCanvasInteraction();
                }, { passive: true });
                window.addEventListener('pointerup', function() {
                    if (draggingCanvas) {
                        draggingCanvas = false;
                        endCanvasInteraction();
                    }
                }, { passive: true });
                canvasEl.addEventListener('wheel', function(ev) {
                    if (ev.target === canvasEl) beginCanvasInteraction();
                }, { passive: true });
            }

            updatePerfCss();
            applyCanvasSettings();
            if (perfState.showHud) startHud();
            return true;
        } catch (e) {
            return false;
        }
    }

    var attachAttempts = 0;
    var attachInterval = setInterval(function() {
        attachAttempts++;
        if (attachToLiteGraph() || attachAttempts > 60) {
            clearInterval(attachInterval);
        }
    }, 500);

    window.__cePerf = {
        apply: function(mode, showHud, hideDomOnPan) {
            perfState.mode = mode || 'Balanced';
            perfState.showHud = !!showHud;
            perfState.hideDomOnPan = !!hideDomOnPan;
            updatePerfCss();
            if (!attachToLiteGraph()) {
                try { window.dispatchEvent(new Event('resize')); } catch (e) {}
            } else {
                applyCanvasSettings();
                try { window.dispatchEvent(new Event('resize')); } catch (e) {}
            }
            if (perfState.showHud && !perfState.tabHidden) startHud();
            else stopHud();
        },
        setTabHidden: function(hidden) {
            perfState.tabHidden = !!hidden;
            var c = perfState.attachedCanvas;
            if (c) {
                c.pause_rendering = perfState.tabHidden;
                if (!perfState.tabHidden) {
                    try { c.setDirty(true, true); } catch (e) {}
                }
            }
            if (perfState.tabHidden) stopHud();
            else if (perfState.showHud) startHud();
        }
    };

    window.addEventListener('DOMContentLoaded', function() {
        updatePerfCss();
        if (perfState.showHud) startHud();
    });

    // =========================================================================
    // 1. Auth & Custom Header Shim
    // =========================================================================
    var extraHeaders = {{headersJson}};
    var headerKeys = Object.keys(extraHeaders);
    if (headerKeys.length > 0) {
        var origFetch = window.fetch;
        window.fetch = function(input, init) {
            try {
                var url = typeof input === 'string' ? input : (input && input.url ? input.url : '');
                var sameOrigin = !url || url.startsWith('/') || url.startsWith(window.location.origin);
                if (sameOrigin) {
                    init = Object.assign({}, init || {});
                    var h = new Headers(init.headers || (typeof input !== 'string' && input && input.headers ? input.headers : undefined));
                    headerKeys.forEach(function(k) { if (!h.has(k)) h.set(k, extraHeaders[k]); });
                    init.headers = h;
                }
            } catch (e) {}
            return origFetch.call(this, input, init);
        };
        var origOpen = XMLHttpRequest.prototype.open;
        var origSend = XMLHttpRequest.prototype.send;
        XMLHttpRequest.prototype.open = function(method, url) {
            this.__ceUrl = url;
            return origOpen.apply(this, arguments);
        };
        XMLHttpRequest.prototype.send = function() {
            try {
                var url = String(this.__ceUrl || '');
                if (!url || url.startsWith('/') || url.startsWith(window.location.origin)) {
                    headerKeys.forEach(function(k) {
                        try { this.setRequestHeader(k, extraHeaders[k]); } catch (e) {}
                    }.bind(this));
                }
            } catch (e) {}
            return origSend.apply(this, arguments);
        };
    }

    // =========================================================================
    // 2. WebSocket Observer (hooked BEFORE ComfyUI opens /ws!)
    // =========================================================================
    var OrigWS = window.WebSocket;
    if (OrigWS) {
        var lastQueueRemaining = 0;
        function handleWsText(raw) {
            try {
                var msg = JSON.parse(raw);
                if (!msg || typeof msg.type !== 'string') return;
                var t = msg.type;
                var data = msg.data || {};

                var sw = window.__cfAppModeAutoSwitch;
                var notifyEvent = function(evName, qRem, extra) {
                    try {
                        if (sw && typeof sw.onTaskEvent === 'function') sw.onTaskEvent(evName);
                    } catch (e) {}
                    var payload = {
                        type: 'ws_task_event',
                        event: evName,
                        queueRemaining: typeof qRem === 'number' ? qRem : -1
                    };
                    if (extra && typeof extra === 'object') {
                        Object.assign(payload, extra);
                    }
                    postToHost(payload);
                };

                if (t === 'execution_start') {
                    notifyEvent('STARTED', -1, { promptId: data.prompt_id || '' });
                } else if (t === 'executed') {
                    var imgs = [];
                    var outObj = data && data.output ? data.output : null;
                    if (outObj) {
                        ['images', 'gifs'].forEach(function(k) {
                            if (Array.isArray(outObj[k])) {
                                outObj[k].forEach(function(im) {
                                    if (im && im.filename) {
                                        imgs.push({
                                            filename: String(im.filename),
                                            subfolder: String(im.subfolder || ''),
                                            type: String(im.type || 'output')
                                        });
                                    }
                                });
                            }
                        });
                    }
                    if (imgs.length > 0) {
                        postToHost({
                            type: 'ws_task_event',
                            event: 'EXECUTED',
                            queueRemaining: -1,
                            promptId: data.prompt_id || '',
                            images: imgs
                        });
                    }
                } else if (t === 'executing' && (data.node === null || data.node === undefined)) {
                    notifyEvent('COMPLETED', -1, { promptId: data.prompt_id || '' });
                } else if (t === 'execution_success') {
                    notifyEvent('COMPLETED', -1, { promptId: data.prompt_id || '' });
                } else if (t === 'execution_interrupted') {
                    notifyEvent('INTERRUPTED', -1, { promptId: data.prompt_id || '' });
                } else if (t === 'execution_error') {
                    notifyEvent('ERROR', -1, { promptId: data.prompt_id || '' });
                } else if (t === 'status') {
                    var rem = data && data.status && data.status.exec_info ? data.status.exec_info.queue_remaining : null;
                    if (typeof rem === 'number') {
                        if (rem > 0 && lastQueueRemaining === 0) notifyEvent('STARTED', rem);
                        else if (rem === 0 && lastQueueRemaining > 0) notifyEvent('COMPLETED', 0);
                        else postToHost({ type: 'ws_task_event', event: 'STATUS', queueRemaining: rem });
                        lastQueueRemaining = rem;
                    }
                }
            } catch (e) {}
        }

        window.WebSocket = function(url, protocols) {
            var ws = protocols !== undefined ? new OrigWS(url, protocols) : new OrigWS(url);
            try {
                if (String(url || '').indexOf('/ws') !== -1) {
                    ws.addEventListener('message', function(ev) {
                        if (typeof ev.data === 'string') handleWsText(ev.data);
                    });
                }
            } catch (e) {}
            return ws;
        };
        window.WebSocket.prototype = OrigWS.prototype;
        Object.keys(OrigWS).forEach(function(k) {
            try { window.WebSocket[k] = OrigWS[k]; } catch (e) {}
        });
    }

    // =========================================================================
    // 3. App Mode Auto-Switch (Edit & Run -> Output -> back to Edit & Run)
    // =========================================================================
    var EDIT_LABELS = ['编辑与运行', 'edit & run', 'edit and run', 'edit', '编辑'];
    var OUTPUT_LABELS = ['输出', 'outputs', 'output', '结果', 'results'];
    var RUN_BTN_LABELS = ['运行', 'run', 'generate', 'queue', '开始生成'];
    var CANCEL_BTN_LABELS = ['取消', '中断', '停止', 'cancel', 'interrupt', 'stop'];

    function normText(el) {
        return ((el.innerText || el.textContent || el.getAttribute('aria-label') || '') + '')
            .replace(/\s+/g, ' ').trim().toLowerCase();
    }
    function isVisible(el) {
        if (!el) return false;
        var r = el.getBoundingClientRect();
        return r.width > 8 && r.height > 8;
    }
    function findTab(matchLabels) {
        var vh = window.innerHeight || document.documentElement.clientHeight || 800;
        var candidates = Array.from(document.querySelectorAll('button, [role="tab"], [role="button"], a, nav div, footer div'));
        var best = null;
        for (var i = 0; i < candidates.length; i++) {
            var el = candidates[i];
            if (!isVisible(el)) continue;
            var txt = normText(el);
            if (!txt) continue;
            if (!matchLabels.some(function(lbl) { return txt === lbl; })) continue;
            var rect = el.getBoundingClientRect();
            if (rect.top > vh * 0.50 || el.getAttribute('role') === 'tab') best = el;
            else if (!best) best = el;
        }
        return best;
    }
    function getAppModeTabs() {
        var editTab = findTab(EDIT_LABELS);
        var outputTab = findTab(OUTPUT_LABELS);
        return (editTab && outputTab && editTab !== outputTab) ? { editTab: editTab, outputTab: outputTab } : null;
    }
    function switchTo(target) {
        var tabs = getAppModeTabs();
        if (!tabs) return false;
        var el = target === 'output' ? tabs.outputTab : tabs.editTab;
        var clickable = (el.closest && el.closest('button, [role="tab"], [role="button"], a')) || el;
        try { clickable.click(); } catch (e) {}
        return true;
    }

    window.__cfAppModeAutoSwitch = {
        onTaskEvent: function(eventName) {
            try {
                if (!window.__cfAutoSwitchOutputEnabled) return;
                if (!getAppModeTabs()) return;
                if (eventName === 'STARTED') {
                    window.__cfDidAutoJumpToOutput = true;
                    clearTimeout(window.__cfJumpTimer);
                    window.__cfJumpTimer = setTimeout(function() {
                        if (window.__cfAutoSwitchOutputEnabled) switchTo('output');
                    }, 140);
                } else if (eventName === 'COMPLETED' || eventName === 'INTERRUPTED' || eventName === 'ERROR') {
                    if (window.__cfDidAutoJumpToOutput) {
                        window.__cfDidAutoJumpToOutput = false;
                        var delayMs = eventName === 'COMPLETED' ? 450 : 180;
                        clearTimeout(window.__cfJumpTimer);
                        window.__cfJumpTimer = setTimeout(function() {
                            if (window.__cfAutoSwitchOutputEnabled) switchTo('edit');
                        }, delayMs);
                    }
                }
            } catch (e) {}
        }
    };

    document.addEventListener('click', function(ev) {
        try {
            if (!window.__cfAutoSwitchOutputEnabled) return;
            var tabs = getAppModeTabs();
            if (!tabs) return;
            var btn = ev.target && ev.target.closest ? ev.target.closest('button, [role="button"]') : null;
            if (!btn) return;
            if (btn === tabs.editTab || btn === tabs.outputTab || tabs.editTab.contains(btn) || tabs.outputTab.contains(btn)) return;
            var txt = normText(btn);
            if (RUN_BTN_LABELS.some(function(lbl) { return txt === lbl; })) {
                window.__cfDidAutoJumpToOutput = true;
                clearTimeout(window.__cfJumpTimer);
                window.__cfJumpTimer = setTimeout(function() {
                    if (window.__cfAutoSwitchOutputEnabled) switchTo('output');
                }, 200);
            } else if (CANCEL_BTN_LABELS.some(function(lbl) { return txt === lbl || txt.indexOf(lbl) === 0; })) {
                if (window.__cfDidAutoJumpToOutput) {
                    window.__cfDidAutoJumpToOutput = false;
                    clearTimeout(window.__cfJumpTimer);
                    window.__cfJumpTimer = setTimeout(function() {
                        if (window.__cfAutoSwitchOutputEnabled) switchTo('edit');
                    }, 250);
                }
            }
        } catch (e) {}
    }, true);

    // =========================================================================
    // 4. Zero-overhead LoRA Manager 'L' toolbar button hook (no hot MutationObserver!)
    // =========================================================================
    var loraHookDone = false;
    function hookLoraButton() {
        if (loraHookDone) return true;
        try {
            var loraGroup = document.querySelector('.lora-manager-top-menu-group');
            if (loraGroup && !loraGroup.__ceHooked) {
                loraGroup.__ceHooked = true;
                loraHookDone = true;
                loraGroup.addEventListener('click', function(ev) {
                    ev.preventDefault();
                    ev.stopPropagation();
                    postToHost({ type: 'switch_to_lora' });
                }, true);
                return true;
            }
        } catch (e) {}
        return false;
    }

    var loraPollCount = 0;
    var loraPoll = setInterval(function() {
        loraPollCount++;
        if (hookLoraButton() || loraPollCount > 25) {
            clearInterval(loraPoll);
        }
    }, 800);

    // =========================================================================
    // 5. Native App Builder Widget Rename Persistence Fix
    //    (Persists renamed labels for custom/DOM/button widgets without node.inputs)
    // =========================================================================
    function installAppRenameFix() {
        if (window.__ceAppRenameFixInstalled) return true;
        if (!window.app || !window.app.graph) return false;
        window.__ceAppRenameFixInstalled = true;
        var PROP_KEY = '__ce_widget_labels';

        function getPinia() {
            try { var r = document.querySelector('#vue-app'); return r && r.__vue_app__ && r.__vue_app__.config && r.__vue_app__.config.globalProperties && r.__vue_app__.config.globalProperties.$pinia; } catch (e) { return null; }
        }
        function getWidgetStore() { try { var p = getPinia(); return p && p._s && p._s.get('widgetValue'); } catch (e) { return null; } }
        function getWorkflowStore() { try { var p = getPinia(); return p && p._s && p._s.get('workflow'); } catch (e) { return null; } }
        function walkNodes(g, fn, seen) {
            seen = seen || new WeakSet();
            if (!g || seen.has(g)) return;
            seen.add(g);
            var nodes = g._nodes || g.nodes || [];
            for (var i = 0; i < nodes.length; i++) {
                var n = nodes[i];
                if (!n) continue;
                fn(n, g);
                if (n.subgraph) walkNodes(n.subgraph, fn, seen);
            }
        }
        function readLiveLabel(w, ws) {
            var sl = '';
            try {
                if (ws && w.widgetId && typeof ws.getWidget === 'function') {
                    var st = ws.getWidget(w.widgetId);
                    if (st && typeof st.label === 'string') sl = st.label.trim();
                }
            } catch (e) {}
            var wl = typeof w.label === 'string' ? w.label.trim() : '';
            return sl || wl || '';
        }
        function captureNode(node, extraMap, ws, allowDelete) {
            if (!node || !Array.isArray(node.widgets)) return;
            var nodeMap = (node.properties && node.properties[PROP_KEY] && typeof node.properties[PROP_KEY] === 'object')
                ? Object.assign({}, node.properties[PROP_KEY]) : {};
            for (var i = 0; i < node.widgets.length; i++) {
                var w = node.widgets[i];
                if (!w || !w.name) continue;
                var lbl = readLiveLabel(w, ws);
                var ek = node.id + ':' + w.name;
                if (lbl && lbl !== w.name) {
                    nodeMap[w.name] = lbl;
                    if (extraMap) extraMap[ek] = lbl;
                } else if (allowDelete) {
                    delete nodeMap[w.name];
                    if (extraMap) delete extraMap[ek];
                }
            }
            if (Object.keys(nodeMap).length > 0) {
                node.properties = node.properties || {};
                node.properties[PROP_KEY] = nodeMap;
            } else if (allowDelete && node.properties) {
                delete node.properties[PROP_KEY];
            }
        }
        function captureAll(g, allowDelete) {
            if (!g) return;
            var ws = getWidgetStore();
            g.extra = g.extra || {};
            var extraMap = (g.extra[PROP_KEY] && typeof g.extra[PROP_KEY] === 'object') ? Object.assign({}, g.extra[PROP_KEY]) : {};
            walkNodes(g, function(n) { captureNode(n, extraMap, ws, allowDelete); });
            if (Object.keys(extraMap).length > 0) g.extra[PROP_KEY] = extraMap;
            else if (allowDelete) delete g.extra[PROP_KEY];
        }
        function restoreAll(g) {
            if (!g) return;
            var ws = getWidgetStore();
            var extraMap = (g.extra && g.extra[PROP_KEY] && typeof g.extra[PROP_KEY] === 'object') ? g.extra[PROP_KEY] : {};
            var restored = false;
            walkNodes(g, function(node) {
                if (!Array.isArray(node.widgets)) return;
                var nodeMap = (node.properties && node.properties[PROP_KEY] && typeof node.properties[PROP_KEY] === 'object') ? node.properties[PROP_KEY] : null;
                for (var i = 0; i < node.widgets.length; i++) {
                    var w = node.widgets[i];
                    if (!w || !w.name) continue;
                    var saved = (nodeMap && typeof nodeMap[w.name] === 'string' && nodeMap[w.name].trim())
                        || (typeof extraMap[node.id + ':' + w.name] === 'string' && extraMap[node.id + ':' + w.name].trim()) || '';
                    if (!saved || saved === w.name) continue;
                    if (w.label !== saved) { w.label = saved; restored = true; }
                    try {
                        if (ws && w.widgetId && typeof ws.getWidget === 'function') {
                            var st = ws.getWidget(w.widgetId);
                            if (st && st.label !== saved) { st.label = saved; restored = true; }
                        }
                    } catch (e) {}
                    try {
                        if (Array.isArray(node.inputs)) {
                            var slot = node.inputs.find(function(inp) { return inp && ((w.widgetId && inp.widgetId === w.widgetId) || (inp.widget && inp.widget.name === w.name)); });
                            if (slot && slot.label !== saved) { slot.label = saved; restored = true; }
                        }
                    } catch (e) {}
                }
            });
            if (restored) { try { window.app && window.app.canvas && window.app.canvas.setDirty(true, true); } catch (e) {} }
        }
        function scheduleRestore(g) {
            restoreAll(g);
            setTimeout(function() { restoreAll(g); }, 150);
            setTimeout(function() { restoreAll(g); }, 600);
            setTimeout(function() { restoreAll(g); }, 1500);
            setTimeout(function() { restoreAll(g); }, 2800);
        }
        function hookGraph(g) {
            if (!g || g.__ceRenameHooksAttached) return;
            g.__ceRenameHooksAttached = true;
            if (typeof g.serialize === 'function') {
                var origSer = g.serialize;
                g.serialize = function() {
                    try { captureAll(this, false); } catch (e) {}
                    return origSer.apply(this, arguments);
                };
            }
            if (typeof g.configure === 'function') {
                var origCfg = g.configure;
                g.configure = function() {
                    var r = origCfg.apply(this, arguments);
                    try { scheduleRestore(this); } catch (e) {}
                    return r;
                };
            }
            try {
                if (g.events && typeof g.events.addEventListener === 'function') {
                    g.events.addEventListener('node:slot-label:changed', function(ev) {
                        try {
                            var nid = ev && ev.detail ? ev.detail.nodeId : undefined;
                            var ws = getWidgetStore();
                            g.extra = g.extra || {};
                            var extraMap = (g.extra[PROP_KEY] && typeof g.extra[PROP_KEY] === 'object') ? Object.assign({}, g.extra[PROP_KEY]) : {};
                            var tn = nid !== undefined && typeof g.getNodeById === 'function' ? g.getNodeById(nid) : null;
                            if (tn) {
                                captureNode(tn, extraMap, ws, true);
                                if (Object.keys(extraMap).length > 0) g.extra[PROP_KEY] = extraMap;
                                else delete g.extra[PROP_KEY];
                            } else {
                                captureAll(g, true);
                            }
                            var wfs = getWorkflowStore();
                            if (wfs && wfs.activeWorkflow && wfs.activeWorkflow.changeTracker && typeof wfs.activeWorkflow.changeTracker.captureCanvasState === 'function') {
                                wfs.activeWorkflow.changeTracker.captureCanvasState();
                            }
                        } catch (e) {}
                    });
                    g.events.addEventListener('configured', function() { scheduleRestore(g); });
                }
            } catch (e) {}
        }
        hookGraph(window.app.graph);
        scheduleRestore(window.app.graph);
        return true;
    }

    var renamePollCount = 0;
    var renamePoll = setInterval(function() {
        renamePollCount++;
        if (installAppRenameFix() || renamePollCount > 40) {
            clearInterval(renamePoll);
        }
    }, 500);
})();
""";
    }

    public static string BuildApplyPerfModeScript(PerformanceMode mode, bool showHud, bool hideDomOnPan)
    {
        return $"(function(){{ if (window.__cePerf) window.__cePerf.apply('{mode}', {(showHud ? "true" : "false")}, {(hideDomOnPan ? "true" : "false")}); }})();";
    }

    public static string BuildSetTabHiddenScript(bool hidden)
    {
        return $"(function(){{ if (window.__cePerf) window.__cePerf.setTabHidden({(hidden ? "true" : "false")}); }})();";
    }

    public static string BuildLoraWebViewInitScript(Dictionary<string, string> extraHeaders)
    {
        var headersJson = JsonSerializer.Serialize(extraHeaders ?? new Dictionary<string, string>());
        return $$"""
(function() {
    if (window.__ceLoraInitDone) return;
    window.__ceLoraInitDone = true;

    function postToHost(payload) {
        try {
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage(JSON.stringify(payload));
            }
        } catch (e) {}
    }

    var extraHeaders = {{headersJson}};
    var headerKeys = Object.keys(extraHeaders);
    var origFetch = window.fetch;
    window.fetch = function(input, init) {
        var url = typeof input === 'string' ? input : (input && input.url ? input.url : '');
        var method = ((init && init.method) || (typeof input !== 'string' && input && input.method) || 'GET').toUpperCase();
        var bodyStr = '';
        try {
            if (init && typeof init.body === 'string') bodyStr = init.body;
            if (headerKeys.length > 0 && (!url || url.startsWith('/') || url.startsWith(window.location.origin))) {
                init = Object.assign({}, init || {});
                var h = new Headers(init.headers || (typeof input !== 'string' && input && input.headers ? input.headers : undefined));
                headerKeys.forEach(function(k) { if (!h.has(k)) h.set(k, extraHeaders[k]); });
                init.headers = h;
            }
        } catch (e) {}

        return origFetch.apply(this, arguments).then(function(response) {
            try {
                if (response && response.ok && method === 'POST') {
                    if (url.indexOf('/api/lm/update-lora-code') !== -1) {
                        var label = '已发送 LoRA 至工作流';
                        try {
                            var p = JSON.parse(bodyStr || '{}');
                            label += p.mode === 'replace' ? '（替换模式）' : '（追加模式）';
                        } catch (e) {}
                        postToHost({ type: 'workflow_action', action: 'LORA', summary: label });
                    } else if (url.indexOf('/api/lm/update-node-widget') !== -1 || url.indexOf('/api/lm/update-widget') !== -1) {
                        postToHost({ type: 'workflow_action', action: 'WIDGET', summary: '已将参数同步至当前工作流' });
                    } else if (url.indexOf('/api/lm/load-workflow') !== -1 || url.indexOf('/open-in-comfyui') !== -1) {
                        postToHost({ type: 'workflow_action', action: 'WORKFLOW', summary: '已在工作台加载该工作流' });
                    } else if (url.indexOf('/api/lm/send-image') !== -1 || url.indexOf('/api/lm/send_image') !== -1) {
                        postToHost({ type: 'workflow_action', action: 'IMAGE', summary: '已将参考图发送至工作流' });
                    }
                }
            } catch (e) {}
            return response;
        });
    };
})();
""";
    }

    public const string ToggleAppModeScript = """
(function() {
    try {
        var selectors = [
            'button[aria-label*="App Mode" i]', 'button[aria-label*="Graph Mode" i]',
            'button[title*="App Mode" i]', 'button[title*="Graph Mode" i]',
            'button[data-testid*="app-mode" i]', 'button[data-testid*="linear" i]',
            '.app-mode-toggle', '[data-testid="mode-toggle"]'
        ];
        for (var i = 0; i < selectors.length; i++) {
            var btn = document.querySelector(selectors[i]);
            if (btn) { btn.click(); return 'clicked_selector'; }
        }
        var allBtns = Array.from(document.querySelectorAll('button, [role="button"]'));
        var target = allBtns.find(function(b) {
            var txt = (b.innerText || b.textContent || b.getAttribute('aria-label') || '').trim().toLowerCase();
            return txt === 'app mode' || txt === 'graph mode' || txt === 'enter app mode' || txt === 'exit app mode'
                || txt === '应用模式' || txt === '节点模式' || txt === '退出应用模式' || txt === '进入应用模式';
        });
        if (target) { target.click(); return 'clicked_text'; }

        var vueRoot = document.querySelector('#vue-app');
        var pinia = vueRoot && vueRoot.__vue_app__ && vueRoot.__vue_app__.config && vueRoot.__vue_app__.config.globalProperties && vueRoot.__vue_app__.config.globalProperties.$pinia;
        if (pinia && pinia._s) {
            var cmdStore = pinia._s.get('command');
            if (cmdStore && typeof cmdStore.execute === 'function') {
                var candidates = ['Comfy.ToggleAppMode', 'Comfy.ToggleLinearMode', 'Workspace.ToggleAppMode'];
                for (var j = 0; j < candidates.length; j++) {
                    try { cmdStore.execute(candidates[j]); return 'executed_cmd'; } catch (e) {}
                }
            }
            var appModeStore = pinia._s.get('appMode') || pinia._s.get('linearMode');
            if (appModeStore) {
                if (typeof appModeStore.toggle === 'function') { appModeStore.toggle(); return 'toggled_store'; }
                if (typeof appModeStore.isAppMode === 'boolean') { appModeStore.isAppMode = !appModeStore.isAppMode; return 'flipped_store'; }
            }
        }
    } catch (e) { return 'error:' + e.message; }
    return 'not_found';
})();
""";

    public const string RefreshLoraRegistryScript = """
(function() {
    try {
        if (window.app && window.app.extensions) {
            var ext = window.app.extensions.find(function(e) { return e && e.name === 'LoraManager.WorkflowRegistry'; });
            if (ext && typeof ext.refreshRegistry === 'function') {
                ext.refreshRegistry(true);
                return 'refreshed';
            }
        }
    } catch (e) {}
    return 'noop';
})();
""";

    public const string OpenLoraSettingsScript = """
(function() {
    var tryOpen = function(attempt) {
        try {
            var modal = document.getElementById('settingsModal');
            var toggleBtn = document.querySelector('.settings-toggle, #settingsBtn, [data-action="open-settings"], button[title*="设置"], button[title*="Settings" i]');
            if (modal && modal.style.display === 'block') return;
            if (toggleBtn) toggleBtn.click();
            else if (window.modalManager && typeof window.modalManager.showModal === 'function') window.modalManager.showModal('settingsModal');
            else if (modal) modal.style.display = 'block';
            else if (attempt < 10) { setTimeout(function() { tryOpen(attempt + 1); }, 350); return; }

            if (modal && !modal.__ceCloseObs) {
                modal.__ceCloseObs = true;
                var wasOpen = true;
                var obs = new MutationObserver(function() {
                    var isNowHidden = modal.style.display === 'none' || getComputedStyle(modal).display === 'none';
                    if (wasOpen && isNowHidden && window.chrome && window.chrome.webview) {
                        window.chrome.webview.postMessage(JSON.stringify({ type: 'lora_settings_closed' }));
                    }
                    wasOpen = !isNowHidden;
                });
                obs.observe(modal, { attributes: true, attributeFilter: ['style', 'class'] });
            }
        } catch (e) {}
    };
    tryOpen(0);
})();
""";

    public const string CloseLoraSettingsScript = """
(function() {
    try {
        var modal = document.getElementById('settingsModal');
        if (!modal) return;
        var closeBtn = modal.querySelector('.close-modal, .modal-close, button[aria-label="Close"], .close');
        if (closeBtn) { closeBtn.click(); return; }
        modal.style.display = 'none';
    } catch (e) {}
})();
""";

    public static string BuildLoadWorkflowScript(string workflowJson, string workflowName, bool preferAppMode)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(workflowJson));
        var safeName = JsonSerializer.Serialize(workflowName);
        var preferLit = preferAppMode ? "true" : "false";

        return $$"""
(async function() {
    try {
        var binStr = atob("{{b64}}");
        var bytes = new Uint8Array(binStr.length);
        for (var i = 0; i < binStr.length; i++) bytes[i] = binStr.charCodeAt(i);
        var raw = new TextDecoder('utf-8').decode(bytes);
        var wf = JSON.parse(raw);
        var name = {{safeName}};
        if (!window.app) return 'no_app';

        var vals = Object.values(wf);
        var isApi = !Array.isArray(wf.nodes) && vals.length > 0 && vals.every(function(v) { return v && typeof v.class_type === 'string'; });
        if (isApi && typeof window.app.loadApiJson === 'function') {
            await window.app.loadApiJson(wf, name);
        } else if (typeof window.app.loadGraphData === 'function') {
            await window.app.loadGraphData(wf, true, true, name, { openSource: 'file_button' });
        }

        var hasAppMeta = !!(wf && wf.extra && (wf.extra.linearMode || wf.extra.linearData || wf.extra.app_mode)) || name.toLowerCase().endsWith('.app');
        if ({{preferLit}} && hasAppMeta) {
            setTimeout(function() {
                try {
                    var btn = Array.from(document.querySelectorAll('button, [role="button"]')).find(function(b) {
                        var txt = (b.innerText || b.textContent || b.getAttribute('aria-label') || '').trim().toLowerCase();
                        return txt === 'app mode' || txt === 'enter app mode' || txt === '应用模式' || txt === '进入应用模式';
                    });
                    if (btn) btn.click();
                } catch (e) {}
            }, 350);
        }
        return 'ok';
    } catch (e) { return 'error:' + e.message; }
})();
""";
    }

    public static string BuildApplyTriggersAndQueueScript(
        string reqId,
        List<string> activeWords,
        List<string> allWords,
        Dictionary<string, TriggerWordItemMeta>? wordMeta,
        List<TriggerWordPreset>? presets,
        int batchCount)
    {
        var reqIdJson = JsonSerializer.Serialize(reqId ?? "");
        var activeJson = JsonSerializer.Serialize(activeWords ?? new List<string>());
        var allJson = JsonSerializer.Serialize(allWords ?? new List<string>());
        var metaDict = new Dictionary<string, object>();
        if (wordMeta != null)
        {
            foreach (var kv in wordMeta)
            {
                metaDict[kv.Key] = new
                {
                    category = kv.Value.Category,
                    code = kv.Value.Code,
                    color = kv.Value.Color,
                    note = kv.Value.Note,
                    preview_url = kv.Value.PreviewUrl
                };
            }
        }
        var metaJson = JsonSerializer.Serialize(metaDict);
        var presetsList = (presets ?? new List<TriggerWordPreset>()).Select(p => new
        {
            id = p.Id,
            name = p.Name,
            words = p.Words,
            preview_url = p.PreviewUrl,
            note = p.Note
        }).ToList();
        var presetsJson = JsonSerializer.Serialize(presetsList);
        var safeBatch = Math.Max(1, Math.Min(batchCount, 50));

        return $$"""
(function() {
    var reqId = {{reqIdJson}};
    function reply(ok, updatedNodes, error) {
        try {
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage(JSON.stringify({
                    type: 'batch_queue_result',
                    reqId: reqId,
                    ok: !!ok,
                    updatedNodes: updatedNodes || 0,
                    error: error ? String(error) : ''
                }));
            }
        } catch (e) {}
    }

    (async function() {
        try {
            if (!window.app || !window.app.graph) {
                reply(false, 0, 'ComfyUI 工作台尚未加载完成');
                return;
            }
            var activeWords = {{activeJson}};
            var allWords = {{allJson}};
            var wordMeta = {{metaJson}};
            var presets = {{presetsJson}};
            var batchCount = {{safeBatch}};

            function walkNodes(g, fn, seen) {
                seen = seen || new WeakSet();
                if (!g || seen.has(g)) return;
                seen.add(g);
                var nodes = g._nodes || g.nodes || [];
                for (var i = 0; i < nodes.length; i++) {
                    var n = nodes[i];
                    if (!n) continue;
                    fn(n);
                    if (n.subgraph) walkNodes(n.subgraph, fn, seen);
                }
            }

            function norm(s) {
                return String(s || '').trim().toLowerCase().replace(/\s+/g, ' ').replace(/,+\s*$/g, '');
            }

            function splitTokens(s) {
                return String(s || '').split(',').map(function(x) { return x.trim(); }).filter(Boolean);
            }

            var activeSet = new Set(activeWords.map(norm).filter(Boolean));
            var activeTokens = new Set();
            activeWords.forEach(function(w) {
                splitTokens(w).forEach(function(tok) {
                    var nt = norm(tok);
                    if (nt) activeTokens.add(nt);
                });
            });

            var updatedNodes = 0;
            walkNodes(window.app.graph, function(node) {
                var cls = node.comfyClass || node.type || '';
                if (cls !== 'TriggerWord Toggle (LoraManager)') return;

                try {
                    if (typeof node.setTriggerWordMeta === 'function') {
                        node.setTriggerWordMeta(wordMeta, presets);
                    }
                } catch (e) {}

                var tagWidget = Array.isArray(node.widgets)
                    ? node.widgets.find(function(w) { return w && w.name === 'toggle_trigger_words'; })
                    : null;
                if (!tagWidget) return;

                var groupModeWidget = node.widgets.find(function(w) { return w && w.name === 'group_mode'; });
                var isGroupMode = groupModeWidget ? !!groupModeWidget.value : true;

                var current = Array.isArray(tagWidget.value) ? tagWidget.value.slice() : [];
                var existingKeys = new Set(current.map(function(t) { return norm(t && t.text); }));
                var mergedOrder = [];
                var seenOrder = new Set();
                (allWords || []).concat(activeWords || []).forEach(function(w) {
                    var s = String(w || '').trim();
                    var k = norm(s);
                    if (s && !seenOrder.has(k)) {
                        seenOrder.add(k);
                        mergedOrder.push(s);
                    }
                });

                function makeGroupTag(text, isActive) {
                    return {
                        text: text,
                        active: !!isActive,
                        highlighted: false,
                        strength: null,
                        items: splitTokens(text).map(function(tok) {
                            return { text: tok, active: true, highlighted: false, strength: null };
                        })
                    };
                }

                if (current.length === 0 && mergedOrder.length > 0) {
                    if (isGroupMode) {
                        current = mergedOrder.map(function(w) {
                            return makeGroupTag(w, activeSet.has(norm(w)));
                        });
                    } else {
                        var seenTok = new Set();
                        mergedOrder.forEach(function(w) {
                            splitTokens(w).forEach(function(tok) {
                                var tk = norm(tok);
                                if (tok && !seenTok.has(tk)) {
                                    seenTok.add(tk);
                                    current.push({ text: tok, active: activeTokens.has(tk), highlighted: false, strength: null });
                                }
                            });
                        });
                    }
                } else {
                    if (isGroupMode) {
                        activeWords.forEach(function(w) {
                            var s = String(w || '').trim();
                            if (s && !existingKeys.has(norm(s))) {
                                current.push(makeGroupTag(s, true));
                                existingKeys.add(norm(s));
                            }
                        });
                    }
                    current = current.map(function(t) {
                        var key = norm(t && t.text);
                        var shouldActive = isGroupMode
                            ? activeSet.has(key)
                            : (activeSet.has(key) || activeTokens.has(key));
                        var next = Object.assign({}, t, { active: shouldActive });
                        if (shouldActive && Array.isArray(next.items)) {
                            next.items = next.items.map(function(it) { return Object.assign({}, it, { active: true }); });
                        }
                        return next;
                    });
                }

                tagWidget.value = current;
                if (typeof tagWidget.callback === 'function') {
                    try { tagWidget.callback(current); } catch (e) {}
                }
                updatedNodes++;
            });

            try {
                if (window.app.canvas && typeof window.app.canvas.setDirty === 'function') {
                    window.app.canvas.setDirty(true, true);
                }
            } catch (e) {}

            if (typeof window.app.queuePrompt === 'function') {
                await window.app.queuePrompt(0, batchCount);
                reply(true, updatedNodes, '');
                return;
            }

            var runBtn = Array.from(document.querySelectorAll('button, [role="button"]')).find(function(b) {
                var txt = (b.innerText || b.textContent || b.getAttribute('aria-label') || '').trim().toLowerCase();
                return txt === 'run' || txt === '运行' || txt === 'queue prompt' || txt === '生成';
            });
            if (runBtn) {
                runBtn.click();
                reply(true, updatedNodes, '');
                return;
            }

            reply(false, updatedNodes, '未找到 ComfyUI 队列执行入口 (app.queuePrompt)');
        } catch (e) {
            reply(false, 0, e && e.message ? e.message : String(e));
        }
    })();
    return 'dispatched';
})();
""";
    }
}
