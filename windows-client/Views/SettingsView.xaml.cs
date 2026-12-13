using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using Microsoft.Win32;

namespace ComfyEverywhere.Views;

public partial class SettingsView : UserControl
{
    private readonly ConfigStore _config;
    private readonly ComfyApiService _comfyApi;
    private readonly RemoteGalleryService _remoteGallery;

    private string? _editingProfileId;
    private bool _suppressEvents;

    public event Action? OpenAppLibraryRequested;
    public event Action? ToggleAppModeRequested;
    public event Action? ReloadWorkspaceRequested;
    public event Action? ToggleFullscreenRequested;
    public event Action<ThemeMode>? ThemeChanged;
    public event Action<bool>? AutoSwitchOutputChanged;
    public event Action? PerformanceSettingsChanged;
    public event Action<ServerProfile>? ActiveProfileChanged;
    public event Action? GalleryConfigSaved;
    public event Action<string>? ShowBubbleRequested;

    public SettingsView(ConfigStore config, ComfyApiService comfyApi, RemoteGalleryService remoteGallery)
    {
        InitializeComponent();
        _config = config;
        _comfyApi = comfyApi;
        _remoteGallery = remoteGallery;
        LoadFromConfig();
    }

    public void LoadFromConfig()
    {
        _suppressEvents = true;
        try
        {
            var s = _config.Data.Settings;
            AutoSwitchOutputCheck.IsChecked = s.AppModeAutoSwitchOutput;
            AutoSwitchAfterLoraCheck.IsChecked = s.AutoSwitchAfterLoraSend;
            PreferAppModeCheck.IsChecked = s.PreferAppModeOnLoad;
            HideDomOnPanCheck.IsChecked = s.HideDomWidgetsOnPan;
            ShowFpsHudCheck.IsChecked = s.ShowFpsHud;
            UpdatePerfModePills(s.PerformanceMode);
            UpdateThemePills(s.ThemeMode);
            LoadBrowserModeOptions(s.BrowserMode, s.CustomBrowserPath);

            var active = _config.ActiveProfile;
            ActiveServerBadge.Text = active != null ? $"当前：{active.Name} ({active.BaseUrl})" : "未选择服务器";

            RefreshProfilesList();
            if (active != null) PopulateServerEditor(active);
            else ResetEditorForNew();

            var g = s.GalleryConfig;
            EnableHistoryCheck.IsChecked = g.EnableComfyHistory;
            EnableLocalCheck.IsChecked = g.EnableLocalFolder;
            EnableSmbCheck.IsChecked = g.EnableSmb;
            EnableFtpCheck.IsChecked = g.EnableFtp;
            EnableWebDavCheck.IsChecked = g.EnableWebDav;
            SyncGalleryBodiesVisibility();

            LocalFolderBox.Text = g.LocalFolderPath;
            SmbHostBox.Text = g.SmbHost;
            SmbPortBox.Text = (g.SmbPort > 0 ? g.SmbPort : 445).ToString();
            SmbShareBox.Text = g.SmbShare;
            SmbPathBox.Text = g.SmbPath;
            SmbUserBox.Text = g.SmbUsername;
            SmbPassBox.Password = g.SmbPassword;

            FtpHostBox.Text = g.FtpHost;
            FtpPortBox.Text = (g.FtpPort > 0 ? g.FtpPort : 21).ToString();
            FtpPathBox.Text = string.IsNullOrEmpty(g.FtpPath) ? "/" : g.FtpPath;
            FtpUserBox.Text = string.IsNullOrEmpty(g.FtpUsername) ? "anonymous" : g.FtpUsername;
            FtpPassBox.Password = g.FtpPassword;
            FtpPassiveCheck.IsChecked = g.FtpPassiveMode;

            WebDavUrlBox.Text = g.WebDavUrl;
            WebDavPathBox.Text = g.WebDavPath;
            WebDavUserBox.Text = g.WebDavUsername;
            WebDavPassBox.Password = g.WebDavPassword;
            WebDavSslCheck.IsChecked = g.WebDavTrustSelfSignedSsl;
        }
        finally { _suppressEvents = false; }
    }

    public void ScrollToGalleryConfig()
    {
        GalleryConfigCard.BringIntoView();
    }

    private void RefreshProfilesList()
    {
        var activeId = _config.ActiveProfile?.Id;
        var panel = new StackPanel();
        foreach (var prof in _config.Data.Profiles)
        {
            bool isActive = prof.Id == activeId;
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };
            card.SetResourceReference(Border.BackgroundProperty, isActive ? "AccentSoftBrush" : "BgElevatedBrush");
            card.SetResourceReference(Border.BorderBrushProperty, isActive ? "AccentPrimaryBrush" : "BorderSubtleBrush");

            var dock = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(btns, Dock.Right);

            if (!isActive)
            {
                var useBtn = new Button { Content = "切换使用", Style = (Style)FindResource("PrimaryButtonStyle"), Padding = new Thickness(10, 5, 10, 5), FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
                var target = prof;
                useBtn.Click += (_, _) =>
                {
                    _config.SetActiveProfile(target.Id);
                    LoadFromConfig();
                    ActiveProfileChanged?.Invoke(target);
                    ShowBubbleRequested?.Invoke($"已切换到 {target.Name}");
                };
                btns.Children.Add(useBtn);
            }
            var editBtn = new Button { Content = "编辑", Style = (Style)FindResource("SecondaryButtonStyle"), Padding = new Thickness(10, 5, 10, 5), FontSize = 12 };
            var editTarget = prof;
            editBtn.Click += (_, _) => PopulateServerEditor(editTarget);
            btns.Children.Add(editBtn);
            dock.Children.Add(btns);

            var info = new StackPanel();
            var title = new TextBlock
            {
                Text = isActive ? $"● {prof.Name}（当前）" : prof.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "AccentPrimaryBrush" : "TextPrimaryBrush");
            info.Children.Add(title);

            var subParts = new List<string> { prof.BaseUrl };
            if (!string.IsNullOrWhiteSpace(prof.GpuName)) subParts.Add(prof.GpuName);
            if (prof.LastLatencyMs.HasValue) subParts.Add($"{prof.LastLatencyMs} ms");
            var sub = new TextBlock { Text = string.Join(" · ", subParts), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            info.Children.Add(sub);

            dock.Children.Add(info);
            card.Child = dock;
            panel.Children.Add(card);
        }
        ProfilesList.ItemsSource = new[] { panel };
    }

    private void PopulateServerEditor(ServerProfile p)
    {
        _editingProfileId = p.Id;
        ServerEditorHeader.Text = $"编辑服务器：{p.Name}";
        SrvNameBox.Text = p.Name;
        SrvUrlBox.Text = p.BaseUrl;
        SrvSslCheck.IsChecked = p.TrustSelfSignedSsl;
        SrvUserBox.Text = p.Username;
        SrvPassBox.Password = p.Password;
        SrvTokenBox.Text = p.BearerToken;
        SrvHeadersBox.Text = string.Join(Environment.NewLine, p.CustomHeaders.Select(h => $"{h.Key}: {h.Value}"));
        SrvDeleteBtn.Visibility = _config.Data.Profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        SrvTestStatus.Visibility = Visibility.Collapsed;

        var tag = p.AuthType.ToString();
        foreach (ComboBoxItem item in SrvAuthCombo.Items)
        {
            if ((item.Tag as string) == tag) { SrvAuthCombo.SelectedItem = item; break; }
        }
        UpdateAuthFieldsVisibility(tag);
    }

    private void ResetEditorForNew()
    {
        _editingProfileId = null;
        ServerEditorHeader.Text = "新增 ComfyUI 服务器";
        SrvNameBox.Text = "新 ComfyUI 服务器";
        SrvUrlBox.Text = "http://127.0.0.1:8188";
        SrvSslCheck.IsChecked = false;
        SrvUserBox.Text = "";
        SrvPassBox.Password = "";
        SrvTokenBox.Text = "";
        SrvHeadersBox.Text = "";
        SrvDeleteBtn.Visibility = Visibility.Collapsed;
        SrvTestStatus.Visibility = Visibility.Collapsed;
        SrvAuthCombo.SelectedIndex = 0;
        UpdateAuthFieldsVisibility("None");
    }

    private ServerProfile BuildServerDraft()
    {
        var tag = (SrvAuthCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "None";
        var headers = new List<HeaderPair>();
        foreach (var line in (SrvHeadersBox.Text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf(':');
            if (idx > 0)
                headers.Add(new HeaderPair { Key = line[..idx].Trim(), Value = line[(idx + 1)..].Trim() });
        }

        return new ServerProfile
        {
            Id = _editingProfileId ?? Guid.NewGuid().ToString(),
            Name = string.IsNullOrWhiteSpace(SrvNameBox.Text) ? "ComfyUI 服务器" : SrvNameBox.Text.Trim(),
            BaseUrl = ConfigStore.NormalizeUrl(SrvUrlBox.Text),
            AuthType = tag switch { "Basic" => AuthType.Basic, "Bearer" => AuthType.Bearer, _ => AuthType.None },
            Username = SrvUserBox.Text.Trim(),
            Password = SrvPassBox.Password,
            BearerToken = SrvTokenBox.Text.Trim(),
            CustomHeaders = headers,
            TrustSelfSignedSsl = SrvSslCheck.IsChecked == true
        };
    }

    private void UpdateThemePills(ThemeMode mode)
    {
        var active = (Style)FindResource("PillButtonActiveStyle");
        var normal = (Style)FindResource("PillButtonStyle");
        bool isDark = mode != ThemeMode.Light;
        ThemeDarkBtn.Style = isDark ? active : normal;
        ThemeLightBtn.Style = !isDark ? active : normal;
    }

    private void LoadBrowserModeOptions(ExternalBrowserMode currentMode, string customPath)
    {
        BrowserModeCombo.Items.Clear();
        foreach (ExternalBrowserMode mode in Enum.GetValues(typeof(ExternalBrowserMode)))
        {
            string label = mode.DisplayLabel();
            if (mode is ExternalBrowserMode.Edge or ExternalBrowserMode.Chrome or ExternalBrowserMode.Firefox or ExternalBrowserMode.Brave)
            {
                bool found = BrowserLauncherService.IsBrowserDetected(mode);
                label += found ? "  ✓ 已检测到" : "  (未检测到)";
            }
            var item = new ComboBoxItem { Content = label, Tag = mode };
            BrowserModeCombo.Items.Add(item);
            if (mode == currentMode)
                BrowserModeCombo.SelectedItem = item;
        }
        if (BrowserModeCombo.SelectedItem == null && BrowserModeCombo.Items.Count > 0)
            BrowserModeCombo.SelectedIndex = 0;

        CustomBrowserPathBox.Text = customPath ?? "";
        CustomBrowserRow.Visibility = currentMode == ExternalBrowserMode.Custom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowserModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (BrowserModeCombo.SelectedItem is ComboBoxItem item && item.Tag is ExternalBrowserMode mode)
        {
            _config.Data.Settings.BrowserMode = mode;
            _config.Save();
            CustomBrowserRow.Visibility = mode == ExternalBrowserMode.Custom ? Visibility.Visible : Visibility.Collapsed;
            ShowBubbleRequested?.Invoke($"网页打开方式已切换为：{mode.DisplayLabel()}");
        }
    }

    private void BrowseCustomBrowser_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择浏览器可执行文件 (.exe)",
            Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            CustomBrowserPathBox.Text = dlg.FileName;
            _config.Data.Settings.CustomBrowserPath = dlg.FileName;
            _config.Data.Settings.BrowserMode = ExternalBrowserMode.Custom;
            _config.Save();
            ShowBubbleRequested?.Invoke($"已设置自定义浏览器：{Path.GetFileName(dlg.FileName)}");
        }
    }

    private void SaveCustomBrowser_Click(object sender, RoutedEventArgs e)
    {
        var p = (CustomBrowserPathBox.Text ?? "").Trim().Trim('"');
        if (!string.IsNullOrEmpty(p) && !File.Exists(p))
        {
            ShowBubbleRequested?.Invoke("指定路径文件不存在，请检查路径");
            return;
        }
        _config.Data.Settings.CustomBrowserPath = p;
        _config.Save();
        ShowBubbleRequested?.Invoke("已保存自定义浏览器路径");
    }

    private void OpenComfyInBrowser_Click(object sender, RoutedEventArgs e)
    {
        var active = _config.ActiveProfile;
        var url = active != null && !string.IsNullOrWhiteSpace(active.BaseUrl)
            ? ConfigStore.NormalizeUrl(active.BaseUrl)
            : "http://127.0.0.1:8188";
        var res = BrowserLauncherService.OpenUrl(
            url,
            _config.Data.Settings,
            Window.GetWindow(this),
            active?.TrustSelfSignedSsl == true);
        ShowBubbleRequested?.Invoke(res.Message);
    }

    private void SyncGalleryBodiesVisibility()
    {
        LocalConfigBody.Visibility = EnableLocalCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SmbConfigBody.Visibility = EnableSmbCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FtpConfigBody.Visibility = EnableFtpCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WebDavConfigBody.Visibility = EnableWebDavCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePerfModePills(PerformanceMode mode)
    {
        var active = (Style)FindResource("PillButtonActiveStyle");
        var normal = (Style)FindResource("PillButtonStyle");
        PerfQualityBtn.Style = mode == PerformanceMode.Quality ? active : normal;
        PerfBalancedBtn.Style = mode == PerformanceMode.Balanced ? active : normal;
        PerfTurboBtn.Style = mode == PerformanceMode.Turbo ? active : normal;
        PerfModeDescText.Text = mode switch
        {
            PerformanceMode.Turbo => "极速模式：画布降至 0.78× 分辨率（文字清晰可读）、永久直线连线、关闭高斯阴影与毛玻璃、激进 LOD 简化，并在平移缩放期间隐藏连线与 DOM 控件，专治 100~300+ 节点超复杂工作流卡顿。",
            PerformanceMode.Balanced => "流畅平衡：高分屏画布锁定 1.0×、关闭 Canvas2D 高斯阴影与背景网格贴图、禁用浮层毛玻璃模糊、平移缩放时切换直线并加速，兼顾清晰度与高帧率。",
            _ => "画质优先：保留 ComfyUI 原生高分屏渲染与贝塞尔曲线连线，仅开启底层 GPU 硬件加速与切页后台休眠。"
        };
    }

    private void UpdateAuthFieldsVisibility(string tag)
    {
        if (SrvBasicGrid == null || SrvBearerPanel == null) return;
        SrvBasicGrid.Visibility = tag == "Basic" ? Visibility.Visible : Visibility.Collapsed;
        SrvBearerPanel.Visibility = tag == "Bearer" ? Visibility.Visible : Visibility.Collapsed;
    }

    private GallerySourceConfig BuildGalleryDraft()
    {
        var cur = _config.Data.Settings.GalleryConfig;
        var localPath = LocalFolderBox.Text.Trim();
        var folders = (cur.LocalFolders ?? new List<string>()).ToList();
        if (!string.IsNullOrWhiteSpace(localPath) &&
            !folders.Any(p => string.Equals(p, localPath, StringComparison.OrdinalIgnoreCase)))
        {
            folders.Add(localPath);
        }
        var draft = new GallerySourceConfig
        {
            SourceType = cur.SourceType,
            EnableComfyHistory = EnableHistoryCheck.IsChecked == true,
            EnableLocalFolder = EnableLocalCheck.IsChecked == true,
            EnableSmb = EnableSmbCheck.IsChecked == true,
            EnableFtp = EnableFtpCheck.IsChecked == true,
            EnableWebDav = EnableWebDavCheck.IsChecked == true,
            LocalFolderPath = localPath,
            LocalFolders = folders,
            SmbHost = SmbHostBox.Text.Trim(),
            SmbPort = int.TryParse(SmbPortBox.Text.Trim(), out var sp) && sp is >= 1 and <= 65535 ? sp : 445,
            SmbShare = SmbShareBox.Text.Trim(),
            SmbPath = SmbPathBox.Text.Trim(),
            SmbUsername = SmbUserBox.Text.Trim(),
            SmbPassword = SmbPassBox.Password,
            SmbDomain = "",
            FtpHost = FtpHostBox.Text.Trim(),
            FtpPort = int.TryParse(FtpPortBox.Text.Trim(), out var fp) && fp is >= 1 and <= 65535 ? fp : 21,
            FtpPath = string.IsNullOrWhiteSpace(FtpPathBox.Text) ? "/" : FtpPathBox.Text.Trim(),
            FtpUsername = string.IsNullOrWhiteSpace(FtpUserBox.Text) ? "anonymous" : FtpUserBox.Text.Trim(),
            FtpPassword = FtpPassBox.Password,
            FtpPassiveMode = FtpPassiveCheck.IsChecked == true,
            WebDavUrl = WebDavUrlBox.Text.Trim(),
            WebDavPath = WebDavPathBox.Text.Trim(),
            WebDavUsername = WebDavUserBox.Text.Trim(),
            WebDavPassword = WebDavPassBox.Password,
            WebDavTrustSelfSignedSsl = WebDavSslCheck.IsChecked == true
        };
        var resolved = draft.ResolvedActiveSource();
        if (resolved.HasValue) draft.SourceType = resolved.Value;
        return draft;
    }

    // --- Event Handlers ---
    private void OpenAppLibrary_Click(object sender, RoutedEventArgs e) => OpenAppLibraryRequested?.Invoke();
    private void ToggleAppMode_Click(object sender, RoutedEventArgs e) => ToggleAppModeRequested?.Invoke();
    private void ReloadWorkspace_Click(object sender, RoutedEventArgs e) => ReloadWorkspaceRequested?.Invoke();
    private void ToggleFullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreenRequested?.Invoke();

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<ThemeMode>(tag, out var mode))
        {
            _config.Data.Settings.ThemeMode = mode;
            _config.Save();
            UpdateThemePills(mode);
            ThemeChanged?.Invoke(mode);
        }
    }

    private void SettingToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var s = _config.Data.Settings;
        s.AppModeAutoSwitchOutput = AutoSwitchOutputCheck.IsChecked == true;
        s.AutoSwitchAfterLoraSend = AutoSwitchAfterLoraCheck.IsChecked == true;
        s.PreferAppModeOnLoad = PreferAppModeCheck.IsChecked == true;
        _config.Save();
        AutoSwitchOutputChanged?.Invoke(s.AppModeAutoSwitchOutput);
    }

    private void PerfMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<PerformanceMode>(tag, out var mode))
        {
            _config.Data.Settings.PerformanceMode = mode;
            _config.Save();
            UpdatePerfModePills(mode);
            PerformanceSettingsChanged?.Invoke();
            ShowBubbleRequested?.Invoke($"已切换节点图性能模式：{mode.DisplayLabel()}");
        }
    }

    private void PerfToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var s = _config.Data.Settings;
        s.HideDomWidgetsOnPan = HideDomOnPanCheck.IsChecked == true;
        s.ShowFpsHud = ShowFpsHudCheck.IsChecked == true;
        _config.Save();
        PerformanceSettingsChanged?.Invoke();
    }

    private void NewServer_Click(object sender, RoutedEventArgs e) => ResetEditorForNew();

    private void SrvAuthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var tag = (SrvAuthCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "None";
        UpdateAuthFieldsVisibility(tag);
    }

    private async void TestServer_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildServerDraft();
        SrvTestBtn.IsEnabled = false;
        SrvTestBtn.Content = "测试中...";
        try
        {
            var res = await _comfyApi.TestConnectionAsync(draft);
            SrvTestStatus.Visibility = Visibility.Visible;
            if (res.Success)
            {
                var gpu = !string.IsNullOrEmpty(res.GpuName) ? $" · {res.GpuName}" : "";
                var lm = res.LoraManagerAvailable ? " · LoRA Manager 正常" : " · 未检测到 /loras";
                SrvTestStatus.Text = $"✓ 连接成功 ({res.LatencyMs} ms){gpu}{lm}";
                SrvTestStatus.Foreground = (Brush)FindResource("SuccessBrush");
            }
            else
            {
                SrvTestStatus.Text = $"✕ {res.ErrorMessage}";
                SrvTestStatus.Foreground = (Brush)FindResource("DangerBrush");
            }
        }
        finally
        {
            SrvTestBtn.IsEnabled = true;
            SrvTestBtn.Content = "测试连接";
        }
    }

    private void SaveServer_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildServerDraft();
        if (string.IsNullOrWhiteSpace(draft.BaseUrl))
        {
            ShowBubbleRequested?.Invoke("请输入有效的服务器 URL");
            return;
        }
        _config.UpsertProfile(draft, makeActive: true);
        LoadFromConfig();
        ActiveProfileChanged?.Invoke(draft);
        ShowBubbleRequested?.Invoke($"已保存并连接到 {draft.Name}");
    }

    private void DeleteServer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_editingProfileId) || _config.Data.Profiles.Count <= 1) return;
        _config.DeleteProfile(_editingProfileId);
        LoadFromConfig();
        if (_config.ActiveProfile != null) ActiveProfileChanged?.Invoke(_config.ActiveProfile);
        ShowBubbleRequested?.Invoke("已删除该服务器配置");
    }

    private async void TestSmb_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildGalleryDraft();
        TestSmbBtn.IsEnabled = false;
        TestSmbBtn.Content = "测试中...";
        try
        {
            var msg = await _remoteGallery.TestSmbAsync(draft);
            SmbStatusText.Text = $"✓ {msg}";
            SmbStatusText.Foreground = (Brush)FindResource("SuccessBrush");
            SmbStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SmbStatusText.Text = $"✕ {ex.Message}";
            SmbStatusText.Foreground = (Brush)FindResource("DangerBrush");
            SmbStatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            TestSmbBtn.IsEnabled = true;
            TestSmbBtn.Content = "测试 SMB";
        }
    }

    private async void TestFtp_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildGalleryDraft();
        TestFtpBtn.IsEnabled = false;
        TestFtpBtn.Content = "测试中...";
        try
        {
            var msg = await _remoteGallery.TestFtpAsync(draft);
            FtpStatusText.Text = $"✓ {msg}";
            FtpStatusText.Foreground = (Brush)FindResource("SuccessBrush");
            FtpStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            FtpStatusText.Text = $"✕ {ex.Message}";
            FtpStatusText.Foreground = (Brush)FindResource("DangerBrush");
            FtpStatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            TestFtpBtn.IsEnabled = true;
            TestFtpBtn.Content = "测试 FTP";
        }
    }

    private void BrowseLocalFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择本地画廊文件夹",
            InitialDirectory = Directory.Exists(LocalFolderBox.Text.Trim()) ? LocalFolderBox.Text.Trim() : ""
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            LocalFolderBox.Text = dlg.FolderName;
        }
    }

    private void GallerySourceToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        SyncGalleryBodiesVisibility();
        _config.Data.Settings.GalleryConfig = BuildGalleryDraft();
        _config.Save();
        GalleryConfigSaved?.Invoke();
    }

    private async void TestWebDav_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildGalleryDraft();
        TestWebDavBtn.IsEnabled = false;
        TestWebDavBtn.Content = "测试中...";
        try
        {
            var msg = await _remoteGallery.TestWebDavAsync(draft);
            WebDavStatusText.Text = $"✓ {msg}";
            WebDavStatusText.Foreground = (Brush)FindResource("SuccessBrush");
            WebDavStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            WebDavStatusText.Text = $"✕ {ex.Message}";
            WebDavStatusText.Foreground = (Brush)FindResource("DangerBrush");
            WebDavStatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            TestWebDavBtn.IsEnabled = true;
            TestWebDavBtn.Content = "测试 WebDAV";
        }
    }

    private void SaveGalleryConfig_Click(object sender, RoutedEventArgs e)
    {
        _config.Data.Settings.GalleryConfig = BuildGalleryDraft();
        _config.Save();
        GalleryConfigSaved?.Invoke();
        ShowBubbleRequested?.Invoke("已保存画廊数据源配置");
    }
}
