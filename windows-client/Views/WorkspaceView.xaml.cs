using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ComfyEverywhere.Helpers;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using Microsoft.Web.WebView2.Core;

namespace ComfyEverywhere.Views;

public partial class WorkspaceView : UserControl
{
    private ServerProfile? _profile;
    private bool _initialized;
    private bool _isWorkspaceVisible = true;
    private bool _overlayBlockingWebView;
    private bool _pendingReloadWhenVisible;
    private bool _autoSwitchOutputEnabled = true;
    private PerformanceMode _perfMode = PerformanceMode.Balanced;
    private bool _showFpsHud;
    private bool _hideDomOnPan = true;
    private string? _initScriptId;
    private string _originPrefix = "";
    private string? _activeResourceFilter;
    private Dictionary<string, string> _cachedHeaders = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<(bool Ok, int UpdatedNodes, string Error)>> _pendingQueueCalls = new();

    private readonly ConcurrentDictionary<string, TaskCompletionSource<CacheReport>> _cacheCalls = new();

    public record GeneratedImageRef(string Filename, string Subfolder, string Type);

    public event Action? SwitchToLoraRequested;
    public event Action? OpenSettingsRequested;
    public event Action<bool>? ConnectionStateChanged;
    public event Action<string, int>? WsTaskEventReceived;
    public event Action<string, List<GeneratedImageRef>>? WsGeneratedImagesReceived;
    public event Action<string>? WsPromptIdReceived;
    public event Action<string>? OpenUrlRequested;

    public WorkspaceView()
    {
        InitializeComponent();
    }

    public async Task EnsureInitializedAsync()
    {
        if (_initialized) return;

        // Shared GPU-accelerated Chromium environment
        var env = await WebViewEnvironmentProvider.GetSharedAsync();
        await WebView.EnsureCoreWebView2Async(env);
        var core = WebView.CoreWebView2;

        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = true;

        core.ServerCertificateErrorDetected += (_, e) =>
        {
            if (_profile?.TrustSelfSignedSsl == true)
            {
                e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
            }
        };

        core.NewWindowRequested += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Uri) &&
                (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                e.Handled = true;
                var targetUrl = e.Uri;
                Dispatcher.BeginInvoke(() => OpenUrlRequested?.Invoke(targetUrl));
            }
        };

        // Note: filter is ONLY registered dynamically when profile actually uses auth/custom headers!
        // Avoids synchronous IPC marshaling on every network resource during normal LAN/local usage.
        core.WebResourceRequested += (_, e) =>
        {
            if (_cachedHeaders.Count == 0 || string.IsNullOrEmpty(_originPrefix)) return;
            if (!e.Request.Uri.StartsWith(_originPrefix, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var kv in _cachedHeaders)
            {
                if (!e.Request.Headers.Contains(kv.Key))
                    e.Request.Headers.SetHeader(kv.Key, kv.Value);
            }
        };

        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                var raw = e.TryGetWebMessageAsString();
                if (string.IsNullOrWhiteSpace(raw)) return;
                using var doc = JsonDocument.Parse(raw);
                var type = ComfyApiService.GetString(doc.RootElement, "type");
                if (type == "ce-faststart")
                {
                    var id = ComfyApiService.GetString(doc.RootElement, "id") ?? "";
                    if (_cacheCalls.TryGetValue(id, out var pending))
                        pending.TrySetResult(CacheReport.Parse(doc.RootElement));
                }
                else if (type == "switch_to_lora")
                {
                    Dispatcher.BeginInvoke(() => SwitchToLoraRequested?.Invoke());
                }
                else if (type == "ws_task_event")
                {
                    var evName = ComfyApiService.GetString(doc.RootElement, "event") ?? "";
                    var qRem = doc.RootElement.TryGetProperty("queueRemaining", out JsonElement _)
                        ? (int)ComfyApiService.GetLong(doc.RootElement, "queueRemaining")
                        : -1;
                    var promptId = ComfyApiService.GetString(doc.RootElement, "promptId") ?? "";
                    if (!string.IsNullOrEmpty(promptId))
                        WsPromptIdReceived?.Invoke(promptId);

                    if (evName == "EXECUTED" &&
                        doc.RootElement.TryGetProperty("images", out var imgsEl) &&
                        imgsEl.ValueKind == JsonValueKind.Array)
                    {
                        var list = new List<GeneratedImageRef>();
                        foreach (var im in imgsEl.EnumerateArray())
                        {
                            if (im.ValueKind != JsonValueKind.Object) continue;
                            var fn = ComfyApiService.GetString(im, "filename") ?? "";
                            if (string.IsNullOrWhiteSpace(fn)) continue;
                            list.Add(new GeneratedImageRef(
                                fn,
                                ComfyApiService.GetString(im, "subfolder") ?? "",
                                ComfyApiService.GetString(im, "type") ?? "output"));
                        }
                        if (list.Count > 0)
                            WsGeneratedImagesReceived?.Invoke(promptId, list);
                    }
                    else
                    {
                        WsTaskEventReceived?.Invoke(evName, qRem);
                    }
                }
                else if (type == "batch_queue_result")
                {
                    var reqId = ComfyApiService.GetString(doc.RootElement, "reqId") ?? "";
                    if (!string.IsNullOrEmpty(reqId) && _pendingQueueCalls.TryRemove(reqId, out var tcs))
                    {
                        var ok = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                        var updated = (int)ComfyApiService.GetLong(doc.RootElement, "updatedNodes");
                        var err = ComfyApiService.GetString(doc.RootElement, "error") ?? "";
                        tcs.TrySetResult((ok, updated, err));
                    }
                }
            }
            catch { }
        };

        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.BeginInvoke(() => ErrorOverlay.Visibility = Visibility.Collapsed);
            }
        };

        core.NavigationCompleted += (_, e) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                if (e.IsSuccess)
                {
                    ErrorOverlay.Visibility = Visibility.Collapsed;
                    ConnectionStateChanged?.Invoke(true);
                }
                else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    ConnectionStateChanged?.Invoke(false);
                    ErrorDetailText.Text = $"页面加载失败 ({e.WebErrorStatus})。\n请确认 ComfyUI 服务已启动、URL 可访问，如为自签名 HTTPS 请在设置中开启「信任自签名证书」。";
                    ErrorOverlay.Visibility = Visibility.Visible;
                }
            });
        };

        _initialized = true;
        UpdateNativeWebViewVisibility();
    }

    private void UpdateNativeWebViewVisibility()
    {
        // Guarantee the native Win32 Chrome_WidgetWin_0 child HWND is hidden (SW_HIDE) whenever
        // another tab or a top-level modal overlay is open, preventing HWND airspace click interception.
        var shouldShow = _isWorkspaceVisible && !_overlayBlockingWebView;
        WebView.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetOverlayBlockingWebView(bool blocked)
    {
        _overlayBlockingWebView = blocked;
        UpdateNativeWebViewVisibility();
    }

    private void UpdateResourceFilter()
    {
        if (!_initialized || WebView.CoreWebView2 == null) return;
        var core = WebView.CoreWebView2;

        if (_activeResourceFilter != null)
        {
            try { core.RemoveWebResourceRequestedFilter(_activeResourceFilter, CoreWebView2WebResourceContext.All); } catch { }
            _activeResourceFilter = null;
        }

        if (_cachedHeaders.Count > 0 && !string.IsNullOrEmpty(_originPrefix))
        {
            var filter = $"{_originPrefix}/*";
            core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All);
            _activeResourceFilter = filter;
        }
    }

    public async Task BindProfileAsync(
        ServerProfile profile,
        bool autoSwitchOutput,
        PerformanceMode perfMode,
        bool showFpsHud,
        bool hideDomOnPan,
        bool forceReload = false)
    {
        await EnsureInitializedAsync();
        var cleanUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        if (string.IsNullOrWhiteSpace(cleanUrl)) return;

        bool same = _profile != null &&
                    _profile.Id == profile.Id &&
                    string.Equals(_profile.BaseUrl, cleanUrl, StringComparison.OrdinalIgnoreCase) &&
                    _profile.TrustSelfSignedSsl == profile.TrustSelfSignedSsl &&
                    !forceReload;

        _profile = profile.Clone();
        _profile.BaseUrl = cleanUrl;
        _cachedHeaders = _profile.BuildAuthHeaders();
        _autoSwitchOutputEnabled = autoSwitchOutput;
        _perfMode = perfMode;
        _showFpsHud = showFpsHud;
        _hideDomOnPan = hideDomOnPan;

        if (Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri))
            _originPrefix = uri.GetLeftPart(UriPartial.Authority);

        UpdateResourceFilter();

        if (_initScriptId != null)
        {
            WebView.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(_initScriptId);
            _initScriptId = null;
        }
        var script = WebViewScripts.BuildWorkspaceInitScript(
            _cachedHeaders, _autoSwitchOutputEnabled, _perfMode, _showFpsHud, _hideDomOnPan);
        _initScriptId = await WebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(script);

        if (same && WebView.Source != null)
        {
            await SetAutoSwitchOutputAsync(autoSwitchOutput);
            await ApplyPerformanceSettingsAsync(perfMode, showFpsHud, hideDomOnPan);
            return;
        }

        LoadingUrlText.Text = cleanUrl;
        LoadingOverlay.Visibility = Visibility.Visible;
        ErrorOverlay.Visibility = Visibility.Collapsed;
        WebView.CoreWebView2.Navigate(cleanUrl);
    }

    public async Task ApplyPerformanceSettingsAsync(PerformanceMode mode, bool showFpsHud, bool hideDomOnPan)
    {
        _perfMode = mode;
        _showFpsHud = showFpsHud;
        _hideDomOnPan = hideDomOnPan;
        if (!_initialized || WebView.CoreWebView2 == null) return;
        try
        {
            // Keep document-created init script updated for future reloads too
            if (_initScriptId != null)
            {
                WebView.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(_initScriptId);
                _initScriptId = null;
            }
            var initJs = WebViewScripts.BuildWorkspaceInitScript(
                _cachedHeaders, _autoSwitchOutputEnabled, _perfMode, _showFpsHud, _hideDomOnPan);
            _initScriptId = await WebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(initJs);

            // Apply immediately to live graph without reloading!
            var liveJs = WebViewScripts.BuildApplyPerfModeScript(mode, showFpsHud, hideDomOnPan);
            await WebView.CoreWebView2.ExecuteScriptAsync(liveJs);
        }
        catch { }
    }

    public async Task SetWorkspaceTabVisibleAsync(bool visible)
    {
        _isWorkspaceVisible = visible;
        UpdateNativeWebViewVisibility();

        if (!_initialized || WebView.CoreWebView2 == null) return;
        try
        {
            if (visible && _pendingReloadWhenVisible)
            {
                _pendingReloadWhenVisible = false;
                ReloadWorkspace(forceEvenIfHidden: true);
            }
            await WebView.CoreWebView2.ExecuteScriptAsync(WebViewScripts.BuildSetTabHiddenScript(!visible));
        }
        catch { }
    }

    public async Task SetAutoSwitchOutputAsync(bool enabled)
    {
        _autoSwitchOutputEnabled = enabled;
        if (!_initialized || WebView.CoreWebView2 == null) return;
        try
        {
            await WebView.CoreWebView2.ExecuteScriptAsync($"window.__cfAutoSwitchOutputEnabled = {(enabled ? "true" : "false")};");
        }
        catch { }
    }

    public void ReloadWorkspace(bool forceEvenIfHidden = false)
    {
        if (!_initialized || WebView.CoreWebView2 == null) return;
        if (!forceEvenIfHidden && !_isWorkspaceVisible)
        {
            // Defer reloading hidden WebView2 until the user switches back to Workspace:
            // prevents hidden Chromium/LiteGraph reloads from hijacking focus, HWND airspace, or GPU during backend boot.
            _pendingReloadWhenVisible = true;
            return;
        }
        _pendingReloadWhenVisible = false;
        ErrorOverlay.Visibility = Visibility.Collapsed;
        if (_profile != null && (WebView.Source == null || !WebView.Source.AbsoluteUri.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
        {
            LoadingUrlText.Text = _profile.BaseUrl;
            LoadingOverlay.Visibility = Visibility.Visible;
            WebView.CoreWebView2.Navigate(_profile.BaseUrl);
        }
        else
        {
            WebView.CoreWebView2.Reload();
        }
    }

    public async Task<CacheReport> FastStartAsync(string action)
    {
        if (!_initialized || WebView.CoreWebView2 == null || WebView.Source is not { IsLoopback: true } source ||
            !string.Equals(source.GetLeftPart(UriPartial.Authority), _originPrefix, StringComparison.OrdinalIgnoreCase))
            return new("请先连接本机 ComfyUI。远程服务器仅支持托盘恢复。");
        var id = Guid.NewGuid().ToString("N");
        var pending = new TaskCompletionSource<CacheReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _cacheCalls[id] = pending;
        try
        {
            var script = $$"""
                (() => {
                    if (typeof window.ceFastStart !== 'function') return false;
                    const reply = result => window.chrome.webview.postMessage(JSON.stringify({
                        type: "ce-faststart", id: "{{id}}", result
                    }));
                    window.ceFastStart({{JsonSerializer.Serialize(action)}})
                        .then(reply, err => reply({error: String(err)}));
                    return true;
                })()
                """;
            if (await WebView.CoreWebView2.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(8)) != "true")
                return new("未连接插件。请确认已安装并重启 ComfyUI，再按 F5 加载工作台。");
            return await pending.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
        catch (TimeoutException) { return new("等待响应超时，请稍后检查缓存状态。"); }
        catch (Exception) { return new("工作台暂不可用，请检查本机连接后重试。"); }
        finally { _cacheCalls.TryRemove(id, out _); }
    }

    public async Task ToggleAppModeAsync()
    {
        if (!_initialized || WebView.CoreWebView2 == null) return;
        try { await WebView.CoreWebView2.ExecuteScriptAsync(WebViewScripts.ToggleAppModeScript); } catch { }
    }

    public async Task RefreshLoraRegistryAsync()
    {
        if (!_initialized || WebView.CoreWebView2 == null) return;
        try { await WebView.CoreWebView2.ExecuteScriptAsync(WebViewScripts.RefreshLoraRegistryScript); } catch { }
    }

    public async Task LoadWorkflowAsync(string workflowJson, string workflowName, bool preferAppMode)
    {
        if (!_initialized || WebView.CoreWebView2 == null) return;
        try
        {
            var js = WebViewScripts.BuildLoadWorkflowScript(workflowJson, workflowName, preferAppMode);
            await WebView.CoreWebView2.ExecuteScriptAsync(js);
        }
        catch { }
    }

    public async Task<(bool Ok, int UpdatedNodes, string Error)> ApplyTriggersAndQueueAsync(
        List<string> activeWords,
        List<string> allWords,
        Dictionary<string, TriggerWordItemMeta>? wordMeta,
        List<TriggerWordPreset>? presets,
        int batchCount)
    {
        if (!_initialized || WebView.CoreWebView2 == null)
            return (false, 0, "工作台 WebView2 尚未初始化，请先打开工作台加载 ComfyUI");

        var reqId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<(bool Ok, int UpdatedNodes, string Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingQueueCalls[reqId] = tcs;

        try
        {
            var js = WebViewScripts.BuildApplyTriggersAndQueueScript(reqId, activeWords, allWords, wordMeta, presets, batchCount);
            await WebView.CoreWebView2.ExecuteScriptAsync(js);

            var timeoutTask = Task.Delay(15000);
            var completed = await Task.WhenAny(tcs.Task, timeoutTask);
            if (completed == tcs.Task)
                return await tcs.Task;

            _pendingQueueCalls.TryRemove(reqId, out _);
            return (false, 0, "等待工作台入队响应超时，请确认工作台已正常打开 ComfyUI");
        }
        catch (Exception ex)
        {
            _pendingQueueCalls.TryRemove(reqId, out _);
            return (false, 0, ex.Message);
        }
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => ReloadWorkspace();
    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
}
