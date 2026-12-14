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
    private string _activeL1 = "Workspace";
    private string _activeL2 = "Performance";

    public event Action? OpenAppLibraryRequested;
    public Func<string, System.Threading.Tasks.Task<CacheReport>>? FastStartAction { get; set; }
    public event Action? TrayModeChanged;
    public event Action? ToggleAppModeRequested;
    public event Action? ReloadWorkspaceRequested;
    public event Action? ToggleFullscreenRequested;
    public event Action<ThemeMode>? ThemeChanged;
    public event Action<bool>? AutoSwitchOutputChanged;
    public event Action? PerformanceSettingsChanged;
    public event Action<ServerProfile>? ActiveProfileChanged;
    public event Action? GalleryConfigSaved;
    public event Action<string>? ShowBubbleRequested;
    public event Action<UpdateCheckResult>? OpenOtaUpgradeRequested;
    private readonly UpdateService _updateService = new();
    private UpdateCheckResult? _latestUpdateResult;

    public SettingsView(ConfigStore config, ComfyApiService comfyApi, RemoteGalleryService remoteGallery)
    {
        InitializeComponent();
        _config = config;
        _comfyApi = comfyApi;
        _remoteGallery = remoteGallery;
        LoadFromConfig();
        SelectCategory("Workspace", "Performance");
    }

    public void LoadFromConfig()
    {
        _suppressEvents = true;
        try
        {
            var s = _config.Data.Settings;
            FastStartCheck.IsChecked = s.BackendConfig.ExitBehavior == BackendExitBehavior.MinimizeToTray;
            if (IsVisible && _activeL2 == "FastStart") _ = CacheActionAsync("status");
            AutoSwitchOutputCheck.IsChecked = s.AppModeAutoSwitchOutput;
            AutoSwitchAfterLoraCheck.IsChecked = s.AutoSwitchAfterLoraSend;
            PreferAppModeCheck.IsChecked = s.PreferAppModeOnLoad;
            HideDomOnPanCheck.IsChecked = s.HideDomWidgetsOnPan;
            ShowFpsHudCheck.IsChecked = s.ShowFpsHud;
            AutoCheckUpdatesCheck.IsChecked = s.AutoCheckUpdates;
            var curVer = UpdateService.GetCurrentVersionString();
            UpdateCurrentVerText.Text = $"当前版本：v{curVer}";
            AboutVersionText.Text = $"ComfyEverywhere v{curVer}";
            UpdatePerfModePills(s.PerformanceMode);
            UpdateThemePills(s.ThemeMode);
            LoadBrowserModeOptions(s.BrowserMode, s.CustomBrowserPath);

            var active = _config.ActiveProfile;
            ActiveServerBadge.Text = active != null ? $"{active.Name} · {active.BaseUrl}" : "未选择服务器";

            if (_editingProfileId != null)
            {
                var found = _config.Data.Profiles.FirstOrDefault(p => p.Id == _editingProfileId);
                if (found != null) PopulateServerEditor(found);
                else if (active != null) PopulateServerEditor(active);
                else ResetEditorForNew();
            }
            else if (active != null)
            {
                PopulateServerEditor(active);
            }
            else
            {
                ResetEditorForNew();
            }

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

            RenderLevel1Directory();
            RenderLevel2Directory();
        }
        finally { _suppressEvents = false; }
    }

    public void ScrollToGalleryConfig()
    {
        var activeSrc = _config.Data.Settings.GalleryConfig.ResolvedActiveSource() ?? GallerySourceType.LocalFolder;
        var l2 = activeSrc switch
        {
            GallerySourceType.ComfyHistory => "GalleryHistory",
            GallerySourceType.LocalFolder => "GalleryLocal",
            GallerySourceType.Smb => "GallerySmb",
            GallerySourceType.Ftp => "GalleryFtp",
            GallerySourceType.WebDav => "GalleryWebDav",
            _ => "GalleryLocal"
        };
        SelectCategory("Gallery", l2);
    }

    // ==================== Multi-Level Miller Column Navigation ====================

    private void SelectCategory(string l1Key, string? l2Key = null)
    {
        _activeL1 = l1Key;
        if (!string.IsNullOrEmpty(l2Key))
        {
            _activeL2 = l2Key;
        }
        else
        {
            _activeL2 = l1Key switch
            {
                "Workspace" => "Performance",
                "Appearance" => "Theme",
                "Servers" => _config.ActiveProfile != null ? $"Server:{_config.ActiveProfile.Id}" : "Server:NEW",
                "Gallery" => "GalleryLocal",
                "Developer" => "AppUpdate",
                _ => "Performance"
            };
        }

        RenderLevel1Directory();
        RenderLevel2Directory();
        ActivateDetailPane(_activeL2);
    }

    private void RenderLevel1Directory()
    {
        Level1ListHost.Children.Clear();
        var s = _config.Data.Settings;
        var enabledGalleryCount = s.GalleryConfig.EnabledSources().Count;

        var items = new (string Key, string Icon, string Title, string Sub, string Badge)[]
        {
            ("Workspace", "\uE80A", "工作台与性能", "快捷控制 · 加速引擎", s.PerformanceMode.DisplayLabel()),
            ("Appearance", "\uE790", "外观与交互", "主题 · 联动 · 浏览器", s.ThemeMode == ThemeMode.Light ? "亮色" : "暗色"),
            ("Servers", "\uE774", "服务器连接", "ComfyUI 多端配置", $"{_config.Data.Profiles.Count} 台"),
            ("Gallery", "\uEB9F", "画廊数据源", "本地与远程图库", $"{enabledGalleryCount} 开启"),
            ("Developer", "\uE943", "更新与开发", "OTA 升级 · 插件文档", $"v{UpdateService.GetCurrentVersionString()}")
        };

        foreach (var it in items)
        {
            bool active = _activeL1 == it.Key;
            var btn = BuildDirectoryButton(it.Icon, it.Title, it.Sub, it.Badge, active);
            var targetKey = it.Key;
            btn.Click += (_, _) => SelectCategory(targetKey);
            Level1ListHost.Children.Add(btn);
        }
    }

    private void RenderLevel2Directory()
    {
        Level2ListHost.Children.Clear();
        Level2AddServerBtn.Visibility = _activeL1 == "Servers" ? Visibility.Visible : Visibility.Collapsed;

        var s = _config.Data.Settings;
        var g = s.GalleryConfig;

        switch (_activeL1)
        {
            case "Workspace":
                Level2HeaderTitle.Text = "工作台与性能";
                AddL2Item("Performance", "\uE945", "节点图性能加速引擎", "百节点防卡顿与帧率调优", s.PerformanceMode.DisplayLabel());
                AddL2Item("FastStart", "\uE945", "极速启动", "托盘唤回与节点缓存", s.BackendConfig.ExitBehavior == BackendExitBehavior.MinimizeToTray ? "常驻" : "");
                AddL2Item("WorkspaceControls", "\uE80A", "工作台快捷控制", "应用库、视图切换与全屏", "");
                break;

            case "Appearance":
                Level2HeaderTitle.Text = "外观与交互";
                AddL2Item("Theme", "\uE793", "软件主题颜色", "暗色与亮色双套主题", s.ThemeMode == ThemeMode.Light ? "亮色" : "暗色");
                AddL2Item("Interaction", "\uE8AB", "工作台与 LoRA 联动", "应用模式自动跳转偏好", "");
                AddL2Item("Browser", "\uE774", "外部链接打开方式", "内置浏览器或系统浏览器", s.BrowserMode.ToString());
                break;

            case "Servers":
                Level2HeaderTitle.Text = "服务器列表";
                var activeId = _config.ActiveProfile?.Id;
                foreach (var prof in _config.Data.Profiles)
                {
                    bool isCur = prof.Id == activeId;
                    var key = $"Server:{prof.Id}";
                    var badge = isCur ? "当前" : (prof.LastLatencyMs.HasValue ? $"{prof.LastLatencyMs}ms" : "");
                    var profCopy = prof;
                    AddL2Item(key, isCur ? "\uEA3B" : "\uEA3A", prof.Name, prof.BaseUrl, badge, () =>
                    {
                        PopulateServerEditor(profCopy);
                        _activeL2 = key;
                        RenderLevel2Directory();
                        ActivateDetailPane(key);
                    });
                }
                if (_activeL2 == "Server:NEW")
                {
                    AddL2Item("Server:NEW", "\uE710", "新增服务器配置", "填写 URL 与认证信息", "草稿");
                }
                break;

            case "Gallery":
                Level2HeaderTitle.Text = "画廊数据源";
                AddL2Item("GalleryHistory", "\uE81C", "ComfyUI 历史画廊", "直读服务器 /history", g.EnableComfyHistory ? "已开启" : "关闭");
                AddL2Item("GalleryLocal", "\uE8B7", "本地文件夹画廊", "电脑本地图片库管理", g.EnableLocalFolder ? "已开启" : "关闭");
                AddL2Item("GallerySmb", "\uE968", "SMB 网络共享", "局域网 / FRP 共享目录", g.EnableSmb ? "已开启" : "关闭");
                AddL2Item("GalleryFtp", "\uE839", "FTP 远程目录", "支持 UTF-8 与 PASV", g.EnableFtp ? "已开启" : "关闭");
                AddL2Item("GalleryWebDav", "\uE753", "WebDAV 网盘 / NAS", "Alist / 群晖 / PikPak", g.EnableWebDav ? "已开启" : "关闭");
                break;

            case "Developer":
                Level2HeaderTitle.Text = "更新与开发";
                AddL2Item("AppUpdate", "\uE895", "软件更新 (OTA)", "自动检测 GitHub 并在线升级", s.AutoCheckUpdates ? "自动" : "手动");
                AddL2Item("DevDocs", "\uE82D", "插件开发文档与 Skill", "社区扩展指南与版本主页", $"v{UpdateService.GetCurrentVersionString()}");
                break;
        }
    }

    private void AddL2Item(string key, string icon, string title, string sub, string badge, Action? customClick = null)
    {
        bool active = _activeL2 == key;
        var btn = BuildDirectoryButton(icon, title, sub, badge, active);
        btn.Click += (_, _) =>
        {
            if (customClick != null)
            {
                customClick();
            }
            else
            {
                _activeL2 = key;
                RenderLevel2Directory();
                ActivateDetailPane(key);
            }
        };
        Level2ListHost.Children.Add(btn);
    }

    private Button BuildDirectoryButton(string icon, string title, string sub, string badge, bool isActive)
    {
        var btn = new Button
        {
            Style = (Style)FindResource(isActive ? "DirNavItemActiveStyle" : "DirNavItemStyle")
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(23) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconTb = new TextBlock
        {
            Text = icon,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        iconTb.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "AccentPrimaryBrush" : "TextSecondaryBrush");
        Grid.SetColumn(iconTb, 0);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var titleTb = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleTb.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "AccentPrimaryBrush" : "TextPrimaryBrush");
        textStack.Children.Add(titleTb);

        if (!string.IsNullOrEmpty(sub))
        {
            var subTb = new TextBlock
            {
                Text = sub,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            textStack.Children.Add(subTb);
        }
        Grid.SetColumn(textStack, 1);

        if (!string.IsNullOrEmpty(badge))
        {
            var pill = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            pill.SetResourceReference(Border.BackgroundProperty, isActive ? "BgSurfaceBrush" : "BgElevatedBrush");
            var pillTxt = new TextBlock { Text = badge, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            pillTxt.SetResourceReference(TextBlock.ForegroundProperty,
                badge is "已开启" or "当前" ? "SuccessBrush" : (isActive ? "AccentPrimaryBrush" : "TextSecondaryBrush"));
            pill.Child = pillTxt;
            Grid.SetColumn(pill, 2);
            grid.Children.Add(pill);
            // Keep titles legible when the window is too narrow for two columns of badges.
            grid.SizeChanged += (_, _) =>
                pill.Visibility = grid.ActualWidth >= 218 ? Visibility.Visible : Visibility.Collapsed;
        }

        grid.Children.Add(iconTb);
        grid.Children.Add(textStack);
        btn.ToolTip = string.IsNullOrEmpty(badge) ? title : $"{title} · {badge}";
        btn.Content = grid;
        return btn;
    }

    private void ActivateDetailPane(string l2Key)
    {
        PaneWorkspaceControls.Visibility = Visibility.Collapsed;
        PaneFastStart.Visibility = Visibility.Collapsed;
        PanePerformance.Visibility = Visibility.Collapsed;
        PaneTheme.Visibility = Visibility.Collapsed;
        PaneInteraction.Visibility = Visibility.Collapsed;
        PaneBrowser.Visibility = Visibility.Collapsed;
        PaneServerEditor.Visibility = Visibility.Collapsed;
        PaneGalleryHistory.Visibility = Visibility.Collapsed;
        PaneGalleryLocal.Visibility = Visibility.Collapsed;
        PaneGallerySmb.Visibility = Visibility.Collapsed;
        PaneGalleryFtp.Visibility = Visibility.Collapsed;
        PaneGalleryWebDav.Visibility = Visibility.Collapsed;
        PaneAppUpdate.Visibility = Visibility.Collapsed;
        PaneDeveloperDocs.Visibility = Visibility.Collapsed;

        if (l2Key.StartsWith("Server:", StringComparison.Ordinal))
        {
            PaneServerEditor.Visibility = Visibility.Visible;
            var id = l2Key["Server:".Length..];
            var prof = _config.Data.Profiles.FirstOrDefault(p => p.Id == id);
            if (prof != null) PopulateServerEditor(prof);
            else ResetEditorForNew();
            SetDetailHeader("服务器连接", prof?.Name ?? "新增服务器", "配置服务器 URL、认证方式与自定义请求头，支持一键测试延迟与 LoRA Manager 连通性。");
            return;
        }

        switch (l2Key)
        {
            case "WorkspaceControls":
                PaneWorkspaceControls.Visibility = Visibility.Visible;
                SetDetailHeader("工作台与性能", "工作台快捷控制", "快速访问 ComfyUI 应用库、切换应用/节点模式、刷新工作台或进入全屏沉浸视图。");
                break;
            case "FastStart":
                PaneFastStart.Visibility = Visibility.Visible;
                SetDetailHeader("工作台与性能", "极速启动", "保留当前工作流，再次打开时直接回到上次的位置。");
                _ = CacheActionAsync("status");
                break;
            case "Performance":
                PanePerformance.Visibility = Visibility.Visible;
                SetDetailHeader("工作台与性能", "节点图性能加速引擎", "针对 100~300+ 节点超复杂工作流优化 Canvas 渲染分辨率、连线样式与拖拽帧率。");
                break;
            case "Theme":
                PaneTheme.Visibility = Visibility.Visible;
                SetDetailHeader("外观与交互", "软件主题颜色", "即时切换全局暗色 / 亮色主题，所有页面与弹窗统一适配。");
                break;
            case "Interaction":
                PaneInteraction.Visibility = Visibility.Visible;
                SetDetailHeader("外观与交互", "工作台与 LoRA 联动", "自定义应用模式自动切页、发送 LoRA 后自动切换等流畅交互细节。");
                break;
            case "Browser":
                PaneBrowser.Visibility = Visibility.Visible;
                SetDetailHeader("外观与交互", "外部链接打开方式", "设置点击工作台或 LoRA 管理器中的 CivitAI / GitHub 链接时调用的浏览器。");
                break;
            case "GalleryHistory":
                PaneGalleryHistory.Visibility = Visibility.Visible;
                SetDetailHeader("画廊数据源", "ComfyUI 历史画廊", "直读 ComfyUI 服务器历史记录，零本地磁盘缓存查看成图及生成参数。");
                break;
            case "GalleryLocal":
                PaneGalleryLocal.Visibility = Visibility.Visible;
                SetDetailHeader("画廊数据源", "本地文件夹画廊", "连接本机图片目录，支持画廊内新建文件夹、重命名、批量移动与删除。");
                break;
            case "GallerySmb":
                PaneGallerySmb.Visibility = Visibility.Visible;
                SetDetailHeader("画廊数据源", "SMB 网络共享", "通过 SMB2/SMB3 协议连接局域网共享或 FRP 穿透目录，支持读写文件管理。");
                break;
            case "GalleryFtp":
                PaneGalleryFtp.Visibility = Visibility.Visible;
                SetDetailHeader("画廊数据源", "FTP 远程目录", "支持 UTF-8 中文目录与 PASV 被动模式，远程流式浏览并管理文件。");
                break;
            case "GalleryWebDav":
                PaneGalleryWebDav.Visibility = Visibility.Visible;
                SetDetailHeader("画廊数据源", "WebDAV 网盘 / NAS", "兼容 Alist、群晖 NAS、Nextcloud 与 PikPak，支持 TLS 1.2 自动回退与文件管理。");
                break;
            case "AppUpdate":
                PaneAppUpdate.Visibility = Visibility.Visible;
                SetDetailHeader("更新与开发", "软件更新 (OTA)", "自动检测 GitHub 仓库最新版本并在软件内直接下载升级，也可随时关闭自动检测。");
                break;
            default:
                PaneDeveloperDocs.Visibility = Visibility.Visible;
                SetDetailHeader("更新与开发", "插件开发文档与 Agent Skill", "查看 ComfyEverywhere 版本信息、社区插件开发指南与 AI Agent Skill。");
                break;
        }
    }

    private void SetDetailHeader(string l1Title, string l2Title, string desc)
    {
        BreadcrumbText.Text = $"{l1Title}  ›  {l2Title}";
        DetailTitleText.Text = l2Title;
        DetailDescText.Text = desc;
    }

    // ==================== Server Profile Editor ====================

    private void PopulateServerEditor(ServerProfile p)
    {
        _editingProfileId = p.Id;
        bool isActive = p.Id == _config.ActiveProfile?.Id;
        ServerEditorHeader.Text = isActive ? $"● {p.Name}（当前使用）" : $"编辑服务器：{p.Name}";
        SrvSetActiveBtn.Visibility = isActive ? Visibility.Collapsed : Visibility.Visible;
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
        SrvSetActiveBtn.Visibility = Visibility.Collapsed;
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
            RenderLevel2Directory();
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

    private void OpenLinkTag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url && !string.IsNullOrWhiteSpace(url))
        {
            var res = BrowserLauncherService.OpenUrl(url, _config.Data.Settings, Window.GetWindow(this), false);
            if (!res.Ok) ShowBubbleRequested?.Invoke(res.Message);
        }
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

    // ==================== Event Handlers ====================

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
            RenderLevel1Directory();
            RenderLevel2Directory();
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

    private void FastStart_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var enabled = FastStartCheck.IsChecked == true;
        _config.Data.Settings.BackendConfig.ExitBehavior = enabled
            ? BackendExitBehavior.MinimizeToTray : BackendExitBehavior.Ask;
        _config.Save();
        TrayModeChanged?.Invoke();
        RenderLevel2Directory();
        ShowBubbleRequested?.Invoke(enabled ? "关闭窗口时会保留工作台" : "关闭窗口时将询问退出方式");
    }

    private async void CacheAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string action }) await CacheActionAsync(action);
    }

    private async System.Threading.Tasks.Task CacheActionAsync(string action)
    {
        if (FastStartAction == null || !CacheActions.IsEnabled) return;
        CacheActions.IsEnabled = false;
        CacheStatusText.Text = action switch {
            "resume" => "正在同步变更…",
            "refresh" => "正在重新读取全部节点…",
            _ => "正在检查本机插件…"
        };
        CacheStatsText.Text = "";
        try
        {
            var report = await FastStartAction(action);
            CacheStatusText.Text = report.Message;
            CacheStatsText.Text = report.Details;
            CacheToggleButton.Content = report.Enabled ? "暂停缓存" : "启用缓存";
            CacheToggleButton.Tag = report.Enabled ? "disable" : "enable";
            CacheToggleButton.IsEnabled = report.Available;
            CacheSyncButton.IsEnabled = report.CanSync;
            CacheClearButton.IsEnabled = CacheRebuildButton.IsEnabled = report.Available && report.Enabled;
        }
        finally { CacheActions.IsEnabled = true; }
    }

    private void PerfMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<PerformanceMode>(tag, out var mode))
        {
            _config.Data.Settings.PerformanceMode = mode;
            _config.Save();
            UpdatePerfModePills(mode);
            PerformanceSettingsChanged?.Invoke();
            RenderLevel1Directory();
            RenderLevel2Directory();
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

    private void NewServer_Click(object sender, RoutedEventArgs e)
    {
        ResetEditorForNew();
        _activeL2 = "Server:NEW";
        RenderLevel2Directory();
        ActivateDetailPane(_activeL2);
    }

    private void SwitchToEditingServer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_editingProfileId)) return;
        var target = _config.Data.Profiles.FirstOrDefault(p => p.Id == _editingProfileId);
        if (target == null) return;
        _config.SetActiveProfile(target.Id);
        LoadFromConfig();
        ActiveProfileChanged?.Invoke(target);
        ShowBubbleRequested?.Invoke($"已切换到 {target.Name}");
    }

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
        _editingProfileId = draft.Id;
        _activeL2 = $"Server:{draft.Id}";
        LoadFromConfig();
        ActiveProfileChanged?.Invoke(draft);
        ShowBubbleRequested?.Invoke($"已保存并连接到 {draft.Name}");
    }

    private void DeleteServer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_editingProfileId) || _config.Data.Profiles.Count <= 1) return;
        _config.DeleteProfile(_editingProfileId);
        _editingProfileId = _config.ActiveProfile?.Id;
        _activeL2 = _editingProfileId != null ? $"Server:{_editingProfileId}" : "Server:NEW";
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
        RenderLevel1Directory();
        RenderLevel2Directory();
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
        RenderLevel1Directory();
        RenderLevel2Directory();
        GalleryConfigSaved?.Invoke();
        ShowBubbleRequested?.Invoke("已保存画廊数据源配置");
    }

    private void AutoCheckUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        _config.Data.Settings.AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true;
        _config.Save();
        RenderLevel2Directory();
        ShowBubbleRequested?.Invoke(_config.Data.Settings.AutoCheckUpdates
            ? "已开启启动时自动检测更新"
            : "已关闭自动检测更新（您仍可随时手动检查）");
    }

    private async void CheckUpdateNow_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateNowBtn.IsEnabled = false;
        CheckUpdateNowBtn.Content = "检测中...";
        UpdateStatusLineText.Text = "正在连接 GitHub Releases 检查最新版本...";
        try
        {
            var res = await _updateService.CheckForUpdateAsync();
            _latestUpdateResult = res;
            if (!res.Success)
            {
                UpdateStatusLineText.Text = res.ErrorMessage ?? "检测更新失败";
                UpdateAvailableCard.Visibility = Visibility.Collapsed;
                ShowBubbleRequested?.Invoke(UpdateStatusLineText.Text);
                return;
            }
            if (res.HasUpdate)
            {
                UpdateStatusLineText.Text = $"发现新版本 v{res.LatestVersion}（当前 v{res.CurrentVersion}）";
                UpdateLatestTitleText.Text = $"发现新版本：{res.ReleaseName} ({res.AssetSizeFormatted})";
                SettingsReleaseNotesBox.Text = res.ReleaseNotes;
                UpdateAvailableCard.Visibility = Visibility.Visible;
                ShowBubbleRequested?.Invoke($"发现新版本 v{res.LatestVersion}，可立即在线升级");
            }
            else
            {
                UpdateStatusLineText.Text = $"当前 v{res.CurrentVersion} 已是最新版本（GitHub 最新：v{res.LatestVersion}）";
                UpdateAvailableCard.Visibility = Visibility.Collapsed;
                ShowBubbleRequested?.Invoke("当前已是最新版本");
            }
        }
        finally
        {
            CheckUpdateNowBtn.IsEnabled = true;
            CheckUpdateNowBtn.Content = "🔍 立即检查更新";
        }
    }

    private void StartUpgradeFromSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateResult != null && _latestUpdateResult.HasUpdate)
        {
            OpenOtaUpgradeRequested?.Invoke(_latestUpdateResult);
        }
    }
}
