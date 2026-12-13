using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using Microsoft.Win32;

namespace ComfyEverywhere.Views;

public partial class PluginManagerView : UserControl
{
    private readonly ConfigStore _config;
    private readonly PluginManagerService _service;

    private List<InstalledPluginItem> _allInstalled = new();
    private List<MarketPluginItem> _allMarket = new();
    private List<WorkflowMissingPluginItem> _workflowMissing = new();
    private InstalledPluginItem? _versionPickerTarget;

    private CancellationTokenSource? _activeTaskCts;
    private bool _isBusy;
    private bool _initialized;
    private bool _isLoadingUi;
    private bool _marketLoaded;

    public event Action<string>? ShowBubbleRequested;
    public event Action? OpenBackendConfigRequested;
    public event Action<string>? OpenUrlRequested;

    public PluginManagerView(ConfigStore config, PluginManagerService service)
    {
        InitializeComponent();
        _config = config;
        _service = service;
        SyncControlsFromConfig();
    }

    public async Task OnTabActivatedAsync()
    {
        SyncControlsFromConfig();
        if (!_initialized)
        {
            _initialized = true;
            await InitializeAllAsync();
        }
    }

    public void SyncControlsFromConfig()
    {
        _isLoadingUi = true;
        try
        {
            var cfg = _config.Data.Settings.BackendConfig;
            cfg.EnsureDefaults();
            HeaderComfyPathText.Text = string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "未配置路径" : cfg.ComfyRootPath;
            InstalledAutoReqToggle.IsChecked = cfg.AutoInstallRequirements;
            MarketAutoReqToggle.IsChecked = cfg.AutoInstallRequirements;
            NodeNameSearchToggle.IsChecked = cfg.IncludeNodeNameSearch;

            foreach (ComboBoxItem item in MirrorCombo.Items)
            {
                if (item.Tag is string tag && tag == cfg.GitMirror.ToString())
                {
                    MirrorCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isLoadingUi = false;
        }
    }

    private async Task InitializeAllAsync()
    {
        var cfg = _config.Data.Settings.BackendConfig;
        await _service.DetectGitAsync(cfg.ComfyRootPath);
        GitStatusText.Text = _service.IsGitReady ? $"Git 就绪 ({_service.GitVersion.Replace("git version ", "")})" : _service.GitVersion;
        GitStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, _service.IsGitReady ? "SuccessBrush" : "DangerBrush");

        await RefreshCoreInfoAsync();
        await RefreshInstalledPluginsAsync();
        await LoadMarketAsync(forceOnline: false);
    }

    private void SubTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
            SwitchSubTab(tag);
    }

    private void SwitchSubTab(string tab)
    {
        CoreTabGrid.Visibility = tab == "Core" ? Visibility.Visible : Visibility.Collapsed;
        InstalledTabGrid.Visibility = tab == "Installed" ? Visibility.Visible : Visibility.Collapsed;
        MarketTabGrid.Visibility = tab == "Market" ? Visibility.Visible : Visibility.Collapsed;
        WorkflowTabGrid.Visibility = tab == "Workflow" ? Visibility.Visible : Visibility.Collapsed;

        var active = (Style)FindResource("PmSubTabActiveStyle");
        var normal = (Style)FindResource("PmSubTabStyle");
        TabCoreBtn.Style = tab == "Core" ? active : normal;
        TabInstalledBtn.Style = tab == "Installed" ? active : normal;
        TabMarketBtn.Style = tab == "Market" ? active : normal;
        TabWorkflowBtn.Style = tab == "Workflow" ? active : normal;

        if (tab == "Market" && !_marketLoaded)
            _ = LoadMarketAsync(forceOnline: false);
    }

    private void OpenBackendPaths_Click(object sender, RoutedEventArgs e)
    {
        OpenBackendConfigRequested?.Invoke();
    }

    private void OpenPluginRepo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url && !string.IsNullOrWhiteSpace(url))
        {
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                OpenUrlRequested?.Invoke(url);
            }
        }
    }

    // ==================== Task Console Helpers ====================

    private void AppendTaskLog(string line, bool isError = false)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (TaskLogBox.Text.Length > 140_000)
                TaskLogBox.Text = TaskLogBox.Text[^80_000..];
            TaskLogBox.AppendText(line + Environment.NewLine);
            TaskLogBox.ScrollToEnd();
        });
    }

    private void SetLogDrawerOpen(bool open)
    {
        TaskLogBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ToggleLogDrawerBtn.Content = open ? "▼ 收起执行日志" : "▲ 展开执行日志";
    }

    private void ToggleLogDrawerBtn_Click(object sender, RoutedEventArgs e) =>
        SetLogDrawerOpen(TaskLogBox.Visibility != Visibility.Visible);

    private void ClearTaskLog_Click(object sender, RoutedEventArgs e) => TaskLogBox.Clear();

    private void CancelTaskBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTaskCts?.Cancel();
        AppendTaskLog("[用户] 正在中止当前任务...", true);
    }

    private async Task RunBusyTaskAsync(string statusText, bool openDrawer, Func<CancellationToken, Task> work)
    {
        if (_isBusy)
        {
            ShowBubbleRequested?.Invoke("已有插件任务正在执行中，请等待完成或中止");
            return;
        }

        _isBusy = true;
        _activeTaskCts = new CancellationTokenSource();
        TaskStatusText.Text = statusText;
        TaskDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningBrush");
        CancelTaskBtn.Visibility = Visibility.Visible;
        if (openDrawer) SetLogDrawerOpen(true);

        try
        {
            await work(_activeTaskCts.Token);
        }
        catch (OperationCanceledException)
        {
            AppendTaskLog("[任务已中止]");
            ShowBubbleRequested?.Invoke("已中止当前任务");
        }
        catch (Exception ex)
        {
            AppendTaskLog($"[错误] {ex.Message}", true);
            ShowBubbleRequested?.Invoke($"任务失败：{ex.Message}");
        }
        finally
        {
            _isBusy = false;
            CancelTaskBtn.Visibility = Visibility.Collapsed;
            TaskDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
            TaskStatusText.Text = "就绪";
        }
    }

    // ==================== Tab 1: ComfyUI Core ====================

    private async Task RefreshCoreInfoAsync()
    {
        var root = _config.Data.Settings.BackendConfig.ComfyRootPath;
        var info = await _service.GetCoreInfoAsync(root);
        CoreBranchInfoText.Text = $"分支：{info.Branch}";
        CoreHashInfoText.Text = $"版本：{info.ShortHash}";
        CoreDateInfoText.Text = $"提交日期：{info.Date}";

        var commits = await _service.GetCommitHistoryAsync(root, 40);
        CoreCommitsList.ItemsSource = commits;
    }

    private async void CheckCoreBtn_Click(object sender, RoutedEventArgs e)
    {
        var root = _config.Data.Settings.BackendConfig.ComfyRootPath;
        await RunBusyTaskAsync("正在检查 ComfyUI 内核更新...", false, async ct =>
        {
            var res = await _service.CheckRepoUpdateAsync(root, ct);
            CoreStatusBadgeText.Text = res.Summary;
            ShowBubbleRequested?.Invoke($"ComfyUI 内核：{res.Summary}");
        });
    }

    private async void UpdateCoreBtn_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _config.Data.Settings.BackendConfig;
        await RunBusyTaskAsync("正在更新 ComfyUI 内核...", true, async ct =>
        {
            var res = await _service.PullRepoAsync(cfg.ComfyRootPath, cfg.ResolvePythonExecutable(), cfg.AutoInstallRequirements, AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke($"ComfyUI 内核：{res.Message}");
            if (res.Ok) CoreStatusBadgeText.Text = "已是最新";
            await RefreshCoreInfoAsync();
        });
    }

    private async void InstallCoreReqsBtn_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _config.Data.Settings.BackendConfig;
        var req = Path.Combine(cfg.ComfyRootPath, "requirements.txt");
        if (!File.Exists(req))
        {
            ShowBubbleRequested?.Invoke("未找到 ComfyUI requirements.txt");
            return;
        }
        await RunBusyTaskAsync("正在安装 ComfyUI 核心依赖...", true, async ct =>
        {
            var dummy = new InstalledPluginItem { FolderName = "ComfyUI Core", FullPath = cfg.ComfyRootPath };
            var res = await _service.InstallRequirementsAsync(dummy, cfg.ResolvePythonExecutable(), AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke(res.Message);
        });
    }

    private async void CoreCheckoutMaster_Click(object sender, RoutedEventArgs e)
    {
        var root = _config.Data.Settings.BackendConfig.ComfyRootPath;
        await RunBusyTaskAsync("正在切换 ComfyUI 回主分支...", true, async ct =>
        {
            var res = await _service.CheckoutCommitAsync(root, "master", AppendTaskLog, ct);
            if (!res.Ok) res = await _service.CheckoutCommitAsync(root, "main", AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke(res.Message);
            await RefreshCoreInfoAsync();
        });
    }

    private async void CoreCheckoutSelected_Click(object sender, RoutedEventArgs e)
    {
        if (CoreCommitsList.SelectedItem is not GitCommitEntry commit)
        {
            ShowBubbleRequested?.Invoke("请先在列表中选择一个提交版本");
            return;
        }
        var root = _config.Data.Settings.BackendConfig.ComfyRootPath;
        await RunBusyTaskAsync($"正在切换 ComfyUI 至 {commit.ShortHash}...", true, async ct =>
        {
            var res = await _service.CheckoutCommitAsync(root, commit.ShortHash, AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke(res.Message);
            await RefreshCoreInfoAsync();
        });
    }

    // ==================== Tab 2: Installed Plugins ====================

    private async Task RefreshInstalledPluginsAsync()
    {
        var root = _config.Data.Settings.BackendConfig.ComfyRootPath;
        _allInstalled = await _service.ScanInstalledPluginsAsync(root);
        TabInstalledBtn.Content = $"已装插件 ({_allInstalled.Count})";
        ApplyInstalledFilter();
        SyncMarketInstalledFlags();
    }

    private void ApplyInstalledFilter()
    {
        var q = (InstalledSearchBox.Text ?? "").Trim();
        InstalledSearchHint.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        var onlyUpdates = OnlyUpdatesToggle.IsChecked == true;

        var filtered = _allInstalled.Where(p =>
        {
            if (onlyUpdates && !p.HasUpdate) return false;
            if (!string.IsNullOrEmpty(q) &&
                !p.FolderName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !p.RepoUrl.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).ToList();

        InstalledPluginsList.ItemsSource = filtered;
        UpdateSelectedPluginFooter();
    }

    private void InstalledFilter_Changed(object sender, RoutedEventArgs e) => ApplyInstalledFilter();

    private void SelectAllInstalledCheck_Click(object sender, RoutedEventArgs e)
    {
        var check = SelectAllInstalledCheck.IsChecked == true;
        if (InstalledPluginsList.ItemsSource is IEnumerable<InstalledPluginItem> view)
        {
            foreach (var p in view)
                if (p.IsGitRepo) p.IsSelected = check;
        }
    }

    private void InstalledPluginsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectedPluginFooter();
    }

    private void UpdateSelectedPluginFooter()
    {
        var sel = InstalledPluginsList.SelectedItem as InstalledPluginItem;
        if (sel == null)
        {
            SelectedPluginTitleText.Text = "未选中插件（点击上方列表选择要操作的插件）";
            SelectedPluginSubText.Text = $"共 {_allInstalled.Count} 个本地插件（其中 {_allInstalled.Count(x => x.IsGitRepo)} 个 Git 仓库，{_allInstalled.Count(x => x.HasUpdate)} 个有更新）";
            SingleUpdateBtn.IsEnabled = false;
            SwitchVersionBtn.IsEnabled = false;
            InstallReqsBtn.IsEnabled = false;
            ToggleEnableBtn.IsEnabled = false;
            OpenPluginDirBtn.IsEnabled = false;
            UninstallPluginBtn.IsEnabled = false;
            return;
        }

        SelectedPluginTitleText.Text = sel.DisplayName;
        SelectedPluginSubText.Text = $"{sel.FullPath}  ·  {(sel.HasRequirements ? "包含 requirements.txt" : "无独立依赖文件")}";
        SingleUpdateBtn.IsEnabled = sel.IsGitRepo && !sel.IsDisabled;
        SwitchVersionBtn.IsEnabled = sel.IsGitRepo && !sel.IsDisabled;
        InstallReqsBtn.IsEnabled = sel.HasRequirements;
        ToggleEnableBtn.IsEnabled = true;
        ToggleEnableBtn.Content = sel.IsDisabled ? "▶ 启用" : "⏸ 禁用";
        OpenPluginDirBtn.IsEnabled = true;
        UninstallPluginBtn.IsEnabled = true;
    }

    private async void RefreshInstalledBtn_Click(object sender, RoutedEventArgs e)
    {
        await RefreshInstalledPluginsAsync();
        ShowBubbleRequested?.Invoke($"已刷新，共扫描到 {_allInstalled.Count} 个插件");
    }

    private async void CheckAllPluginsBtn_Click(object sender, RoutedEventArgs e)
    {
        var targets = _allInstalled.Where(p => p.IsGitRepo && !p.IsDisabled).ToList();
        if (targets.Count == 0)
        {
            ShowBubbleRequested?.Invoke("没有可检查更新的 Git 插件");
            return;
        }

        await RunBusyTaskAsync($"正在并发检查 {targets.Count} 个插件更新...", false, async ct =>
        {
            int done = 0;
            int hasUpdates = 0;
            using var sem = new SemaphoreSlim(6);
            var tasks = targets.Select(async item =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    item.StatusText = "检查中...";
                    var res = await _service.CheckRepoUpdateAsync(item.FullPath, ct);
                    item.BehindCount = res.BehindCount;
                    if (!res.Ok)
                    {
                        item.StatusKind = PluginStatusKind.Error;
                        item.StatusText = "检查失败";
                    }
                    else if (res.BehindCount > 0)
                    {
                        item.StatusKind = PluginStatusKind.UpdateAvailable;
                        item.StatusText = $"落后 {res.BehindCount} 提交";
                        item.IsSelected = true;
                        Interlocked.Increment(ref hasUpdates);
                    }
                    else
                    {
                        item.StatusKind = PluginStatusKind.UpToDate;
                        item.StatusText = "最新";
                    }
                    var cur = Interlocked.Increment(ref done);
                    _ = Dispatcher.BeginInvoke(() => TaskStatusText.Text = $"检查插件更新进度：{cur}/{targets.Count}");
                }
                finally { sem.Release(); }
            });

            await Task.WhenAll(tasks);
            ApplyInstalledFilter();
            ShowBubbleRequested?.Invoke(hasUpdates > 0
                ? $"检查完成：发现 {hasUpdates} 个插件可更新（已自动勾选）"
                : "检查完成：所有 Git 插件均为最新版本");
        });
    }

    private async void BatchUpdatePluginsBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allInstalled.Where(p => p.IsSelected && p.IsGitRepo && !p.IsDisabled).ToList();
        if (selected.Count == 0)
        {
            ShowBubbleRequested?.Invoke("请先勾选要批量更新的插件");
            return;
        }

        var cfg = _config.Data.Settings.BackendConfig;
        await RunBusyTaskAsync($"正在批量更新 {selected.Count} 个插件...", true, async ct =>
        {
            int okCount = 0;
            for (int i = 0; i < selected.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = selected[i];
                _ = Dispatcher.BeginInvoke(() => TaskStatusText.Text = $"正在更新 ({i + 1}/{selected.Count})：{item.FolderName}");
                var res = await _service.PullRepoAsync(item.FullPath, cfg.ResolvePythonExecutable(), cfg.AutoInstallRequirements, AppendTaskLog, ct);
                if (res.Ok)
                {
                    okCount++;
                    item.StatusKind = PluginStatusKind.UpToDate;
                    item.StatusText = "已更新";
                    item.IsSelected = false;
                }
                else
                {
                    item.StatusKind = PluginStatusKind.Error;
                    item.StatusText = "更新失败";
                }
            }
            await RefreshInstalledPluginsAsync();
            ShowBubbleRequested?.Invoke($"批量更新完成：{okCount}/{selected.Count} 成功（重启 ComfyUI 生效）");
        });
    }

    private async void SingleUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPluginsList.SelectedItem is not InstalledPluginItem item) return;
        var cfg = _config.Data.Settings.BackendConfig;
        await RunBusyTaskAsync($"正在更新 {item.FolderName}...", true, async ct =>
        {
            var res = await _service.PullRepoAsync(item.FullPath, cfg.ResolvePythonExecutable(), cfg.AutoInstallRequirements, AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke($"{item.FolderName}：{res.Message}");
            await RefreshInstalledPluginsAsync();
        });
    }

    private async void SwitchVersionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPluginsList.SelectedItem is not InstalledPluginItem item || !item.IsGitRepo) return;
        _versionPickerTarget = item;
        VersionPickerTitle.Text = $"切换版本 — {item.FolderName}";
        PluginCommitsList.ItemsSource = null;
        VersionPickerOverlay.Visibility = Visibility.Visible;
        var commits = await _service.GetCommitHistoryAsync(item.FullPath, 40);
        PluginCommitsList.ItemsSource = commits;
    }

    private void CloseVersionPicker_Click(object sender, RoutedEventArgs e)
    {
        VersionPickerOverlay.Visibility = Visibility.Collapsed;
    }

    private async void ConfirmPluginCheckout_Click(object sender, RoutedEventArgs e)
    {
        if (_versionPickerTarget == null || PluginCommitsList.SelectedItem is not GitCommitEntry commit)
        {
            ShowBubbleRequested?.Invoke("请先选择一个目标版本提交");
            return;
        }
        var target = _versionPickerTarget;
        VersionPickerOverlay.Visibility = Visibility.Collapsed;
        await RunBusyTaskAsync($"正在切换 {target.FolderName} 至 {commit.ShortHash}...", true, async ct =>
        {
            var res = await _service.CheckoutCommitAsync(target.FullPath, commit.ShortHash, AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke($"{target.FolderName}：{res.Message}");
            await RefreshInstalledPluginsAsync();
        });
    }

    private async void InstallReqsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPluginsList.SelectedItem is not InstalledPluginItem item) return;
        var py = _config.Data.Settings.BackendConfig.ResolvePythonExecutable();
        await RunBusyTaskAsync($"正在安装 {item.FolderName} 依赖...", true, async ct =>
        {
            var res = await _service.InstallRequirementsAsync(item, py, AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke(res.Message);
        });
    }

    private async void ToggleEnableBtn_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPluginsList.SelectedItem is not InstalledPluginItem item) return;
        var res = await _service.TogglePluginEnabledAsync(item, _config.Data.Settings.BackendConfig.ComfyRootPath);
        ShowBubbleRequested?.Invoke(res.Message);
        UpdateSelectedPluginFooter();
    }

    private void OpenPluginDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPluginsList.SelectedItem is not InstalledPluginItem item || !Directory.Exists(item.FullPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.FullPath}\"") { UseShellExecute = true }); }
        catch { }
    }

    private async void UninstallPluginBtn_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPluginsList.SelectedItem is not InstalledPluginItem item) return;
        var confirm = MessageBox.Show(
            $"确定要彻底卸载并删除插件「{item.FolderName}」吗？\n目录：{item.FullPath}",
            "确认卸载插件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        await RunBusyTaskAsync($"正在卸载 {item.FolderName}...", true, async _ =>
        {
            var res = await _service.UninstallPluginAsync(item, AppendTaskLog);
            ShowBubbleRequested?.Invoke(res.Message);
            await RefreshInstalledPluginsAsync();
        });
    }

    // ==================== Tab 3: Official Plugin Market ====================

    private async Task LoadMarketAsync(bool forceOnline)
    {
        MarketStatsText.Text = forceOnline ? "正在从 GitHub 拉取最新官方列表..." : "正在加载插件市场...";
        try
        {
            var cfg = _config.Data.Settings.BackendConfig;
            var (items, sourceNote) = await _service.LoadMarketPluginsAsync(cfg, _allInstalled, forceOnline, CancellationToken.None);
            _allMarket = items;
            _marketLoaded = true;
            TabMarketBtn.Content = $"官方插件市场 ({_allMarket.Count})";
            MarketStatsText.Text = $"{sourceNote} · 共 {_allMarket.Count} 个插件";
            ApplyMarketFilter();
        }
        catch (Exception ex)
        {
            MarketStatsText.Text = $"加载市场失败：{ex.Message}";
        }
    }

    private void SyncMarketInstalledFlags()
    {
        if (_allMarket.Count == 0) return;
        var instUrls = new HashSet<string>(_allInstalled.Select(i => PluginManagerService.NormalizeRepoKey(i.RepoUrl)).Where(k => !string.IsNullOrEmpty(k)), StringComparer.OrdinalIgnoreCase);
        var instFolders = new HashSet<string>(_allInstalled.Select(i => i.FolderName), StringComparer.OrdinalIgnoreCase);
        foreach (var m in _allMarket)
        {
            var key = PluginManagerService.NormalizeRepoKey(m.CloneUrl);
            var folder = PluginManagerService.GuessFolderNameFromUrl(m.CloneUrl);
            m.IsInstalled = (!string.IsNullOrEmpty(key) && instUrls.Contains(key)) ||
                            (!string.IsNullOrEmpty(folder) && instFolders.Contains(folder));
        }
    }

    private void ApplyMarketFilter()
    {
        var q = (MarketSearchBox.Text ?? "").Trim();
        MarketSearchHint.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        var hideInst = HideInstalledToggle.IsChecked == true;
        var searchNodes = NodeNameSearchToggle.IsChecked == true;

        var filtered = _allMarket.Where(m =>
        {
            if (hideInst && m.IsInstalled) return false;
            if (string.IsNullOrEmpty(q)) return true;
            if (m.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
                return true;
            if (searchNodes && m.NodeNames.Any(n => n.Contains(q, StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }).ToList();

        MarketPluginsList.ItemsSource = filtered;
    }

    private void MarketFilter_Changed(object sender, RoutedEventArgs e) => ApplyMarketFilter();

    private void NodeNameSearchToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        _config.Data.Settings.BackendConfig.IncludeNodeNameSearch = NodeNameSearchToggle.IsChecked == true;
        _config.Save();
        ApplyMarketFilter();
    }

    private void AutoReqToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        var enabled = (sender as CheckBox)?.IsChecked == true;
        _config.Data.Settings.BackendConfig.AutoInstallRequirements = enabled;
        _config.Save();
        _isLoadingUi = true;
        InstalledAutoReqToggle.IsChecked = enabled;
        MarketAutoReqToggle.IsChecked = enabled;
        _isLoadingUi = false;
    }

    private void MirrorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        if (MirrorCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<GitMirrorMode>(tag, out var mode))
        {
            _config.Data.Settings.BackendConfig.GitMirror = mode;
            _config.Save();
            ShowBubbleRequested?.Invoke($"已切换 Git 镜像：{item.Content}");
        }
    }

    private async void RefreshMarketOnlineBtn_Click(object sender, RoutedEventArgs e)
    {
        await LoadMarketAsync(forceOnline: true);
        ShowBubbleRequested?.Invoke($"已更新官方市场列表，共 {_allMarket.Count} 个插件");
    }

    private async void InstallMarketItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not MarketPluginItem item) return;
        var cfg = _config.Data.Settings.BackendConfig;
        await RunBusyTaskAsync($"正在安装插件 {item.Title}...", true, async ct =>
        {
            item.IsInstalling = true;
            try
            {
                var res = await _service.InstallPluginFromUrlAsync(cfg, item.CloneUrl, AppendTaskLog, ct);
                ShowBubbleRequested?.Invoke(res.Message);
                if (res.Ok)
                {
                    item.IsInstalled = true;
                    await RefreshInstalledPluginsAsync();
                }
            }
            finally
            {
                item.IsInstalling = false;
            }
        });
    }

    private void CustomGitUrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CustomGitUrlHint.Visibility = string.IsNullOrWhiteSpace(CustomGitUrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void InstallCustomUrlBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = (CustomGitUrlBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(url))
        {
            ShowBubbleRequested?.Invoke("请先输入有效的 GitHub 仓库链接");
            return;
        }
        var cfg = _config.Data.Settings.BackendConfig;
        await RunBusyTaskAsync($"正在从链接安装插件...", true, async ct =>
        {
            var res = await _service.InstallPluginFromUrlAsync(cfg, url, AppendTaskLog, ct);
            ShowBubbleRequested?.Invoke(res.Message);
            if (res.Ok)
            {
                CustomGitUrlBox.Clear();
                await RefreshInstalledPluginsAsync();
            }
        });
    }

    // ==================== Tab 4: Workflow Missing Nodes ====================

    private async void ImportWorkflowJson_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 ComfyUI 工作流 JSON 文件",
            Filter = "ComfyUI 工作流 (*.json)|*.json|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        if (!_marketLoaded) await LoadMarketAsync(forceOnline: false);

        await RunBusyTaskAsync("正在分析工作流节点依赖...", false, async ct =>
        {
            var cfg = _config.Data.Settings.BackendConfig;
            var (missing, totalNodes, usedLive) = await _service.AnalyzeWorkflowFileAsync(
                dlg.FileName, cfg, _allInstalled, _allMarket, ct);

            _workflowMissing = missing;
            WorkflowMissingList.ItemsSource = _workflowMissing;
            var installable = _workflowMissing.Count(m => !m.IsUnknown && !m.IsInstalled);
            InstallWorkflowMissingBtn.IsEnabled = installable > 0;

            var modeText = usedLive ? "已连接运行中的 ComfyUI 精确校验" : "离线映射库校验";
            WorkflowScanSummaryText.Text =
                $"文件：{Path.GetFileName(dlg.FileName)} · 共 {totalNodes} 种节点（{modeText}）· 发现 {installable} 个可一键安装的缺失插件包";
            ShowBubbleRequested?.Invoke(installable > 0
                ? $"识别到 {installable} 个缺失插件包"
                : "太棒了！该工作流未发现缺失的已知自定义插件");
        });
    }

    private async void InstallWorkflowMissingBtn_Click(object sender, RoutedEventArgs e)
    {
        var toInstall = _workflowMissing.Where(m => m.IsSelected && !m.IsUnknown && !m.IsInstalled && !string.IsNullOrWhiteSpace(m.CloneUrl)).ToList();
        if (toInstall.Count == 0)
        {
            ShowBubbleRequested?.Invoke("没有勾选需要安装的缺失插件");
            return;
        }

        var cfg = _config.Data.Settings.BackendConfig;
        await RunBusyTaskAsync($"正在安装工作流缺失的 {toInstall.Count} 个插件...", true, async ct =>
        {
            int ok = 0;
            foreach (var item in toInstall)
            {
                ct.ThrowIfCancellationRequested();
                var res = await _service.InstallPluginFromUrlAsync(cfg, item.CloneUrl, AppendTaskLog, ct);
                if (res.Ok)
                {
                    ok++;
                    item.IsInstalled = true;
                    item.IsSelected = false;
                }
            }
            await RefreshInstalledPluginsAsync();
            ShowBubbleRequested?.Invoke($"安装完成：{ok}/{toInstall.Count} 成功（请重启 ComfyUI 生效）");
        });
    }
}
