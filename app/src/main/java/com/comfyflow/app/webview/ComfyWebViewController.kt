package com.comfyflow.app.webview

import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.net.Uri
import android.net.http.SslError
import android.os.Handler
import android.os.Looper
import android.util.Base64
import android.view.ViewGroup
import android.webkit.CookieManager
import android.webkit.HttpAuthHandler
import android.webkit.JavascriptInterface
import android.webkit.SslErrorHandler
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.webkit.ScriptHandler
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import com.comfyflow.app.data.BatchQueueResult
import com.comfyflow.app.data.BridgeActionType
import com.comfyflow.app.data.LoraBridgeEvent
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.TriggerWordItemMeta
import com.comfyflow.app.data.TriggerWordPreset
import com.comfyflow.app.network.ComfyApiClient
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.ByteArrayInputStream
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

data class WebPageState(
    val isLoading: Boolean = false,
    val progress: Int = 0,
    val currentUrl: String = "",
    val errorMessage: String? = null,
    val isLoadedOnce: Boolean = false
)

class ComfyWebViewController(
    private val context: Context,
    private val apiClient: ComfyApiClient,
    private val onRequestFileChooser: (ValueCallback<Array<Uri>>, WebChromeClient.FileChooserParams) -> Unit,
    private val onBridgeEvent: (LoraBridgeEvent) -> Unit,
    private val onSwitchToLoraTab: () -> Unit,
    private val onSwitchToWorkspaceTab: () -> Unit,
    private val onLoraSettingsClosed: () -> Unit,
    private val onWorkspaceWsEvent: (type: String, payloadJson: String) -> Unit,
    private val onExternalUrl: (String) -> Unit
) {
    private val mainHandler = Handler(Looper.getMainLooper())
    private val json = Json { encodeDefaults = true }

    private val _workspaceState = MutableStateFlow(WebPageState())
    val workspaceState: StateFlow<WebPageState> = _workspaceState.asStateFlow()

    private val _loraState = MutableStateFlow(WebPageState())
    val loraState: StateFlow<WebPageState> = _loraState.asStateFlow()

    private val _activeLoraSection = MutableStateFlow("loras")
    val activeLoraSection: StateFlow<String> = _activeLoraSection.asStateFlow()

    private var currentProfile: ServerProfile? = null
    private var currentOkHttp: OkHttpClient? = null
    private var mobileUiPolishEnabled: Boolean = true
    private var workspaceCompactScaleEnabled: Boolean = true
    private var appModeAutoSwitchOutputEnabled: Boolean = true
    private var pendingOpenSettingsAfterLoad: Boolean = false
    private val pendingBatchQueueCalls = ConcurrentHashMap<String, CompletableDeferred<BatchQueueResult>>()

    val workspaceWebView: WebView = createConfiguredWebView(isLoraManager = false)
    val loraWebView: WebView = createConfiguredWebView(isLoraManager = true)

    private var fastStart = true
    private var cacheScript: ScriptHandler? = null
    private val cacheSource by lazy { context.assets.open("fast-start.js").bufferedReader().use { it.readText() } }
    private val _cacheStatus = MutableStateFlow("等待工作台加载")
    val cacheStatus = _cacheStatus.asStateFlow()

    fun setFastStart(enabled: Boolean) {
        if (fastStart == enabled) return
        fastStart = enabled
        currentProfile?.let { installFastStart(it) }
        cacheCommand(if (enabled) "on" else "off")
    }

    private fun installFastStart(profile: ServerProfile) {
        cacheScript?.remove()
        cacheScript = null
        val url = profile.baseUrl.toHttpUrlOrNull()
        if (url == null || url.username.isNotEmpty() || url.password.isNotEmpty() ||
            url.query != null || url.fragment != null || profile.buildAuthHeaders().isNotEmpty()) {
            _cacheStatus.value = "当前连接使用原始接口"
            return
        }
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) {
            _cacheStatus.value = "请更新 Android System WebView 以启用节点缓存"
            return
        }
        val origin = url.newBuilder().encodedPath("/").build().toString().trimEnd('/')
        val base = json.encodeToString(url.toString().trimEnd('/'))
        val id = json.encodeToString(profile.id)
        _cacheStatus.value = "等待工作台读取节点"
        cacheScript = runCatching {
            WebViewCompat.addDocumentStartJavaScript(workspaceWebView,
                "$cacheSource($id, $base, $fastStart);", setOf(origin))
        }.getOrElse {
            _cacheStatus.value = "当前 WebView 无法启用节点缓存"
            null
        }
    }

    fun cacheCommand(action: String) {
        if (cacheScript == null) return
        val script = cacheScript
        workspaceWebView.evaluateJavascript("window.ceMobileCache?.command(${json.encodeToString(action)})") { result ->
            if (script === cacheScript && result != null && result != "null") {
                runCatching { json.decodeFromString<String>(result) }.getOrNull()?.let {
                    _cacheStatus.value = it.take(90)
                }
            }
        }
    }

    fun setMobileUiPolish(enabled: Boolean) {
        mobileUiPolishEnabled = enabled
        injectPolishCss(workspaceWebView, isLora = false)
        if (_loraState.value.isLoadedOnce) {
            injectPolishCss(loraWebView, isLora = true)
        }
    }

    fun setWorkspaceCompactScale(enabled: Boolean) {
        if (workspaceCompactScaleEnabled == enabled) return
        workspaceCompactScaleEnabled = enabled
        if (_workspaceState.value.isLoadedOnce) {
            injectPolishCss(workspaceWebView, isLora = false)
        }
    }

    fun setAppModeAutoSwitchOutput(enabled: Boolean) {
        appModeAutoSwitchOutputEnabled = enabled
        mainHandler.post {
            workspaceWebView.evaluateJavascript(
                "window.__cfAutoSwitchOutputEnabled = $enabled;",
                null
            )
        }
    }

    fun notifyAppModeTaskEvent(eventName: String) {
        if (!appModeAutoSwitchOutputEnabled) return
        mainHandler.post {
            val js = """
                (function() {
                    try {
                        if (window.__cfAppModeAutoSwitch && typeof window.__cfAppModeAutoSwitch.onTaskEvent === 'function') {
                            window.__cfAppModeAutoSwitch.onTaskEvent('$eventName');
                        }
                    } catch (e) {}
                })();
            """.trimIndent()
            workspaceWebView.evaluateJavascript(js, null)
        }
    }

    fun bindProfile(profile: ServerProfile, forceReload: Boolean = false) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        if (baseUrl.isBlank()) return

        val isSameProfile = currentProfile?.id == profile.id &&
            currentProfile?.baseUrl == profile.baseUrl &&
            currentProfile?.buildAuthHeaders() == profile.buildAuthHeaders() &&
            currentProfile?.trustSelfSignedSsl == profile.trustSelfSignedSsl

        currentProfile = profile
        currentOkHttp = apiClient.buildOkHttpClient(profile, timeoutSeconds = 20L)

        if (isSameProfile && !forceReload && _workspaceState.value.isLoadedOnce) {
            return
        }

        val headers = profile.buildAuthHeaders()
        mainHandler.post {
            if (currentProfile != profile) return@post
            installFastStart(profile)
            _workspaceState.value = WebPageState(isLoading = true, progress = 10, currentUrl = baseUrl)
            // Lazy-load loraWebView ONLY when user explicitly opens WebView mode or LoRA Settings!
            // Eliminates startup CPU/network contention and speeds up ComfyUI boot significantly.
            _loraState.value = WebPageState(isLoading = false, progress = 0, currentUrl = "", isLoadedOnce = false)
            workspaceWebView.loadUrl(baseUrl, headers)
        }
    }

    fun reloadWorkspace() {
        val profile = currentProfile ?: return
        mainHandler.post {
            _workspaceState.value = _workspaceState.value.copy(errorMessage = null, isLoading = true)
            val url = workspaceWebView.url?.takeIf { it.startsWith("http") } ?: profile.baseUrl
            workspaceWebView.loadUrl(url, profile.buildAuthHeaders())
        }
    }

    fun reloadLoraManager() {
        val profile = currentProfile ?: return
        mainHandler.post {
            _loraState.value = _loraState.value.copy(errorMessage = null, isLoading = true)
            val url = loraWebView.url?.takeIf { it.startsWith("http") } ?: profile.lorasUrl(_activeLoraSection.value)
            loraWebView.loadUrl(url, profile.buildAuthHeaders())
        }
    }

    fun navigateLoraSection(section: String) {
        val profile = currentProfile ?: return
        _activeLoraSection.value = section
        val targetUrl = profile.lorasUrl(section)
        mainHandler.post {
            _loraState.value = _loraState.value.copy(errorMessage = null, isLoading = true, currentUrl = targetUrl)
            loraWebView.loadUrl(targetUrl, profile.buildAuthHeaders())
        }
    }

    fun openLoraManagerSettings() {
        val profile = currentProfile ?: return
        mainHandler.post {
            if (!_loraState.value.isLoadedOnce) {
                pendingOpenSettingsAfterLoad = true
                loraWebView.loadUrl(profile.lorasUrl("loras"), profile.buildAuthHeaders())
                return@post
            }
            evaluateOpenLoraSettingsJs()
        }
    }

    fun closeLoraManagerSettings() {
        pendingOpenSettingsAfterLoad = false
        mainHandler.post {
            val js = """
                (function() {
                    try {
                        var modal = document.getElementById('settingsModal');
                        if (!modal) return;
                        var closeBtn = modal.querySelector('.close-modal, .modal-close, button[aria-label="Close"], .close');
                        if (closeBtn) { closeBtn.click(); return; }
                        modal.style.display = 'none';
                    } catch (e) {}
                })();
            """.trimIndent()
            loraWebView.evaluateJavascript(js, null)
        }
    }

    private fun evaluateOpenLoraSettingsJs() {
        val js = """
            (function() {
                var tryOpen = function(attempt) {
                    try {
                        var modal = document.getElementById('settingsModal');
                        var toggleBtn = document.querySelector('.settings-toggle, #settingsBtn, [data-action="open-settings"], button[title*="设置"], button[title*="Settings" i]');
                        if (modal && modal.style.display === 'block') return;
                        if (toggleBtn) {
                            toggleBtn.click();
                        } else if (window.modalManager && typeof window.modalManager.showModal === 'function') {
                            window.modalManager.showModal('settingsModal');
                        } else if (modal) {
                            modal.style.display = 'block';
                        } else if (attempt < 8) {
                            setTimeout(function() { tryOpen(attempt + 1); }, 350);
                            return;
                        }
                        if (modal && !modal.__cfCloseObserverInstalled) {
                            modal.__cfCloseObserverInstalled = true;
                            var wasOpen = true;
                            var obs = new MutationObserver(function() {
                                var isNowHidden = modal.style.display === 'none' || getComputedStyle(modal).display === 'none';
                                if (wasOpen && isNowHidden && window.ComfyFlowBridge) {
                                    window.ComfyFlowBridge.notifyLoraSettingsClosed();
                                }
                                wasOpen = !isNowHidden;
                            });
                            obs.observe(modal, { attributes: true, attributeFilter: ['style', 'class'] });
                        }
                    } catch (e) {}
                };
                tryOpen(0);
            })();
        """.trimIndent()
        loraWebView.evaluateJavascript(js, null)
    }

    fun triggerLoraRegistryRefresh() {
        mainHandler.post {
            val js = """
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
            """.trimIndent()
            workspaceWebView.evaluateJavascript(js, null)
        }
    }

    fun toggleAppMode() {
        mainHandler.post {
            val js = """
                (function() {
                    try {
                        // 1. Try ComfyUI frontend command store / keyboard shortcut or visible toggle button
                        var selectors = [
                            'button[aria-label*="App Mode" i]',
                            'button[aria-label*="Graph Mode" i]',
                            'button[title*="App Mode" i]',
                            'button[title*="Graph Mode" i]',
                            'button[data-testid*="app-mode" i]',
                            'button[data-testid*="linear" i]',
                            '.app-mode-toggle',
                            '[data-testid="mode-toggle"]'
                        ];
                        for (var i = 0; i < selectors.length; i++) {
                            var btn = document.querySelector(selectors[i]);
                            if (btn) { btn.click(); return 'clicked_selector'; }
                        }
                        // 2. Search buttons by text content ("App Mode", "Graph Mode", "应用模式", "节点模式", "Exit App")
                        var allBtns = Array.from(document.querySelectorAll('button, [role="button"]'));
                        var target = allBtns.find(function(b) {
                            var txt = (b.innerText || b.textContent || b.getAttribute('aria-label') || '').trim().toLowerCase();
                            return txt === 'app mode' || txt === 'graph mode' || txt === 'enter app mode' || txt === 'exit app mode'
                                || txt === '应用模式' || txt === '节点模式' || txt === '退出应用模式' || txt === '进入应用模式';
                        });
                        if (target) { target.click(); return 'clicked_text'; }

                        // 3. Try Vue/Pinia internal store if exposed on #vue-app
                        var vueRoot = document.querySelector('#vue-app');
                        var pinia = vueRoot && vueRoot.__vue_app__ && vueRoot.__vue_app__.config && vueRoot.__vue_app__.config.globalProperties && vueRoot.__vue_app__.config.globalProperties.${'$'}pinia;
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
                    } catch (e) {
                        return 'error:' + e.message;
                    }
                    return 'not_found';
                })();
            """.trimIndent()
            workspaceWebView.evaluateJavascript(js, null)
        }
    }

    fun loadWorkflowInWorkspace(workflowJson: String, workflowName: String, preferAppMode: Boolean) {
        val b64 = Base64.encodeToString(workflowJson.toByteArray(Charsets.UTF_8), Base64.NO_WRAP)
        val safeName = json.encodeToString(workflowName)
        mainHandler.post {
            val js = """
                (async function() {
                    try {
                        var binStr = atob("$b64");
                        var bytes = new Uint8Array(binStr.length);
                        for (var i = 0; i < binStr.length; i++) bytes[i] = binStr.charCodeAt(i);
                        var raw = new TextDecoder('utf-8').decode(bytes);
                        var wf = JSON.parse(raw);
                        var name = $safeName;
                        if (!window.app) return 'no_app';

                        var vals = Object.values(wf);
                        var isApi = !Array.isArray(wf.nodes) && vals.length > 0 && vals.every(function(v) { return v && typeof v.class_type === 'string'; });
                        if (isApi && typeof window.app.loadApiJson === 'function') {
                            await window.app.loadApiJson(wf, name);
                        } else if (typeof window.app.loadGraphData === 'function') {
                            await window.app.loadGraphData(wf, true, true, name, { openSource: 'file_button' });
                        }

                        var hasAppMeta = !!(wf && wf.extra && (wf.extra.linearMode || wf.extra.linearData || wf.extra.app_mode)) || name.toLowerCase().endsWith('.app');
                        if ($preferAppMode && hasAppMeta) {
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

                        // Refresh LoRA Manager node registry so newly loaded workflow nodes are immediately visible in /loras
                        setTimeout(function() {
                            try {
                                if (window.app && window.app.extensions) {
                                    var ext = window.app.extensions.find(function(e) { return e && e.name === 'LoraManager.WorkflowRegistry'; });
                                    if (ext && typeof ext.refreshRegistry === 'function') ext.refreshRegistry(true);
                                }
                            } catch (e) {}
                        }, 600);
                        return 'loaded';
                    } catch (e) {
                        return 'error:' + e.message;
                    }
                })();
            """.trimIndent()
            workspaceWebView.evaluateJavascript(js, null)
        }
    }

    fun clearAllCache() {
        mainHandler.post {
            workspaceWebView.clearCache(true)
            loraWebView.clearCache(true)
            CookieManager.getInstance().flush()
        }
    }

    suspend fun applyTriggersAndQueue(
        activeWords: List<String>,
        allWords: List<String>,
        wordMeta: Map<String, TriggerWordItemMeta>?,
        presets: List<TriggerWordPreset>?,
        batchCount: Int
    ): BatchQueueResult {
        if (!_workspaceState.value.isLoadedOnce) {
            return BatchQueueResult(ok = false, error = "工作台页面尚未加载完成，请先在「应用」页打开工作流")
        }
        val reqId = UUID.randomUUID().toString()
        val deferred = CompletableDeferred<BatchQueueResult>()
        pendingBatchQueueCalls[reqId] = deferred

        val reqIdJson = json.encodeToString(reqId)
        val activeJson = buildJsonArray { activeWords.forEach { add(JsonPrimitive(it)) } }.toString()
        val allJson = buildJsonArray { allWords.forEach { add(JsonPrimitive(it)) } }.toString()
        val metaJson = buildJsonObject {
            wordMeta?.forEach { (k, v) ->
                put(k, buildJsonObject {
                    put("category", v.category)
                    put("code", v.code)
                    put("color", v.color)
                    if (v.note.isNotBlank()) put("note", v.note)
                    if (v.previewUrl.isNotBlank()) put("preview_url", v.previewUrl)
                })
            }
        }.toString()
        val presetsJson = buildJsonArray {
            presets?.forEach { p ->
                add(buildJsonObject {
                    put("id", p.id)
                    put("name", p.name)
                    put("words", buildJsonArray { p.words.forEach { add(JsonPrimitive(it)) } })
                    if (p.previewUrl.isNotBlank()) put("preview_url", p.previewUrl)
                    if (p.note.isNotBlank()) put("note", p.note)
                })
            }
        }.toString()
        val safeBatch = batchCount.coerceIn(1, 50)

        val js = """
            (function() {
                var reqId = $reqIdJson;
                function reply(ok, updatedNodes, err) {
                    try {
                        if (window.ComfyFlowBridge && typeof window.ComfyFlowBridge.onBatchQueueResult === 'function') {
                            window.ComfyFlowBridge.onBatchQueueResult(reqId, !!ok, updatedNodes || 0, err ? String(err) : '');
                        }
                    } catch (e) {}
                }
                (async function() {
                    try {
                        if (!window.app || !window.app.graph) {
                            reply(false, 0, 'ComfyUI 工作台尚未加载完成');
                            return;
                        }
                        var activeWords = $activeJson;
                        var allWords = $allJson;
                        var wordMeta = $metaJson;
                        var presets = $presetsJson;
                        var batchCount = $safeBatch;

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
                            return String(s || '').trim().toLowerCase().replace(/\s+/g, ' ').replace(/,+\s*${'$'}/g, '');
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
                                    current = mergedOrder.map(function(w) { return makeGroupTag(w, activeSet.has(norm(w))); });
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
            })();
        """.trimIndent()

        mainHandler.post { workspaceWebView.evaluateJavascript(js, null) }

        val res = withTimeoutOrNull(15000L) { deferred.await() }
        pendingBatchQueueCalls.remove(reqId)
        return res ?: BatchQueueResult(ok = false, error = "等待工作台入队响应超时，请先在「应用」页打开工作流")
    }

    fun canGoBackWorkspace(): Boolean = workspaceWebView.canGoBack()
    fun goBackWorkspace() = workspaceWebView.goBack()

    fun canGoBackLora(): Boolean = loraWebView.canGoBack()
    fun goBackLora() = loraWebView.goBack()

    fun destroy() {
        mainHandler.post {
            (workspaceWebView.parent as? ViewGroup)?.removeView(workspaceWebView)
            (loraWebView.parent as? ViewGroup)?.removeView(loraWebView)
            cacheScript?.remove()
            cacheScript = null
            workspaceWebView.destroy()
            loraWebView.destroy()
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun createConfiguredWebView(isLoraManager: Boolean): WebView {
        return WebView(context).apply {
            setBackgroundColor(Color.parseColor("#0B0D12"))
            setLayerType(android.view.View.LAYER_TYPE_HARDWARE, null)
            layoutParams = ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT
            )

            CookieManager.getInstance().setAcceptCookie(true)
            CookieManager.getInstance().setAcceptThirdPartyCookies(this, true)

            settings.apply {
                javaScriptEnabled = true
                domStorageEnabled = true
                databaseEnabled = true
                allowFileAccess = true
                allowContentAccess = true
                mediaPlaybackRequiresUserGesture = false
                mixedContentMode = WebSettings.MIXED_CONTENT_ALWAYS_ALLOW
                useWideViewPort = true
                loadWithOverviewMode = true
                builtInZoomControls = false
                displayZoomControls = false
                setSupportZoom(false)
                javaScriptCanOpenWindowsAutomatically = true
                cacheMode = WebSettings.LOAD_DEFAULT
                // Clean modern mobile Chromium UA
                userAgentString = userAgentString.replace("; wv)", ")")
            }

            addJavascriptInterface(ComfyJsBridge(isLoraManager), "ComfyFlowBridge")

            webChromeClient = object : WebChromeClient() {
                override fun onProgressChanged(view: WebView?, newProgress: Int) {
                    val stateFlow = if (isLoraManager) _loraState else _workspaceState
                    stateFlow.value = stateFlow.value.copy(
                        progress = newProgress,
                        isLoading = newProgress < 100
                    )
                }

                override fun onShowFileChooser(
                    webView: WebView?,
                    filePathCallback: ValueCallback<Array<Uri>>,
                    fileChooserParams: FileChooserParams
                ): Boolean {
                    onRequestFileChooser(filePathCallback, fileChooserParams)
                    return true
                }
            }

            webViewClient = object : WebViewClient() {
                override fun onPageStarted(view: WebView?, url: String?, favicon: android.graphics.Bitmap?) {
                    val stateFlow = if (isLoraManager) _loraState else _workspaceState
                    stateFlow.value = stateFlow.value.copy(
                        isLoading = true,
                        currentUrl = url.orEmpty(),
                        errorMessage = null
                    )
                    if (view != null) {
                        injectHeaderShim(view)
                        if (!isLoraManager) {
                            injectWorkspaceWsObserver(view)
                        }
                    }
                }

                override fun onPageFinished(view: WebView?, url: String?) {
                    val stateFlow = if (isLoraManager) _loraState else _workspaceState
                    stateFlow.value = stateFlow.value.copy(
                        isLoading = false,
                        progress = 100,
                        currentUrl = url.orEmpty(),
                        isLoadedOnce = true
                    )
                    if (view != null) {
                        injectHeaderShim(view)
                        injectPolishCss(view, isLoraManager)
                        if (isLoraManager) {
                            injectLoraManagerBridge(view)
                            if (pendingOpenSettingsAfterLoad) {
                                pendingOpenSettingsAfterLoad = false
                                mainHandler.postDelayed({ evaluateOpenLoraSettingsJs() }, 450L)
                            }
                        } else {
                            injectWorkspaceWsObserver(view)
                            injectAppModeAutoSwitchHelper(view)
                            injectAppRenamePersistenceFix(view)
                        }
                    }
                }

                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest?): Boolean {
                    val url = request?.url?.toString() ?: return false
                    val baseUrl = currentProfile?.baseUrl?.trimEnd('/') ?: return false

                    // Intercept navigation to /loras from Workspace -> switch seamlessly to LoRA tab!
                    if (!isLoraManager && url.startsWith(baseUrl, ignoreCase = true) &&
                        (url.contains("/loras") || url.contains("/recipes") || url.contains("/checkpoints"))
                    ) {
                        onSwitchToLoraTab()
                        return true
                    }

                    // External links (Civitai, GitHub, HuggingFace) open in system browser
                    if (url.startsWith("http://") || url.startsWith("https://")) {
                        val sameOrigin = isSameOrigin(url, baseUrl)
                        if (!sameOrigin) {
                            onExternalUrl(url)
                            return true
                        }
                    }
                    return false
                }

                override fun shouldInterceptRequest(
                    view: WebView?,
                    request: WebResourceRequest?
                ): WebResourceResponse? {
                    val profile = currentProfile ?: return null
                    val customHeaders = profile.buildAuthHeaders()
                    // Only intercept same-origin GET requests when custom headers or self-signed SSL are active
                    if (customHeaders.isEmpty() && !profile.trustSelfSignedSsl) return null
                    if (request == null || !request.method.equals("GET", ignoreCase = true)) return null

                    val reqUrl = request.url?.toString() ?: return null
                    if (!isSameOrigin(reqUrl, profile.baseUrl)) return null

                    // Avoid intercepting HTML documents so WebView handles history/navigation natively
                    val accept = request.requestHeaders["Accept"].orEmpty()
                    if (request.isForMainFrame || accept.contains("text/html")) return null

                    val client = currentOkHttp ?: return null
                    return runCatching {
                        val okReqBuilder = Request.Builder().url(reqUrl).get()
                        request.requestHeaders.forEach { (k, v) ->
                            if (!k.equals("Host", true)) okReqBuilder.header(k, v)
                        }
                        customHeaders.forEach { (k, v) -> okReqBuilder.header(k, v) }
                        val cookies = CookieManager.getInstance().getCookie(reqUrl)
                        if (!cookies.isNullOrBlank()) {
                            okReqBuilder.header("Cookie", cookies)
                        }
                        val resp = client.newCall(okReqBuilder.build()).execute()
                        val contentType = resp.header("Content-Type") ?: "application/octet-stream"
                        val mime = contentType.substringBefore(';').trim()
                        val charset = contentType.substringAfter("charset=", "UTF-8").substringBefore(';').trim()
                        val stream = resp.body?.byteStream() ?: ByteArrayInputStream(ByteArray(0))
                        val respHeaders = mutableMapOf<String, String>()
                        resp.headers.forEach { (k, v) -> respHeaders[k] = v }
                        WebResourceResponse(
                            mime,
                            charset,
                            resp.code,
                            resp.message.ifBlank { "OK" },
                            respHeaders,
                            stream
                        )
                    }.getOrNull()
                }

                override fun onReceivedHttpAuthRequest(
                    view: WebView?,
                    handler: HttpAuthHandler?,
                    host: String?,
                    realm: String?
                ) {
                    val profile = currentProfile
                    if (profile != null && (profile.username.isNotBlank() || profile.password.isNotBlank())) {
                        handler?.proceed(profile.username, profile.password)
                    } else {
                        super.onReceivedHttpAuthRequest(view, handler, host, realm)
                    }
                }

                @SuppressLint("WebViewClientOnReceivedSslError")
                override fun onReceivedSslError(
                    view: WebView?,
                    handler: SslErrorHandler?,
                    error: SslError?
                ) {
                    if (currentProfile?.trustSelfSignedSsl == true) {
                        handler?.proceed()
                    } else {
                        handler?.cancel()
                        val stateFlow = if (isLoraManager) _loraState else _workspaceState
                        stateFlow.value = stateFlow.value.copy(
                            isLoading = false,
                            errorMessage = "HTTPS 证书校验失败，如使用自签名证书请在「连接」设置中开启信任自签名证书。"
                        )
                    }
                }

                override fun onReceivedError(
                    view: WebView?,
                    request: WebResourceRequest?,
                    error: WebResourceError?
                ) {
                    if (request?.isForMainFrame == true) {
                        val stateFlow = if (isLoraManager) _loraState else _workspaceState
                        val desc = error?.description?.toString().orEmpty()
                        val friendly = if (isLoraManager && desc.contains("404")) {
                            "未检测到 ComfyUI-Lora-Manager (/loras)，请确认电脑端已安装该插件并重启 ComfyUI。"
                        } else {
                            "无法加载页面：${desc.ifBlank { "请检查网络或 ComfyUI 是否正在运行" }}"
                        }
                        stateFlow.value = stateFlow.value.copy(
                            isLoading = false,
                            errorMessage = friendly
                        )
                    }
                }
            }
        }
    }

    private fun injectHeaderShim(webView: WebView) {
        val headers = currentProfile?.buildAuthHeaders().orEmpty()
        if (headers.isEmpty()) return
        val headersJson = json.encodeToString(headers)
        val js = """
            (function() {
                if (window.__comfyFlowHeadersPatched) return;
                window.__comfyFlowHeadersPatched = true;
                var extraHeaders = $headersJson;
                var origFetch = window.fetch;
                window.fetch = function(input, init) {
                    try {
                        var url = typeof input === 'string' ? input : (input && input.url ? input.url : '');
                        var sameOrigin = !url || url.startsWith('/') || url.startsWith(window.location.origin);
                        if (sameOrigin) {
                            init = Object.assign({}, init || {});
                            var h = new Headers(init.headers || (typeof input !== 'string' && input && input.headers ? input.headers : undefined));
                            Object.keys(extraHeaders).forEach(function(k) {
                                if (!h.has(k)) h.set(k, extraHeaders[k]);
                            });
                            init.headers = h;
                        }
                    } catch (e) {}
                    return origFetch.call(this, input, init);
                };
                var origOpen = XMLHttpRequest.prototype.open;
                var origSend = XMLHttpRequest.prototype.send;
                XMLHttpRequest.prototype.open = function(method, url) {
                    this.__cfUrl = url;
                    return origOpen.apply(this, arguments);
                };
                XMLHttpRequest.prototype.send = function() {
                    try {
                        var url = String(this.__cfUrl || '');
                        if (!url || url.startsWith('/') || url.startsWith(window.location.origin)) {
                            Object.keys(extraHeaders).forEach(function(k) {
                                try { this.setRequestHeader(k, extraHeaders[k]); } catch (e) {}
                            }.bind(this));
                        }
                    } catch (e) {}
                    return origSend.apply(this, arguments);
                };
            })();
        """.trimIndent()
        webView.evaluateJavascript(js, null)
    }

    private fun injectWorkspaceWsObserver(webView: WebView) {
        val js = """
            (function() {
                if (window.__cfWsObserverInstalled) return;
                window.__cfWsObserverInstalled = true;
                var OrigWS = window.WebSocket;
                if (!OrigWS) return;

                var lastQueueRemaining = 0;

                function handleWsText(raw) {
                    try {
                        var msg = JSON.parse(raw);
                        if (!msg || typeof msg.type !== 'string') return;
                        var t = msg.type;
                        var data = msg.data || {};

                        if (window.ComfyFlowBridge && typeof window.ComfyFlowBridge.onComfyWsMessage === 'function') {
                            if (t === 'status' || t === 'execution_start' || t === 'executing' || t === 'executed' || t === 'progress' ||
                                t === 'execution_success' || t === 'execution_interrupted' || t === 'execution_error') {
                                window.ComfyFlowBridge.onComfyWsMessage(t, JSON.stringify(data));
                            }
                        }

                        var sw = window.__cfAppModeAutoSwitch;
                        if (!sw || typeof sw.onTaskEvent !== 'function') return;

                        if (t === 'execution_start') {
                            sw.onTaskEvent('STARTED');
                        } else if (t === 'executing' && (data.node === null || data.node === undefined)) {
                            sw.onTaskEvent('COMPLETED');
                        } else if (t === 'execution_success') {
                            sw.onTaskEvent('COMPLETED');
                        } else if (t === 'execution_interrupted') {
                            sw.onTaskEvent('INTERRUPTED');
                        } else if (t === 'execution_error') {
                            sw.onTaskEvent('ERROR');
                        } else if (t === 'status') {
                            var rem = data && data.status && data.status.exec_info ? data.status.exec_info.queue_remaining : null;
                            if (typeof rem === 'number') {
                                if (rem > 0 && lastQueueRemaining === 0) {
                                    sw.onTaskEvent('STARTED');
                                } else if (rem === 0 && lastQueueRemaining > 0) {
                                    sw.onTaskEvent('COMPLETED');
                                }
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
                                if (typeof ev.data === 'string') {
                                    handleWsText(ev.data);
                                }
                            });
                        }
                    } catch (e) {}
                    return ws;
                };
                window.WebSocket.prototype = OrigWS.prototype;
                Object.keys(OrigWS).forEach(function(k) {
                    try { window.WebSocket[k] = OrigWS[k]; } catch (e) {}
                });
            })();
        """.trimIndent()
        webView.evaluateJavascript(js, null)
    }

    private fun injectAppModeAutoSwitchHelper(webView: WebView) {
        val enabled = appModeAutoSwitchOutputEnabled
        val js = """
            (function() {
                window.__cfAutoSwitchOutputEnabled = $enabled;
                if (window.__cfAppModeAutoSwitchInstalled) return;
                window.__cfAppModeAutoSwitchInstalled = true;

                var EDIT_LABELS = ['编辑与运行', 'edit & run', 'edit and run', 'edit', '编辑'];
                var OUTPUT_LABELS = ['输出', 'outputs', 'output', '结果', 'results'];
                var RUN_BTN_LABELS = ['运行', 'run', 'generate', 'queue', '开始生成'];
                var CANCEL_BTN_LABELS = ['取消', '中断', '停止', 'cancel', 'interrupt', 'stop'];

                function normText(el) {
                    return ((el.innerText || el.textContent || el.getAttribute('aria-label') || '') + '')
                        .replace(/\s+/g, ' ')
                        .trim()
                        .toLowerCase();
                }

                function isVisible(el) {
                    if (!el) return false;
                    var r = el.getBoundingClientRect();
                    return r.width > 8 && r.height > 8;
                }

                function findBottomTab(matchLabels) {
                    var vh = window.innerHeight || document.documentElement.clientHeight || 800;
                    var candidates = Array.from(document.querySelectorAll('button, [role="tab"], [role="button"], a, nav div, footer div'));
                    var best = null;
                    for (var i = 0; i < candidates.length; i++) {
                        var el = candidates[i];
                        if (!isVisible(el)) continue;
                        var txt = normText(el);
                        if (!txt) continue;
                        var matched = matchLabels.some(function(lbl) { return txt === lbl; });
                        if (!matched) continue;
                        var rect = el.getBoundingClientRect();
                        if (rect.top > vh * 0.50 || el.getAttribute('role') === 'tab') {
                            // Prefer the most specific clickable element
                            best = el;
                        } else if (!best) {
                            best = el;
                        }
                    }
                    return best;
                }

                function getAppModeTabs() {
                    var editTab = findBottomTab(EDIT_LABELS);
                    var outputTab = findBottomTab(OUTPUT_LABELS);
                    if (editTab && outputTab && editTab !== outputTab) {
                        return { editTab: editTab, outputTab: outputTab };
                    }
                    return null;
                }

                function triggerTabClick(el) {
                    if (!el) return false;
                    var target = (el.closest && el.closest('button, [role="tab"], [role="button"], a')) || el;
                    try { target.click(); } catch (e) {}
                    return true;
                }

                function switchTo(target) {
                    var tabs = getAppModeTabs();
                    if (!tabs) return false;
                    return triggerTabClick(target === 'output' ? tabs.outputTab : tabs.editTab);
                }

                // Listen for clicks on native App Mode "运行" and "取消/中断" buttons
                document.addEventListener('click', function(ev) {
                    try {
                        if (!window.__cfAutoSwitchOutputEnabled) return;
                        var tabs = getAppModeTabs();
                        if (!tabs) return;
                        var btn = ev.target && ev.target.closest ? ev.target.closest('button, [role="button"]') : null;
                        if (!btn) return;
                        if (btn === tabs.editTab || btn === tabs.outputTab || tabs.editTab.contains(btn) || tabs.outputTab.contains(btn)) {
                            return;
                        }
                        var txt = normText(btn);
                        if (RUN_BTN_LABELS.some(function(lbl) { return txt === lbl; })) {
                            window.__cfDidAutoJumpToOutput = true;
                            clearTimeout(window.__cfJumpTimer);
                            window.__cfJumpTimer = setTimeout(function() {
                                if (window.__cfAutoSwitchOutputEnabled) {
                                    switchTo('output');
                                }
                            }, 200);
                        } else if (CANCEL_BTN_LABELS.some(function(lbl) { return txt === lbl || txt.indexOf(lbl) === 0; })) {
                            if (window.__cfDidAutoJumpToOutput) {
                                window.__cfDidAutoJumpToOutput = false;
                                clearTimeout(window.__cfJumpTimer);
                                window.__cfJumpTimer = setTimeout(function() {
                                    if (window.__cfAutoSwitchOutputEnabled) {
                                        switchTo('edit');
                                    }
                                }, 250);
                            }
                        }
                    } catch (e) {}
                }, true);

                window.__cfAppModeAutoSwitch = {
                    onTaskEvent: function(eventName) {
                        try {
                            if (!window.__cfAutoSwitchOutputEnabled) return;
                            var tabs = getAppModeTabs();
                            if (!tabs) return;
                            if (eventName === 'STARTED') {
                                window.__cfDidAutoJumpToOutput = true;
                                clearTimeout(window.__cfJumpTimer);
                                window.__cfJumpTimer = setTimeout(function() {
                                    if (window.__cfAutoSwitchOutputEnabled) {
                                        switchTo('output');
                                    }
                                }, 140);
                            } else if (eventName === 'COMPLETED' || eventName === 'INTERRUPTED' || eventName === 'ERROR') {
                                if (window.__cfDidAutoJumpToOutput) {
                                    window.__cfDidAutoJumpToOutput = false;
                                    var delayMs = eventName === 'COMPLETED' ? 450 : 180;
                                    clearTimeout(window.__cfJumpTimer);
                                    window.__cfJumpTimer = setTimeout(function() {
                                        if (window.__cfAutoSwitchOutputEnabled) {
                                            switchTo('edit');
                                        }
                                    }, delayMs);
                                }
                            }
                        } catch (e) {}
                    }
                };
            })();
        """.trimIndent()
        webView.evaluateJavascript(js, null)
    }

    private fun injectAppRenamePersistenceFix(webView: WebView) {
        val js = """
            (function() {
                if (window.__ceAppRenameFixInstalled) return;
                function installFix() {
                    if (window.__ceAppRenameFixInstalled) return true;
                    if (!window.app || !window.app.graph) return false;
                    window.__ceAppRenameFixInstalled = true;
                    var PROP_KEY = '__ce_widget_labels';

                    function getPinia() {
                        try { var r = document.querySelector('#vue-app'); return r && r.__vue_app__ && r.__vue_app__.config && r.__vue_app__.config.globalProperties && r.__vue_app__.config.globalProperties.${'$'}pinia; } catch (e) { return null; }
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
                if (!installFix()) {
                    var cnt = 0;
                    var t = setInterval(function() {
                        cnt++;
                        if (installFix() || cnt > 30) clearInterval(t);
                    }, 500);
                }
            })();
        """.trimIndent()
        webView.evaluateJavascript(js, null)
    }

    private fun injectLoraManagerBridge(webView: WebView) {
        val js = """
            (function() {
                if (window.__comfyFlowLoraBridgeInstalled) return;
                window.__comfyFlowLoraBridgeInstalled = true;
                var origFetch = window.fetch;
                window.fetch = function(input, init) {
                    var url = typeof input === 'string' ? input : (input && input.url ? input.url : '');
                    var method = ((init && init.method) || (typeof input !== 'string' && input && input.method) || 'GET').toUpperCase();
                    var bodyStr = '';
                    try {
                        if (init && typeof init.body === 'string') bodyStr = init.body;
                    } catch (e) {}

                    return origFetch.apply(this, arguments).then(function(response) {
                        try {
                            if (response && response.ok && method === 'POST' && window.ComfyFlowBridge) {
                                if (url.indexOf('/api/lm/update-lora-code') !== -1) {
                                    var label = '已发送 LoRA 至工作流';
                                    try {
                                        var payload = JSON.parse(bodyStr || '{}');
                                        var modeText = payload.mode === 'replace' ? '（替换模式）' : '（追加模式）';
                                        label = '已发送 LoRA 至工作流 ' + modeText;
                                    } catch (e) {}
                                    window.ComfyFlowBridge.onWorkflowAction('LORA', label);
                                } else if (url.indexOf('/api/lm/update-node-widget') !== -1 || url.indexOf('/api/lm/update-widget') !== -1) {
                                    window.ComfyFlowBridge.onWorkflowAction('WIDGET', '已将参数同步至当前工作流');
                                } else if (url.indexOf('/api/lm/load-workflow') !== -1 || url.indexOf('/open-in-comfyui') !== -1) {
                                    window.ComfyFlowBridge.onWorkflowAction('WORKFLOW', '已在工作台加载该工作流');
                                } else if (url.indexOf('/api/lm/send-image') !== -1 || url.indexOf('/api/lm/send_image') !== -1) {
                                    window.ComfyFlowBridge.onWorkflowAction('IMAGE', '已将参考图发送至工作流');
                                }
                            }
                        } catch (e) {}
                        return response;
                    });
                };
            })();
        """.trimIndent()
        webView.evaluateJavascript(js, null)
    }

    private fun injectPolishCss(webView: WebView, isLora: Boolean) {
        val enabled = mobileUiPolishEnabled
        val css = if (isLora) {
            """
            html, body {
                -webkit-tap-highlight-color: transparent;
                overscroll-behavior-y: contain;
                overflow-x: hidden !important;
                max-width: 100vw !important;
            }
            .page-content, .main-content, #main-content, .content-wrapper, .container, main {
                margin-left: 0 !important;
                padding-left: 10px !important;
                padding-right: 10px !important;
                width: 100% !important;
                max-width: 100vw !important;
                box-sizing: border-box !important;
            }
            .controls, .controls-bar, .filter-bar, .action-bar, .toolbar, .breadcrumb-bar {
                display: flex !important;
                flex-wrap: wrap !important;
                gap: 6px !important;
                width: 100% !important;
                max-width: 100% !important;
                box-sizing: border-box !important;
            }
            .folder-sidebar {
                position: fixed !important;
                top: 56px !important;
                left: 0 !important;
                width: min(82vw, 290px) !important;
                max-width: 82vw !important;
                z-index: 1200 !important;
            }
            .card-grid, .models-grid, .lora-grid, #loraGrid, #checkpointGrid, #embeddingGrid, #recipeGrid {
                grid-template-columns: repeat(2, minmax(0, 1fr)) !important;
                gap: 10px !important;
                width: 100% !important;
                box-sizing: border-box !important;
            }
            .alphabet-bar, .letter-filter-bar {
                display: none !important;
            }
            /* Mobile responsive layout for ComfyUI-Lora-Manager Settings Modal */
            #settingsModal .modal-content, .settings-modal {
                width: 100vw !important;
                max-width: 100vw !important;
                height: 100% !important;
                max-height: 100% !important;
                margin: 0 !important;
                border-radius: 0 !important;
                box-sizing: border-box !important;
            }
            .settings-modal .modal-body {
                flex-direction: column !important;
            }
            .settings-nav {
                width: 100% !important;
                max-width: 100% !important;
                border-right: none !important;
                border-bottom: 1px solid var(--lora-border, rgba(255,255,255,0.1)) !important;
                padding: 6px 8px !important;
                overflow-x: auto !important;
                overflow-y: hidden !important;
                flex-shrink: 0 !important;
            }
            .settings-nav-list, .settings-nav-group {
                display: flex !important;
                flex-direction: row !important;
                flex-wrap: nowrap !important;
                gap: 6px !important;
                margin-bottom: 0 !important;
            }
            .settings-nav-item {
                width: auto !important;
                white-space: nowrap !important;
                padding: 7px 12px !important;
                margin-bottom: 0 !important;
                font-size: 13px !important;
            }
            .settings-header {
                flex-wrap: wrap !important;
                padding-left: 12px !important;
                padding-right: 44px !important;
            }
            .settings-header .settings-search-wrapper {
                width: 100% !important;
                margin-left: 0 !important;
                margin-top: 6px !important;
            }
            .settings-content {
                padding: 12px !important;
                width: 100% !important;
                box-sizing: border-box !important;
            }
            .settings-content .setting-item,
            .settings-content .setting-row {
                flex-wrap: wrap !important;
                gap: 8px !important;
            }
            /* Fix mobile layout for ZML 标签化提示词 (zml-image) plugin popup */
            .cf-zml-modal {
                width: 96vw !important;
                max-width: 96vw !important;
                max-height: 90vh !important;
                overflow-y: auto !important;
                overflow-x: hidden !important;
                padding: 12px !important;
                box-sizing: border-box !important;
            }
            .cf-zml-modal button {
                white-space: nowrap !important;
                writing-mode: horizontal-tb !important;
                height: auto !important;
                min-height: 30px !important;
                padding: 5px 10px !important;
                line-height: 1.25 !important;
                flex-shrink: 0 !important;
            }
            .cf-zml-modal .cf-zml-wrap {
                display: flex !important;
                flex-wrap: wrap !important;
                gap: 6px !important;
                align-items: center !important;
                width: 100% !important;
                max-width: 100% !important;
                box-sizing: border-box !important;
            }
            .cf-zml-modal .cf-zml-title {
                white-space: nowrap !important;
                font-size: 16px !important;
                flex: 1 0 100% !important;
                margin-bottom: 4px !important;
            }
            .cf-zml-modal .cf-zml-unstick {
                position: static !important;
                inset: auto !important;
                transform: none !important;
                margin-top: 6px !important;
                flex-wrap: wrap !important;
                gap: 6px !important;
                width: 100% !important;
                box-sizing: border-box !important;
            }
            .cf-zml-modal input[type="text"],
            .cf-zml-modal input[type="search"] {
                min-width: 120px !important;
                max-width: 100% !important;
                box-sizing: border-box !important;
            }
            ::-webkit-scrollbar { width: 4px; height: 4px; }
            ::-webkit-scrollbar-thumb { background: rgba(124, 108, 255, 0.35); border-radius: 4px; }
            """.trimIndent()
        } else {
            """
            html, body {
                -webkit-tap-highlight-color: transparent;
                overscroll-behavior: contain;
                overflow-x: hidden !important;
                touch-action: manipulation !important;
            }
            button, input, textarea, select, label, [role="button"], [role="switch"] {
                touch-action: manipulation !important;
            }
            /* Compact mobile-friendly layout for ComfyUI top toolbars & floating extension bars */
            .side-tool-bar-container, nav.side-tool-bar-container {
                width: 40px !important;
                min-width: 40px !important;
            }
            .side-tool-bar-container button, nav.side-tool-bar-container button {
                width: 34px !important;
                height: 34px !important;
                padding: 4px !important;
            }
            .actionbar-container,
            .comfyui-menu,
            .comfyui-menu-right,
            .p-menubar,
            [data-testid="actionbar"],
            .comfyui-floating-menu {
                overflow-x: auto !important;
                overflow-y: hidden !important;
                -webkit-overflow-scrolling: touch !important;
                scrollbar-width: none !important;
                box-sizing: border-box !important;
            }
            .actionbar-container::-webkit-scrollbar,
            .comfyui-menu::-webkit-scrollbar,
            .workflow-tabs-container::-webkit-scrollbar {
                display: none !important;
            }
            .actionbar-container button,
            .comfyui-menu button {
                flex-shrink: 0 !important;
            }
            .sidebar-content-container,
            .p-drawer,
            .p-dialog {
                max-width: 92vw !important;
                box-sizing: border-box !important;
            }
            .graph-canvas-panel,
            .canvas-controls {
                max-width: calc(100vw - 52px) !important;
                transform-origin: bottom left !important;
            }
            /* Stack ComfyUI App Mode (Linear Mode) cleanly on portrait mobile screens */
            @media (max-width: 720px) {
                [class*="linear-mode"], [class*="app-mode-container"], [data-testid="app-mode"] {
                    flex-direction: column !important;
                    width: 100% !important;
                    max-width: 100vw !important;
                }
                [class*="linear-mode"] > *, [class*="app-mode-container"] > * {
                    width: 100% !important;
                    max-width: 100% !important;
                }
            }
            /* Fix mobile layout for ZML 标签化提示词 (zml-image) plugin popup */
            .cf-zml-modal {
                width: 96vw !important;
                max-width: 96vw !important;
                max-height: 90vh !important;
                overflow-y: auto !important;
                overflow-x: hidden !important;
                padding: 12px !important;
                box-sizing: border-box !important;
            }
            .cf-zml-modal button {
                white-space: nowrap !important;
                writing-mode: horizontal-tb !important;
                height: auto !important;
                min-height: 30px !important;
                padding: 5px 10px !important;
                line-height: 1.25 !important;
                flex-shrink: 0 !important;
            }
            .cf-zml-modal .cf-zml-wrap {
                display: flex !important;
                flex-wrap: wrap !important;
                gap: 6px !important;
                align-items: center !important;
                width: 100% !important;
                max-width: 100% !important;
                box-sizing: border-box !important;
            }
            .cf-zml-modal .cf-zml-title {
                white-space: nowrap !important;
                font-size: 16px !important;
                flex: 1 0 100% !important;
                margin-bottom: 4px !important;
            }
            .cf-zml-modal .cf-zml-unstick {
                position: static !important;
                inset: auto !important;
                transform: none !important;
                margin-top: 6px !important;
                flex-wrap: wrap !important;
                gap: 6px !important;
                width: 100% !important;
                box-sizing: border-box !important;
            }
            .cf-zml-modal input[type="text"],
            .cf-zml-modal input[type="search"] {
                min-width: 120px !important;
                max-width: 100% !important;
                box-sizing: border-box !important;
            }
            ::-webkit-scrollbar { width: 4px; height: 4px; }
            ::-webkit-scrollbar-thumb { background: rgba(124, 108, 255, 0.35); border-radius: 4px; }
            """.trimIndent()
        }
        val safeCss = json.encodeToString(css)
        val compactScale = workspaceCompactScaleEnabled
        mainHandler.post {
            val js = """
                (function() {
                    var existing = document.getElementById('comfyflow-mobile-polish');
                    if (!$enabled) {
                        if (existing) existing.remove();
                        return;
                    }
                    if (!existing) {
                        existing = document.createElement('style');
                        existing.id = 'comfyflow-mobile-polish';
                        document.head.appendChild(existing);
                    }
                    existing.textContent = $safeCss;
                    if ($isLora) {
                        try {
                            var vp = document.querySelector('meta[name="viewport"]');
                            if (vp) vp.setAttribute('content', 'width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no');
                            if (!window.__comfyFlowSidebarCollapsed) {
                                window.__comfyFlowSidebarCollapsed = true;
                                var collapseMobileSidebar = function() {
                                    var sb = document.querySelector('.folder-sidebar');
                                    if (sb && sb.classList.contains('visible')) {
                                        sb.classList.remove('visible');
                                    }
                                    var pc = document.querySelector('.page-content');
                                    if (pc) pc.style.marginLeft = '0px';
                                };
                                collapseMobileSidebar();
                                setTimeout(collapseMobileSidebar, 400);
                                setTimeout(collapseMobileSidebar, 1200);
                            }
                        } catch (e) {}
                    } else {
                        try {
                            var vp = document.querySelector('meta[name="viewport"]');
                            if (!vp) {
                                vp = document.createElement('meta');
                                vp.name = 'viewport';
                                document.head.appendChild(vp);
                            }
                            if ($compactScale) {
                                vp.setAttribute('content', 'width=device-width, initial-scale=0.78, minimum-scale=0.78, maximum-scale=0.78, user-scalable=no');
                            } else {
                                vp.setAttribute('content', 'width=device-width, initial-scale=1.0, minimum-scale=1.0, maximum-scale=1.0, user-scalable=no');
                            }
                            if (!window.__cfDisableDoubleTapZoom) {
                                window.__cfDisableDoubleTapZoom = true;
                                var lastTouchEnd = 0;
                                document.addEventListener('touchend', function(ev) {
                                    var now = Date.now();
                                    if (now - lastTouchEnd <= 320) {
                                        var tag = ev.target && ev.target.tagName ? ev.target.tagName.toUpperCase() : '';
                                        // Prevent browser double-tap zoom while allowing normal clicks on inputs/canvas
                                        if (tag !== 'INPUT' && tag !== 'TEXTAREA' && tag !== 'SELECT' && tag !== 'CANVAS') {
                                            ev.preventDefault();
                                        }
                                    }
                                    lastTouchEnd = now;
                                }, { passive: false });
                            }

                            // Dynamic collision resolver: prevents right ActionBar (with L LoRA button)
                            // from ever overlapping the top-left Workflow/App Mode switcher pill!
                            if (!window.__comfyFlowToolbarFixInstalled) {
                                window.__comfyFlowToolbarFixInstalled = true;
                                var fixOverlap = function() {
                                    try {
                                        var loraGroup = document.querySelector('.lora-manager-top-menu-group');
                                        // Hook L button click to jump straight to our native ComfyFlow LoRA tab
                                        if (loraGroup && !loraGroup.__cfHooked) {
                                            loraGroup.__cfHooked = true;
                                            loraGroup.addEventListener('click', function(ev) {
                                                if (window.ComfyFlowBridge && typeof window.ComfyFlowBridge.switchToLora === 'function') {
                                                    ev.preventDefault();
                                                    ev.stopPropagation();
                                                    window.ComfyFlowBridge.switchToLora();
                                                }
                                            }, true);
                                        }

                                        // Locate the floating right action bar container
                                        var actionBar = document.querySelector('.actionbar-container, [data-testid="actionbar"], .p-panel.actionbar')
                                            || (loraGroup ? loraGroup.closest('.p-panel, .comfyui-menu, .comfyui-menu-right, [class*="actionbar"], [class*="ActionBar"]') : null);
                                        if (!actionBar) return;

                                        // Ensure horizontal scrolling inside actionBar
                                        actionBar.style.setProperty('overflow-x', 'auto', 'important');
                                        actionBar.style.setProperty('overflow-y', 'hidden', 'important');
                                        actionBar.style.setProperty('-webkit-overflow-scrolling', 'touch', 'important');

                                        var abRect = actionBar.getBoundingClientRect();
                                        if (abRect.width === 0 || abRect.height === 0) return;
                                        var currentDrop = parseFloat(actionBar.style.marginTop) || 0;
                                        var naturalTop = abRect.top - currentDrop;
                                        var naturalBottom = abRect.bottom - currentDrop;

                                        // Detect any top-left floating pill/button (such as App/Graph Mode switcher)
                                        // positioned in the same vertical band as the actionBar's natural position
                                        var sidebarRight = 44;
                                        var sidebar = document.querySelector('.side-tool-bar-container, nav.side-tool-bar-container');
                                        if (sidebar) {
                                            var sbRect = sidebar.getBoundingClientRect();
                                            if (sbRect.right > 0 && sbRect.right < 120) sidebarRight = Math.ceil(sbRect.right);
                                        }

                                        var leftObstacleRight = sidebarRight;
                                        var leftObstacleBottom = naturalTop;
                                        var foundObstacle = false;

                                        var candidates = document.querySelectorAll(
                                            'button, [role="button"], [class*="mode" i], [data-testid*="mode" i], [class*="switcher" i]'
                                        );
                                        for (var i = 0; i < candidates.length; i++) {
                                            var el = candidates[i];
                                            if (actionBar.contains(el) || el.contains(actionBar)) continue;
                                            if (sidebar && sidebar.contains(el)) continue;
                                            var r = el.getBoundingClientRect();
                                            if (r.width < 20 || r.height < 18 || r.width > 240 || r.height > 72) continue;
                                            var inTopLeft = r.left >= sidebarRight - 6 && r.left < sidebarRight + 130 && r.top >= 24 && r.top <= 160;
                                            var verticallyOverlaps = !(r.bottom <= naturalTop - 4 || r.top >= naturalBottom + 4);
                                            if (inTopLeft && verticallyOverlaps) {
                                                if (r.right > leftObstacleRight) leftObstacleRight = Math.ceil(r.right);
                                                if (r.bottom > leftObstacleBottom) leftObstacleBottom = Math.ceil(r.bottom);
                                                foundObstacle = true;
                                            }
                                        }

                                        var vw = window.innerWidth || document.documentElement.clientWidth || 400;
                                        if (foundObstacle) {
                                            var availWidth = vw - leftObstacleRight - 14;
                                            if (availWidth >= 210) {
                                                actionBar.style.setProperty('max-width', availWidth + 'px', 'important');
                                                actionBar.style.setProperty('margin-top', '0px', 'important');
                                                actionBar.style.setProperty('right', '6px', 'important');
                                                actionBar.style.setProperty('left', 'auto', 'important');
                                            } else {
                                                var dropPx = Math.max(44, (leftObstacleBottom - naturalTop) + 8);
                                                actionBar.style.setProperty('margin-top', dropPx + 'px', 'important');
                                                actionBar.style.setProperty('max-width', (vw - sidebarRight - 14) + 'px', 'important');
                                            }
                                        } else {
                                            actionBar.style.setProperty('margin-top', '0px', 'important');
                                            actionBar.style.setProperty('max-width', (vw - sidebarRight - 14) + 'px', 'important');
                                        }
                                    } catch (e) {}
                                };

                                fixOverlap();
                                setTimeout(fixOverlap, 500);
                                setTimeout(fixOverlap, 1500);
                                setTimeout(fixOverlap, 3200);
                                window.addEventListener('resize', fixOverlap);
                                var bodyObs = new MutationObserver(function() {
                                    clearTimeout(window.__cfOverlapTimer);
                                    window.__cfOverlapTimer = setTimeout(function() {
                                        fixOverlap();
                                        fixZmlPromptModal();
                                    }, 180);
                                });
                                bodyObs.observe(document.body, { childList: true, subtree: true });

                                function fixZmlPromptModal() {
                                    try {
                                        // Find ZML 标签化提示词 modal by its header text
                                        var allEls = document.querySelectorAll('div, section, dialog');
                                        for (var i = 0; i < allEls.length; i++) {
                                            var el = allEls[i];
                                            if (el.classList.contains('cf-zml-modal')) continue;
                                            var st = getComputedStyle(el);
                                            if (st.position !== 'fixed' && st.position !== 'absolute') continue;
                                            var r = el.getBoundingClientRect();
                                            if (r.width < 220 || r.height < 220) continue;
                                            var txt = (el.innerText || '').slice(0, 120);
                                            if (txt.indexOf('标签化提示词') === -1 && txt.indexOf('ZML') === -1) continue;
                                            // Avoid tagging full-screen transparent backdrop; tag the inner dialog box
                                            var innerDialog = Array.from(el.children).find(function(ch) {
                                                var cr = ch.getBoundingClientRect();
                                                return cr.width > 200 && cr.height > 200 && ((ch.innerText || '').indexOf('标签化提示词') !== -1);
                                            });
                                            var modal = innerDialog || el;
                                            if (modal.classList.contains('cf-zml-modal')) continue;
                                            modal.classList.add('cf-zml-modal');

                                            // Fix flex rows inside ZML modal so buttons never squash vertically or overflow right edge
                                            var children = modal.querySelectorAll('div, header, section');
                                            for (var j = 0; j < children.length; j++) {
                                                var ch = children[j];
                                                var cs = getComputedStyle(ch);
                                                if (cs.display === 'flex' || cs.display === 'inline-flex') {
                                                    if (ch.querySelectorAll('button, input').length >= 2) {
                                                        ch.classList.add('cf-zml-wrap');
                                                    }
                                                }
                                                if ((cs.position === 'absolute') && (ch.innerText || '').indexOf('标签大小') !== -1) {
                                                    ch.classList.add('cf-zml-unstick');
                                                }
                                            }
                                            // Keep ZML title horizontal on its own clean row
                                            var headings = modal.querySelectorAll('h1, h2, h3, h4, span, div');
                                            for (var k = 0; k < headings.length; k++) {
                                                var h = headings[k];
                                                if (h.children.length === 0 && (h.textContent || '').indexOf('标签化提示词') !== -1) {
                                                    h.classList.add('cf-zml-title');
                                                    break;
                                                }
                                            }
                                        }
                                    } catch (e) {}
                                }
                                fixZmlPromptModal();
                            }
                        } catch (e) {}
                    }
                })();
            """.trimIndent()
            webView.evaluateJavascript(js, null)
        }
    }

    private fun isSameOrigin(targetUrl: String, baseUrl: String): Boolean {
        val targetUri = Uri.parse(targetUrl)
        val baseUri = Uri.parse(baseUrl)
        return targetUri.scheme.equals(baseUri.scheme, ignoreCase = true) &&
            targetUri.host.equals(baseUri.host, ignoreCase = true) &&
            effectivePort(targetUri) == effectivePort(baseUri)
    }

    private fun effectivePort(uri: Uri): Int {
        if (uri.port != -1) return uri.port
        return if (uri.scheme.equals("https", ignoreCase = true)) 443 else 80
    }

    private inner class ComfyJsBridge(private val isLoraManager: Boolean) {
        @JavascriptInterface
        fun onWorkflowAction(type: String, summary: String) {
            val actionType = runCatching { BridgeActionType.valueOf(type) }.getOrDefault(BridgeActionType.LORA)
            mainHandler.post {
                onBridgeEvent(LoraBridgeEvent(actionType = actionType, summary = summary))
            }
        }

        @JavascriptInterface
        fun switchToWorkspace() {
            mainHandler.post { onSwitchToWorkspaceTab() }
        }

        @JavascriptInterface
        fun switchToLora() {
            mainHandler.post { onSwitchToLoraTab() }
        }

        @JavascriptInterface
        fun notifyLoraSettingsClosed() {
            mainHandler.post { onLoraSettingsClosed() }
        }

        @JavascriptInterface
        fun onComfyWsMessage(type: String, payloadJson: String) {
            mainHandler.post { onWorkspaceWsEvent(type, payloadJson) }
        }

        @JavascriptInterface
        fun onBatchQueueResult(reqId: String, ok: Boolean, updatedNodes: Int, error: String) {
            pendingBatchQueueCalls.remove(reqId)?.complete(
                BatchQueueResult(ok = ok, updatedNodes = updatedNodes, error = error)
            )
        }
    }
}
