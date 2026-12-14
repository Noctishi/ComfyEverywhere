using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ComfyEverywhere.Helpers;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using ComfyEverywhere.Views;

namespace ComfyEverywhere;

public partial class MainWindow : Window
{
    private readonly ConfigStore _config = new();
    private readonly ComfyApiService _comfyApi = new();
    private readonly LoraManagerService _loraApi;
    private readonly RemoteGalleryService _remoteGallery = new();
    private readonly MemoryImageLoader _imageLoader;
    private readonly LocalBackendService _localBackend = new();
    private readonly PluginManagerService _pluginManager = new();
    private readonly UpdateService _updateService = new();
    private readonly TrayIconService _trayIcon = new();
    private UpdateCheckResult? _pendingOtaUpdate;
    private System.Threading.CancellationTokenSource? _otaDownloadCts;
    private bool _isOtaDownloading;

    private readonly BackendView _backendView;
    private readonly WorkspaceView _workspaceView;
    private readonly LoraManagerView _loraView;
    private readonly AutoBatchView _autoBatchView;
    private readonly PluginManagerView _pluginView;
    private readonly GalleryView _galleryView;
    private readonly SettingsView _settingsView;
    private readonly OnboardingView _onboardingView;
    private bool _allowCloseNow;

    private AppTab _activeTab = AppTab.Workspace;
    private bool _isFullscreen;
    private WindowState _prevWindowState = WindowState.Normal;
    private readonly DispatcherTimer _bubbleTimer;

    public MainWindow()
    {
        InitializeComponent();

        _loraApi = new LoraManagerService(_comfyApi);
        _imageLoader = new MemoryImageLoader(_comfyApi, _remoteGallery);

        _backendView = new BackendView(_config, _localBackend, _pluginManager);
        _workspaceView = new WorkspaceView();
        _loraView = new LoraManagerView(_config, _loraApi, _imageLoader, _pluginManager, _localBackend);
        _autoBatchView = new AutoBatchView(_config, _comfyApi, _loraApi, _workspaceView);
        _pluginView = new PluginManagerView(_config, _pluginManager);
        _galleryView = new GalleryView(_config, _comfyApi, _remoteGallery, _imageLoader);
        _settingsView = new SettingsView(_config, _comfyApi, _remoteGallery);
        _onboardingView = new OnboardingView(_comfyApi);

        _bubbleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _bubbleTimer.Tick += (_, _) =>
        {
            _bubbleTimer.Stop();
            BubbleToast.Visibility = Visibility.Collapsed;
        };

        WireEvents();

        // Keep native WebView2 hosts stationary. Only animate lightweight WPF surfaces.
        foreach (var view in new FrameworkElement[] { _onboardingView, _backendView, _settingsView,
                     _autoBatchView, _pluginView, _galleryView, BubbleToast, CloseConfirmOverlay, OtaUpdateOverlay })
            view.IsVisibleChanged += RevealSurface;

        ContentHost.Children.Add(_backendView);
        ContentHost.Children.Add(_workspaceView);
        ContentHost.Children.Add(_loraView);
        ContentHost.Children.Add(_autoBatchView);
        ContentHost.Children.Add(_pluginView);
        ContentHost.Children.Add(_galleryView);
        ContentHost.Children.Add(_settingsView);
        OnboardingHost.Children.Add(_onboardingView);

        SourceInitialized += (_, _) => ThemeManager.ApplyTheme(_config.Data.Settings.ThemeMode, this);
        Loaded += async (_, _) => await InitializeStartupAsync();
        Closing += MainWindow_Closing;
        Closed += (_, _) => _trayIcon.Dispose();
    }

    private static void RevealSurface(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            return;

        var view = (FrameworkElement)sender;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(180);
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 1, duration)
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        if (view is UserControl)
        {
            var offset = new TranslateTransform();
            view.RenderTransform = offset;
            offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, duration)
                { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }
    }

    private void WireEvents()
    {
        _onboardingView.ProfileSaved += async profile =>
        {
            _config.UpsertProfile(profile, makeActive: true);
            _settingsView.LoadFromConfig();
            OnboardingHost.Visibility = Visibility.Collapsed;
            MainShellGrid.Visibility = Visibility.Visible;
            SelectTab(AppTab.Workspace);
            await BindAllToActiveProfileAsync(forceReload: true);
        };

        _workspaceView.SwitchToLoraRequested += () => SelectTab(AppTab.LoraManager);
        _workspaceView.OpenSettingsRequested += () => SelectTab(AppTab.Settings);
        _workspaceView.ConnectionStateChanged += connected =>
        {
            RailConnDot.ToolTip = connected ? "ComfyUI 已连接" : "ComfyUI 未连接";
            RailConnDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, connected ? "SuccessBrush" : "DangerBrush");
        };
        _workspaceView.OpenUrlRequested += url =>
        {
            var res = BrowserLauncherService.OpenUrl(
                url,
                _config.Data.Settings,
                this,
                _config.ActiveProfile?.TrustSelfSignedSsl == true);
            if (!res.Ok) ShowBubble(res.Message);
        };

        _loraView.ShowBubbleRequested += ShowBubble;
        _loraView.RequestWorkspaceRegistryRefresh += () => _ = _workspaceView.RefreshLoraRegistryAsync();
        _loraView.SwitchToWorkspaceRequested += () => SelectTab(AppTab.Workspace);
        _loraView.OpenBackendPathsRequested += () =>
        {
            SelectTab(AppTab.Backend);
            _backendView.SwitchSubTab("Args");
        };
        _loraView.OpenUrlRequested += url =>
        {
            var res = BrowserLauncherService.OpenUrl(
                url,
                _config.Data.Settings,
                this,
                _config.ActiveProfile?.TrustSelfSignedSsl == true);
            if (!res.Ok) ShowBubble(res.Message);
        };

        _backendView.ShowBubbleRequested += ShowBubble;
        _backendView.OpenWorkspaceRequested += () =>
        {
            SelectTab(AppTab.Workspace);
            _workspaceView.ReloadWorkspace();
        };
        _backendView.ConfigPathsChanged += () => _pluginView.SyncControlsFromConfig();

        _localBackend.StatusChanged += () => Dispatcher.BeginInvoke(UpdateRailBackendDot);
        _localBackend.BackendReady += localUrl => Dispatcher.BeginInvoke(() =>
        {
            UpdateRailBackendDot();
            ShowBubble($"ComfyUI 本地后端已就绪 ({localUrl})");
            if (_config.Data.Settings.BackendConfig.AutoReloadWorkspaceOnReady)
            {
                _workspaceView.ReloadWorkspace();
            }
        });

        _pluginView.ShowBubbleRequested += ShowBubble;
        _pluginView.OpenBackendConfigRequested += () =>
        {
            SelectTab(AppTab.Backend);
            _backendView.SwitchSubTab("Args");
        };
        _pluginView.OpenUrlRequested += url =>
        {
            var res = BrowserLauncherService.OpenUrl(
                url,
                _config.Data.Settings,
                this,
                _config.ActiveProfile?.TrustSelfSignedSsl == true);
            if (!res.Ok) ShowBubble(res.Message);
        };

        _autoBatchView.ShowBubbleRequested += ShowBubble;
        _autoBatchView.SwitchToWorkspaceRequested += () => SelectTab(AppTab.Workspace);

        _galleryView.ShowBubbleRequested += ShowBubble;
        _galleryView.OpenGallerySettingsRequested += () =>
        {
            SelectTab(AppTab.Settings);
            _settingsView.ScrollToGalleryConfig();
        };

        _settingsView.FastStartAction = _workspaceView.FastStartAsync;
        _settingsView.TrayModeChanged += () => _backendView.LoadFromConfig();
        _settingsView.ShowBubbleRequested += ShowBubble;
        _settingsView.OpenAppLibraryRequested += async () => await OpenAppLibraryAsync();
        _settingsView.ToggleAppModeRequested += async () =>
        {
            SelectTab(AppTab.Workspace);
            await _workspaceView.ToggleAppModeAsync();
            ShowBubble("已切换应用 / 节点模式");
        };
        _settingsView.ReloadWorkspaceRequested += () =>
        {
            SelectTab(AppTab.Workspace);
            _workspaceView.ReloadWorkspace();
            ShowBubble("正在刷新工作台...");
        };
        _settingsView.ToggleFullscreenRequested += ToggleFullscreen;
        _settingsView.ThemeChanged += mode => ThemeManager.ApplyTheme(mode, this);
        _settingsView.AutoSwitchOutputChanged += enabled => _ = _workspaceView.SetAutoSwitchOutputAsync(enabled);
        _settingsView.PerformanceSettingsChanged += async () =>
        {
            var s = _config.Data.Settings;
            UpdateRailPerfIndicator(s.PerformanceMode);
            await _workspaceView.ApplyPerformanceSettingsAsync(s.PerformanceMode, s.ShowFpsHud, s.HideDomWidgetsOnPan);
        };
        _settingsView.ActiveProfileChanged += async _ =>
        {
            _imageLoader.ClearMemoryCache();
            await BindAllToActiveProfileAsync(forceReload: true);
            SelectTab(AppTab.Workspace);
        };
        _settingsView.GalleryConfigSaved += () =>
        {
            _imageLoader.ClearMemoryCache();
            _ = _galleryView.BindProfileAsync(_config.ActiveProfile, forceReload: true);
        };
        _settingsView.OpenOtaUpgradeRequested += ShowOtaUpdateDialog;

        _trayIcon.ShowWindowRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
        _trayIcon.RestartBackendRequested += () => Dispatcher.BeginInvoke(async () =>
        {
            await _localBackend.RestartAsync(_config.Data.Settings.BackendConfig);
        });
        _trayIcon.ExitAndStopBackendRequested += () => Dispatcher.BeginInvoke(async () =>
        {
            // Exiting from system tray ALWAYS stops the local ComfyUI backend directly
            await StopBackendAndExitAsync();
        });
    }

    private async Task InitializeStartupAsync()
    {
        ThemeManager.ApplyTheme(_config.Data.Settings.ThemeMode, this);
        UpdateRailPerfIndicator(_config.Data.Settings.PerformanceMode);
        var active = _config.ActiveProfile;
        if (active == null || string.IsNullOrWhiteSpace(active.BaseUrl))
        {
            MainShellGrid.Visibility = Visibility.Collapsed;
            OnboardingHost.Visibility = Visibility.Visible;
            return;
        }

        OnboardingHost.Visibility = Visibility.Collapsed;
        MainShellGrid.Visibility = Visibility.Visible;
        SelectTab(AppTab.Workspace);

        // Kick off local backend auto-start probe immediately in parallel (don't wait for WebView2 + LoRA fetch!)
        var backendBootTask = CheckAndAutoStartBackendAsync();
        await BindAllToActiveProfileAsync(forceReload: false);
        await backendBootTask;

        // Silent background GitHub OTA check (only when user has AutoCheckUpdates enabled)
        if (_config.Data.Settings.AutoCheckUpdates)
        {
            _ = CheckOtaSilentlyAsync();
        }
    }

    private async Task CheckAndAutoStartBackendAsync()
    {
        try
        {
            var bCfg = _config.Data.Settings.BackendConfig;
            var port = LocalBackendService.ExtractPortFromArgs(bCfg.LaunchArgs, bCfg.Port);
            var alive = await _localBackend.ProbePortAsync(port);
            UpdateRailBackendDot();
            if (!alive && bCfg.AutoStartOnAppLaunch)
            {
                var res = await _localBackend.StartAsync(bCfg);
                if (res.Ok) ShowBubble("正在后台自动启动本地 ComfyUI 后端...");
            }
        }
        catch { }
    }

    private async Task CheckOtaSilentlyAsync()
    {
        try
        {
            await Task.Delay(2500);
            var res = await _updateService.CheckForUpdateAsync();
            if (!res.Success || !res.HasUpdate) return;
            var skipped = (_config.Data.Settings.SkippedUpdateVersion ?? "").Trim();
            if (string.Equals(skipped, res.LatestVersion, StringComparison.OrdinalIgnoreCase)) return;
            await Dispatcher.InvokeAsync(() => ShowOtaUpdateDialog(res));
        }
        catch { }
    }

    private void ShowOtaUpdateDialog(UpdateCheckResult info)
    {
        _pendingOtaUpdate = info;
        OtaVersionBadgeText.Text = $"v{info.CurrentVersion} → v{info.LatestVersion}";
        OtaAssetSubtitleText.Text = string.IsNullOrWhiteSpace(info.AssetName)
            ? "GitHub Releases 新版本"
            : $"安装包：{info.AssetName}  ({info.AssetSizeFormatted})";
        OtaReleaseNotesBox.Text = info.ReleaseNotes;
        OtaProgressPanel.Visibility = Visibility.Collapsed;
        OtaProgressBar.Value = 0;
        OtaDownloadBtn.IsEnabled = true;
        OtaDownloadBtn.Content = string.IsNullOrWhiteSpace(info.DownloadUrl) ? "↗ 前往 GitHub 下载" : "⬇ 立即下载并升级";
        OtaSkipBtn.Visibility = Visibility.Visible;
        OtaLaterBtn.Content = "稍后提醒";
        _workspaceView.SetOverlayBlockingWebView(true);
        OtaUpdateOverlay.Visibility = Visibility.Visible;
    }

    private void OtaSkipVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingOtaUpdate != null && !_isOtaDownloading)
        {
            _config.Data.Settings.SkippedUpdateVersion = _pendingOtaUpdate.LatestVersion;
            _config.Save();
            ShowBubble($"已跳过版本 v{_pendingOtaUpdate.LatestVersion}，后续版本发布时再提醒");
        }
        OtaUpdateOverlay.Visibility = Visibility.Collapsed;
        _workspaceView.SetOverlayBlockingWebView(CloseConfirmOverlay.Visibility == Visibility.Visible);
    }

    private void OtaLater_Click(object sender, RoutedEventArgs e)
    {
        if (_isOtaDownloading)
        {
            _otaDownloadCts?.Cancel();
            return;
        }
        OtaUpdateOverlay.Visibility = Visibility.Collapsed;
        _workspaceView.SetOverlayBlockingWebView(CloseConfirmOverlay.Visibility == Visibility.Visible);
    }

    private async void OtaDownloadAndInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingOtaUpdate == null || _isOtaDownloading) return;
        if (string.IsNullOrWhiteSpace(_pendingOtaUpdate.DownloadUrl))
        {
            BrowserLauncherService.OpenUrl(_pendingOtaUpdate.ReleasePageUrl, _config.Data.Settings, this, false);
            OtaUpdateOverlay.Visibility = Visibility.Collapsed;
            _workspaceView.SetOverlayBlockingWebView(CloseConfirmOverlay.Visibility == Visibility.Visible);
            return;
        }

        _isOtaDownloading = true;
        _otaDownloadCts = new System.Threading.CancellationTokenSource();
        OtaProgressPanel.Visibility = Visibility.Visible;
        OtaDownloadBtn.IsEnabled = false;
        OtaDownloadBtn.Content = "正在下载...";
        OtaSkipBtn.Visibility = Visibility.Collapsed;
        OtaLaterBtn.Content = "取消下载";

        try
        {
            var progress = new Progress<(long Downloaded, long Total, double BytesPerSec)>(p =>
            {
                double pct = p.Total > 0 ? Math.Clamp(p.Downloaded * 100.0 / p.Total, 0, 100) : 0;
                OtaProgressBar.Value = pct;
                OtaProgressPctText.Text = $"{pct:F0}%";
                var dlMb = p.Downloaded / (1024.0 * 1024.0);
                var totMb = p.Total > 0 ? p.Total / (1024.0 * 1024.0) : 0;
                var speedMb = p.BytesPerSec / (1024.0 * 1024.0);
                OtaProgressText.Text = totMb > 0
                    ? $"已下载 {dlMb:F1} / {totMb:F1} MB ({speedMb:F2} MB/s)"
                    : $"已下载 {dlMb:F1} MB ({speedMb:F2} MB/s)";
            });

            var installerPath = await _updateService.DownloadInstallerAsync(
                _pendingOtaUpdate,
                _config.Data.Settings.BackendConfig,
                progress,
                _otaDownloadCts.Token);

            OtaProgressText.Text = "下载完成，正在启动安装程序进行无缝升级...";
            OtaProgressBar.Value = 100;
            OtaProgressPctText.Text = "100%";

            UpdateService.LaunchInstallerForOta(installerPath);
            _allowCloseNow = true;
            await Task.Delay(400);
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            ShowBubble("已取消更新下载");
            OtaUpdateOverlay.Visibility = Visibility.Collapsed;
            _workspaceView.SetOverlayBlockingWebView(CloseConfirmOverlay.Visibility == Visibility.Visible);
        }
        catch (Exception ex)
        {
            ShowBubble($"在线升级失败：{ex.Message}");
            OtaProgressText.Text = $"下载失败：{ex.Message}";
            OtaDownloadBtn.IsEnabled = true;
            OtaDownloadBtn.Content = "重试下载";
            OtaLaterBtn.Content = "关闭";
        }
        finally
        {
            _isOtaDownloading = false;
        }
    }

    private void UpdateRailBackendDot()
    {
        if (_localBackend.IsStarting)
            RailBackendDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningBrush");
        else if (_localBackend.IsManagedRunning)
            RailBackendDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
        else if (_localBackend.IsExternalRunning)
            RailBackendDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentCyanBrush");
        else
            RailBackendDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextMutedBrush");

        _trayIcon.UpdateBackendStatus(_localBackend.IsManagedRunning, _localBackend.IsExternalRunning, _localBackend.IsStarting);
    }

    private void MinimizeToTray()
    {
        _trayIcon.UpdateBackendStatus(_localBackend.IsManagedRunning, _localBackend.IsExternalRunning, _localBackend.IsStarting);
        _trayIcon.ShowInTray(_localBackend.IsManagedRunning || _localBackend.IsStarting);
        _ = _workspaceView.SetWorkspaceTabVisibleAsync(false);
        Hide();
        ShowInTaskbar = false;
    }

    internal void RestoreFromTray()
    {
        if (_allowCloseNow) return;
        var wasHidden = !IsVisible;
        if (wasHidden)
        {
            ShowInTaskbar = true;
            Show();
            _ = _workspaceView.SetWorkspaceTabVisibleAsync(_activeTab == AppTab.Workspace);
            _ = _workspaceView.FastStartAsync("resume");
        }
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Focus();
        _trayIcon.HideFromTray();
    }

    private async Task StopBackendAndExitAsync()
    {
        if (_allowCloseNow) return;
        _allowCloseNow = true;
        CloseConfirmOverlay.Visibility = Visibility.Collapsed;
        _trayIcon.Dispose();
        if (_localBackend.IsManagedRunning || _localBackend.IsStarting)
        {
            await _localBackend.StopAsync();
        }
        Close();
        Application.Current.Shutdown();
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowCloseNow)
            return;

        var beh = _config.Data.Settings.BackendConfig.ExitBehavior;
        if (beh == BackendExitBehavior.KeepRunning)
            beh = BackendExitBehavior.MinimizeToTray;

        if (beh == BackendExitBehavior.MinimizeToTray)
        {
            e.Cancel = true;
            MinimizeToTray();
            return;
        }

        if (beh == BackendExitBehavior.StopOnExit)
        {
            e.Cancel = true;
            await StopBackendAndExitAsync();
            return;
        }

        // BackendExitBehavior.Ask -> Always ask via sleek in-app modal
        e.Cancel = true;
        CloseRememberCheck.IsChecked = false;
        CloseConfirmDescText.Text = (_localBackend.IsManagedRunning || _localBackend.IsStarting)
            ? "本地 ComfyUI 后端正在运行，请选择关闭窗口时的处理方式（在系统托盘右键退出将直接停止后端）："
            : "请选择关闭窗口时的处理方式（在系统托盘右键退出将直接停止后端）：";
        _workspaceView.SetOverlayBlockingWebView(true);
        CloseConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void CloseModalCancel_Click(object sender, RoutedEventArgs e)
    {
        CloseConfirmOverlay.Visibility = Visibility.Collapsed;
        _workspaceView.SetOverlayBlockingWebView(OtaUpdateOverlay.Visibility == Visibility.Visible);
    }

    private void CloseModalToTray_Click(object sender, RoutedEventArgs e)
    {
        if (CloseRememberCheck.IsChecked == true)
        {
            _config.Data.Settings.BackendConfig.ExitBehavior = BackendExitBehavior.MinimizeToTray;
            _config.Save();
            _backendView.LoadFromConfig();
        }
        CloseConfirmOverlay.Visibility = Visibility.Collapsed;
        _workspaceView.SetOverlayBlockingWebView(OtaUpdateOverlay.Visibility == Visibility.Visible);
        MinimizeToTray();
    }

    private async void CloseModalStopExit_Click(object sender, RoutedEventArgs e)
    {
        if (CloseRememberCheck.IsChecked == true)
        {
            _config.Data.Settings.BackendConfig.ExitBehavior = BackendExitBehavior.StopOnExit;
            _config.Save();
            _backendView.LoadFromConfig();
        }
        await StopBackendAndExitAsync();
    }

    private async Task BindAllToActiveProfileAsync(bool forceReload)
    {
        var active = _config.ActiveProfile;
        if (active == null) return;
        var s = _config.Data.Settings;
        Title = $"ComfyEverywhere — {active.Name}";
        UpdateRailPerfIndicator(s.PerformanceMode);
        await _workspaceView.BindProfileAsync(
            active,
            s.AppModeAutoSwitchOutput,
            s.PerformanceMode,
            s.ShowFpsHud,
            s.HideDomWidgetsOnPan,
            forceReload);
        _ = _loraView.BindProfileAsync(active, forceReload);
    }

    private void UpdateRailPerfIndicator(PerformanceMode mode)
    {
        RailPerfLabel.Text = mode switch
        {
            PerformanceMode.Turbo => "极速",
            PerformanceMode.Balanced => "平衡",
            _ => "画质"
        };
        RailPerfBtn.SetResourceReference(ForegroundProperty, mode == PerformanceMode.Quality ? "TextSecondaryBrush" : "AccentPrimaryBrush");
    }

    private async void CyclePerfMode_Click(object sender, RoutedEventArgs e)
    {
        var s = _config.Data.Settings;
        s.PerformanceMode = s.PerformanceMode switch
        {
            PerformanceMode.Balanced => PerformanceMode.Turbo,
            PerformanceMode.Turbo => PerformanceMode.Quality,
            _ => PerformanceMode.Balanced
        };
        _config.Save();
        UpdateRailPerfIndicator(s.PerformanceMode);
        _settingsView.LoadFromConfig();
        await _workspaceView.ApplyPerformanceSettingsAsync(s.PerformanceMode, s.ShowFpsHud, s.HideDomWidgetsOnPan);
        var desc = s.PerformanceMode switch
        {
            PerformanceMode.Turbo => "⚡ 已切换【极速模式】：0.78×画布缩放 + 直线连线 + 拖拽加速",
            PerformanceMode.Balanced => "⚡ 已切换【流畅平衡】：1×画布 + 去阴影/毛玻璃 + 拖拽加速",
            _ => "已切换【画质优先】：恢复 ComfyUI 原生渲染画质"
        };
        ShowBubble(desc);
    }

    private void SelectTab(AppTab tab)
    {
        _activeTab = tab;
        _backendView.Visibility = tab == AppTab.Backend ? Visibility.Visible : Visibility.Collapsed;
        _workspaceView.Visibility = tab == AppTab.Workspace ? Visibility.Visible : Visibility.Collapsed;
        _loraView.Visibility = tab == AppTab.LoraManager ? Visibility.Visible : Visibility.Collapsed;
        _autoBatchView.Visibility = tab == AppTab.AutoBatch ? Visibility.Visible : Visibility.Collapsed;
        _pluginView.Visibility = tab == AppTab.Plugins ? Visibility.Visible : Visibility.Collapsed;
        _galleryView.Visibility = tab == AppTab.Gallery ? Visibility.Visible : Visibility.Collapsed;
        _settingsView.Visibility = tab == AppTab.Settings ? Visibility.Visible : Visibility.Collapsed;

        // Pause LiteGraph rendering loop when Workspace tab is hidden (0% background GPU drain)
        _ = _workspaceView.SetWorkspaceTabVisibleAsync(IsVisible && tab == AppTab.Workspace);

        var activeStyle = (Style)FindResource("RailNavButtonActiveStyle");
        var normalStyle = (Style)FindResource("RailNavButtonStyle");
        NavBackendBtn.Style = tab == AppTab.Backend ? activeStyle : normalStyle;
        NavWorkspaceBtn.Style = tab == AppTab.Workspace ? activeStyle : normalStyle;
        NavLoraBtn.Style = tab == AppTab.LoraManager ? activeStyle : normalStyle;
        NavAutoBatchBtn.Style = tab == AppTab.AutoBatch ? activeStyle : normalStyle;
        NavPluginsBtn.Style = tab == AppTab.Plugins ? activeStyle : normalStyle;
        NavGalleryBtn.Style = tab == AppTab.Gallery ? activeStyle : normalStyle;
        NavSettingsBtn.Style = tab == AppTab.Settings ? activeStyle : normalStyle;

        if (tab == AppTab.Backend)
        {
            _ = _backendView.OnTabActivatedAsync();
        }
        else if (tab == AppTab.LoraManager)
        {
            _loraView.OnTabActivated();
        }
        else if (tab == AppTab.AutoBatch)
        {
            _ = _autoBatchView.OnTabActivatedAsync();
        }
        else if (tab == AppTab.Plugins)
        {
            _ = _pluginView.OnTabActivatedAsync();
        }
        else if (tab == AppTab.Gallery)
        {
            _ = _galleryView.BindProfileAsync(_config.ActiveProfile, forceReload: false);
        }
        else if (tab == AppTab.Settings)
        {
            _settingsView.LoadFromConfig();
        }
    }

    private async Task OpenAppLibraryAsync()
    {
        var active = _config.ActiveProfile;
        if (active == null)
        {
            ShowBubble("请先配置 ComfyUI 服务器");
            return;
        }

        var dlg = new WorkflowLibraryDialog(_comfyApi, active) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.SelectedWorkflow != null)
        {
            try
            {
                ShowBubble($"正在加载 {dlg.SelectedWorkflow.DisplayName}...");
                var json = await _comfyApi.FetchWorkflowJsonAsync(active, dlg.SelectedWorkflow.Path);
                SelectTab(AppTab.Workspace);
                await _workspaceView.LoadWorkflowAsync(json, dlg.SelectedWorkflow.DisplayName, _config.Data.Settings.PreferAppModeOnLoad);
                ShowBubble($"已加载：{dlg.SelectedWorkflow.DisplayName}");
            }
            catch (Exception ex)
            {
                ShowBubble($"加载工作流失败：{ex.Message}");
            }
        }
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            _prevWindowState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            NavRail.Visibility = Visibility.Collapsed;
            RailColumn.Width = new GridLength(0);
            ExitFullscreenBtn.Visibility = Visibility.Visible;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _prevWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            NavRail.Visibility = Visibility.Visible;
            RailColumn.Width = new GridLength(68);
            ExitFullscreenBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowBubble(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Dispatcher.BeginInvoke(() =>
        {
            BubbleToastText.Text = message;
            BubbleToast.Visibility = Visibility.Visible;
            _bubbleTimer.Stop();
            _bubbleTimer.Start();
        });
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<AppTab>(tag, out var tab))
            SelectTab(tab);
    }

    private void ToggleFullscreenBtn_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (_galleryView.IsLightboxOpen) { _galleryView.CloseLightbox(); e.Handled = true; return; }
            if (_isFullscreen) { ToggleFullscreen(); e.Handled = true; return; }
        }
        if (_galleryView.IsLightboxOpen)
        {
            if (e.Key == Key.Left) { await _galleryView.StepLightboxAsync(-1); e.Handled = true; return; }
            if (e.Key == Key.Right) { await _galleryView.StepLightboxAsync(1); e.Handled = true; return; }
        }
        if (e.Key == Key.F5 && MainShellGrid.Visibility == Visibility.Visible)
        {
            if (_activeTab == AppTab.Workspace && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                var result = await _workspaceView.FastStartAsync("refresh");
                ShowBubble(result.Message);
                return;
            }
            if (_activeTab == AppTab.Workspace) _workspaceView.ReloadWorkspace();
            else if (_activeTab == AppTab.LoraManager) await _loraView.RefreshCurrentAsync();
            else if (_activeTab == AppTab.Gallery) await _galleryView.RefreshAsync();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && MainShellGrid.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.D1) { SelectTab(AppTab.Backend); e.Handled = true; }
            else if (e.Key == Key.D2) { SelectTab(AppTab.Workspace); e.Handled = true; }
            else if (e.Key == Key.D3) { SelectTab(AppTab.LoraManager); e.Handled = true; }
            else if (e.Key == Key.D4) { SelectTab(AppTab.AutoBatch); e.Handled = true; }
            else if (e.Key == Key.D5) { SelectTab(AppTab.Plugins); e.Handled = true; }
            else if (e.Key == Key.D6) { SelectTab(AppTab.Gallery); e.Handled = true; }
            else if (e.Key == Key.D7) { SelectTab(AppTab.Settings); e.Handled = true; }
        }
    }
}
