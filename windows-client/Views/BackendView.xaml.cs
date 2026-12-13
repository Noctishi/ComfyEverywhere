using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using Microsoft.Win32;

namespace ComfyEverywhere.Views;

public partial class BackendView : UserControl
{
    private readonly ConfigStore _config;
    private readonly LocalBackendService _backend;
    private readonly PluginManagerService _plugins;
    private readonly DispatcherTimer _statusPollTimer;
    private readonly DispatcherTimer _logFlushTimer;
    private readonly ConcurrentQueue<string> _pendingBackendLogs = new();
    private readonly ConcurrentQueue<string> _pendingShellLogs = new();
    private readonly ObservableCollection<string> _visibleBackendLines = new();
    private const int MaxVisibleLogLines = 1200;
    private const int MaxDrainPerTick = 220;
    private const int MaxPendingQueueBacklog = 2400;
    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private volatile bool _backendLogDirty;
    private bool _backendActionBusy;
    private ScrollViewer? _backendLogScrollViewer;

    private BackendBuildInfo _buildInfo = new();
    private CancellationTokenSource? _diskCalcCts;
    private CancellationTokenSource? _shellCts;
    private bool _isLoadingUi;
    private bool _isSyncingArgs;
    private bool _shellRunning;
    private bool _overviewLoadedOnce;

    private readonly List<string> _cmdHistory = new();
    private int _cmdHistoryIndex = -1;

    // Visual flag controls references for two-way sync
    private sealed record FlagItemUi(string SearchText, Border Card, Action<string> SyncFromArgs);
    private readonly List<FlagItemUi> _visualFlagItems = new();

    public event Action<string>? ShowBubbleRequested;
    public event Action? OpenWorkspaceRequested;
    public event Action? ConfigPathsChanged;

    public BackendView(ConfigStore config, LocalBackendService backend, PluginManagerService plugins)
    {
        InitializeComponent();
        _config = config;
        _backend = backend;
        _plugins = plugins;

        _backend.StatusChanged += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, RefreshRuntimeStatusUi);
        _backend.LogReceived += (line, _) =>
        {
            var clean = StripAnsi(line);
            _pendingBackendLogs.Enqueue(clean);
            while (_pendingBackendLogs.Count > MaxPendingQueueBacklog)
                _pendingBackendLogs.TryDequeue(out string? _);
            _backendLogDirty = true;
        };

        BackendLogList.ItemsSource = _visibleBackendLines;

        _logFlushTimer = new DispatcherTimer(DispatcherPriority.ContextIdle)
        {
            Interval = TimeSpan.FromMilliseconds(160)
        };
        _logFlushTimer.Tick += (_, _) => FlushPendingLogs();
        _logFlushTimer.Start();

        _statusPollTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _statusPollTimer.Tick += async (_, _) =>
        {
            if (!_backend.IsManagedRunning || _backend.IsStarting)
            {
                var cfg = _config.Data.Settings.BackendConfig;
                var port = LocalBackendService.ExtractPortFromArgs(cfg.LaunchArgs, cfg.Port);
                await _backend.ProbePortAsync(port);
            }
            RefreshRuntimeStatusUi();
        };
        _statusPollTimer.Start();

        BuildVisualFlagsPanel();
        LoadFromConfig();
        VenvShellOutputBox.Text = BuildShellBanner();
    }

    public async Task OnTabActivatedAsync()
    {
        LoadFromConfig();
        var cfg = _config.Data.Settings.BackendConfig;
        var port = LocalBackendService.ExtractPortFromArgs(cfg.LaunchArgs, cfg.Port);
        await _backend.ProbePortAsync(port);
        RefreshRuntimeStatusUi();
        if (TerminalPanel.Visibility == Visibility.Visible)
            SyncBackendLogBoxNow();

        if (!_overviewLoadedOnce)
        {
            _overviewLoadedOnce = true;
            await RefreshOverviewAsync();
        }
    }

    public void LoadFromConfig()
    {
        _isLoadingUi = true;
        try
        {
            var cfg = _config.Data.Settings.BackendConfig;
            cfg.EnsureDefaults();

            ComfyRootBox.Text = cfg.ComfyRootPath;
            VenvPathBox.Text = cfg.VenvPath;
            PythonExeBox.Text = cfg.ResolvePythonExecutable();
            LaunchArgsBox.Text = cfg.LaunchArgs ?? "";

            SharedModelsToggle.IsChecked = cfg.EnableSharedModels;
            DefaultModelsPathText.Text = string.IsNullOrWhiteSpace(cfg.ComfyRootPath)
                ? "未配置 ComfyUI 路径"
                : Path.Combine(cfg.ComfyRootPath, "models");
            InputDirText.Text = string.IsNullOrWhiteSpace(cfg.InputDirectory)
                ? (string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "-" : Path.Combine(cfg.ComfyRootPath, "input"))
                : cfg.InputDirectory;
            OutputDirText.Text = string.IsNullOrWhiteSpace(cfg.OutputDirectory)
                ? (string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "-" : Path.Combine(cfg.ComfyRootPath, "output"))
                : cfg.OutputDirectory;

            AutoStartToggle.IsChecked = cfg.AutoStartOnAppLaunch;
            AutoReloadToggle.IsChecked = cfg.AutoReloadWorkspaceOnReady;

            foreach (ComboBoxItem item in ExitBehaviorCombo.Items)
            {
                if (item.Tag is string tag && tag == cfg.ExitBehavior.ToString())
                {
                    ExitBehaviorCombo.SelectedItem = item;
                    break;
                }
            }

            ShellPromptPrefix.Text = $"(venv) PS {(string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "D:\\AI\\ComfyUI" : cfg.ComfyRootPath)}>";

            RenderExtraModelFolders();
            RenderEnvVars();
            SyncVisualFlagsFromText(cfg.LaunchArgs ?? "");
            RefreshRuntimeStatusUi();
        }
        finally
        {
            _isLoadingUi = false;
        }
    }

    public async Task RefreshOverviewAsync()
    {
        var cfg = _config.Data.Settings.BackendConfig;
        if (!_plugins.IsGitReady)
            await _plugins.DetectGitAsync(cfg.ComfyRootPath);

        _buildInfo = await _backend.InspectBuildInfoAsync(cfg, _plugins.GitExecutable);
        OvRepoText.Text = _buildInfo.RepoUrl;
        OvBranchText.Text = _buildInfo.Branch;
        OvCommitText.Text = _buildInfo.FullCommit;
        OvDateText.Text = _buildInfo.LastCommitDate;
        OvVenvText.Text = _buildInfo.VenvPath;
        OvRootText.Text = _buildInfo.RootPath;
        DefaultModelsCountText.Text = _buildInfo.ModelFileCount.ToString();

        var shortCommit = string.IsNullOrEmpty(_buildInfo.ShortCommit) || _buildInfo.ShortCommit == "-"
            ? "本地安装"
            : $"本地后端 · {_buildInfo.ShortCommit}";
        SubtitleText.Text = shortCommit;

        // Calculate total disk size asynchronously without competing with active backend boot I/O
        _diskCalcCts?.Cancel();
        if (_backend.IsStarting)
        {
            OvDiskText.Text = "后端启动后再统计（点击右上角刷新）";
            return;
        }
        _diskCalcCts = new CancellationTokenSource();
        var token = _diskCalcCts.Token;
        OvDiskText.Text = "计算中...";
        var sizeStr = await _backend.CalculateDiskUsageAsync(cfg.ComfyRootPath, token);
        if (!token.IsCancellationRequested)
        {
            OvDiskText.Text = sizeStr;
        }
    }

    private void SetButtonStyleIfChanged(Button btn, string resourceKey)
    {
        if (TryFindResource(resourceKey) is Style target && !ReferenceEquals(btn.Style, target))
        {
            btn.Style = target;
        }
    }

    private void RefreshRuntimeStatusUi()
    {
        var cfg = _config.Data.Settings.BackendConfig;
        var port = LocalBackendService.ExtractPortFromArgs(cfg.LaunchArgs, cfg.Port);
        OvPortText.Text = port.ToString();
        OvUrlText.Text = $"http://127.0.0.1:{port}";

        if (_backend.IsStarting)
        {
            StatusPillText.Text = "启动中...";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningBrush");
            StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            StartStopBtn.Content = "⏹ 停止";
            SetButtonStyleIfChanged(StartStopBtn, "DangerButtonStyle");
            RestartBtn.IsEnabled = !_backendActionBusy;
            OvProcessText.Text = $"正在启动 (PID: {_backend.ManagedPid?.ToString() ?? "-"})";
        }
        else if (_backend.IsManagedRunning)
        {
            StatusPillText.Text = "运行中";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
            StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
            StartStopBtn.Content = "⏹ 停止后端";
            SetButtonStyleIfChanged(StartStopBtn, "DangerButtonStyle");
            RestartBtn.IsEnabled = !_backendActionBusy;
            var uptime = _backend.StartedAt.HasValue
                ? FormatDuration(DateTime.Now - _backend.StartedAt.Value)
                : "";
            OvProcessText.Text = $"托管运行中 (PID: {_backend.ManagedPid}, 已运行 {uptime})";
        }
        else if (_backend.IsExternalRunning)
        {
            StatusPillText.Text = "运行中 (外部)";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentCyanBrush");
            StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, "AccentCyanBrush");
            StartStopBtn.Content = "▶ 启动后端";
            SetButtonStyleIfChanged(StartStopBtn, "SecondaryButtonStyle");
            RestartBtn.IsEnabled = false;
            OvProcessText.Text = $"检测到外部 ComfyUI 正在监听端口 {port}";
        }
        else
        {
            StatusPillText.Text = "已停止";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextMutedBrush");
            StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            StartStopBtn.Content = "▶ 启动后端";
            SetButtonStyleIfChanged(StartStopBtn, "PrimaryButtonStyle");
            RestartBtn.IsEnabled = false;
            OvProcessText.Text = "未启动";
        }
        StartStopBtn.IsEnabled = !_backendActionBusy;
    }

    private static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分";
        if (ts.TotalMinutes >= 1) return $"{ts.Minutes} 分 {ts.Seconds} 秒";
        return $"{Math.Max(1, ts.Seconds)} 秒";
    }

    private static string StripAnsi(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var cleaned = raw.IndexOf('\x1B') >= 0 ? AnsiEscapeRegex.Replace(raw, "") : raw;
        var crIdx = cleaned.LastIndexOf('\r');
        if (crIdx >= 0 && crIdx < cleaned.Length - 1)
            cleaned = cleaned[(crIdx + 1)..];
        return cleaned.TrimEnd('\r');
    }

    private ScrollViewer? GetBackendLogScrollViewer()
    {
        if (_backendLogScrollViewer != null) return _backendLogScrollViewer;
        if (VisualTreeHelper.GetChildrenCount(BackendLogList) > 0 &&
            VisualTreeHelper.GetChild(BackendLogList, 0) is Border border &&
            border.Child is ScrollViewer sv)
        {
            _backendLogScrollViewer = sv;
        }
        return _backendLogScrollViewer;
    }

    private void FlushPendingLogs()
    {
        // 1. Flush backend logs into virtualized ListBox (O(1) layout, bounded per tick, zero UI stall!)
        if (_backendLogDirty)
        {
            bool visible = IsVisible && TerminalPanel.Visibility == Visibility.Visible && BackendLogList.Visibility == Visibility.Visible;
            if (visible)
            {
                int drained = 0;
                while (drained < MaxDrainPerTick && _pendingBackendLogs.TryDequeue(out var line))
                {
                    _visibleBackendLines.Add(line);
                    drained++;
                }
                while (_visibleBackendLines.Count > MaxVisibleLogLines)
                {
                    _visibleBackendLines.RemoveAt(0);
                }
                _backendLogDirty = !_pendingBackendLogs.IsEmpty;

                if (drained > 0 && AutoScrollCheck.IsChecked == true)
                {
                    var sv = GetBackendLogScrollViewer();
                    if (sv != null)
                        sv.ScrollToBottom();
                    else if (_visibleBackendLines.Count > 0)
                        BackendLogList.ScrollIntoView(_visibleBackendLines[^1]);
                }
            }
            else
            {
                // Tab is hidden: discard queued incremental lines; full sync happens on tab activation from LocalBackendService ring buffer
                while (_pendingBackendLogs.TryDequeue(out _)) { }
                _backendLogDirty = false;
            }
        }

        // 2. Flush interactive venv shell logs in ONE batched UI update
        if (!_pendingShellLogs.IsEmpty)
        {
            var sb = new StringBuilder();
            int count = 0;
            while (count < MaxDrainPerTick && _pendingShellLogs.TryDequeue(out var line))
            {
                sb.AppendLine(line);
                count++;
            }
            if (sb.Length > 0)
            {
                if (VenvShellOutputBox.Text.Length > 100_000)
                    VenvShellOutputBox.Text = VenvShellOutputBox.Text[^50_000..];
                VenvShellOutputBox.AppendText(sb.ToString());
                if (AutoScrollCheck.IsChecked == true)
                    VenvShellOutputBox.ScrollToEnd();
            }
        }
    }

    private void SyncBackendLogBoxNow()
    {
        while (_pendingBackendLogs.TryDequeue(out _)) { }
        _backendLogDirty = false;

        var buffered = _backend.GetBufferedLogs();
        var start = Math.Max(0, buffered.Count - MaxVisibleLogLines);
        _visibleBackendLines.Clear();
        for (int i = start; i < buffered.Count; i++)
            _visibleBackendLines.Add(StripAnsi(buffered[i].Text));

        if (AutoScrollCheck.IsChecked == true && _visibleBackendLines.Count > 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                var sv = GetBackendLogScrollViewer();
                if (sv != null) sv.ScrollToBottom();
                else if (_visibleBackendLines.Count > 0) BackendLogList.ScrollIntoView(_visibleBackendLines[^1]);
            });
        }
    }

    private void BackendLogList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (BackendLogList.SelectedItems.Count > 0)
            {
                var selected = BackendLogList.SelectedItems.Cast<string>();
                try
                {
                    Clipboard.SetText(string.Join(Environment.NewLine, selected));
                    ShowBubbleRequested?.Invoke("已复制选中日志");
                }
                catch { }
                e.Handled = true;
            }
        }
    }

    private async void StartStopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_backendActionBusy) return;
        _backendActionBusy = true;
        RefreshRuntimeStatusUi();
        try
        {
            SaveBasicArgsFromUi();
            if (_backend.IsManagedRunning || _backend.IsStarting)
            {
                var res = await _backend.StopAsync();
                ShowBubbleRequested?.Invoke(res.Message);
            }
            else
            {
                var res = await _backend.StartAsync(_config.Data.Settings.BackendConfig);
                ShowBubbleRequested?.Invoke(res.Message);
                if (res.Ok && _backend.IsManagedRunning)
                {
                    SwitchSubTab("Terminal");
                    SwitchTerminalMode("Logs");
                }
            }
        }
        finally
        {
            _backendActionBusy = false;
            RefreshRuntimeStatusUi();
        }
    }

    private async void RestartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_backendActionBusy) return;
        _backendActionBusy = true;
        RefreshRuntimeStatusUi();
        try
        {
            SaveBasicArgsFromUi();
            ShowBubbleRequested?.Invoke("正在重启 ComfyUI 后端...");
            var res = await _backend.RestartAsync(_config.Data.Settings.BackendConfig);
            ShowBubbleRequested?.Invoke(res.Message);
            if (res.Ok)
            {
                SwitchSubTab("Terminal");
                SwitchTerminalMode("Logs");
            }
        }
        finally
        {
            _backendActionBusy = false;
            RefreshRuntimeStatusUi();
        }
    }

    private void OpenWorkspaceBtn_Click(object sender, RoutedEventArgs e)
    {
        OpenWorkspaceRequested?.Invoke();
    }

    private void SubTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
            SwitchSubTab(tag);
    }

    public void SwitchSubTab(string tab)
    {
        OverviewPanel.Visibility = tab == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        FoldersPanel.Visibility = tab == "Folders" ? Visibility.Visible : Visibility.Collapsed;
        ArgsPanel.Visibility = tab == "Args" ? Visibility.Visible : Visibility.Collapsed;
        TerminalPanel.Visibility = tab == "Terminal" ? Visibility.Visible : Visibility.Collapsed;

        var active = (Style)FindResource("SubTabBtnActiveStyle");
        var normal = (Style)FindResource("SubTabBtnStyle");
        TabOverviewBtn.Style = tab == "Overview" ? active : normal;
        TabFoldersBtn.Style = tab == "Folders" ? active : normal;
        TabArgsBtn.Style = tab == "Args" ? active : normal;
        TabTerminalBtn.Style = tab == "Terminal" ? active : normal;

        if (tab == "Terminal")
        {
            SyncBackendLogBoxNow();
        }
    }

    private async void RefreshOverviewBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowBubbleRequested?.Invoke("正在刷新构建与存储信息...");
        await RefreshOverviewAsync();
    }

    private void CopyTextTag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var text = tag switch
        {
            "Repo" => OvRepoText.Text,
            "Commit" => OvCommitText.Text,
            "Url" => OvUrlText.Text,
            "Venv" => OvVenvText.Text,
            "Root" => OvRootText.Text,
            _ => ""
        };
        if (!string.IsNullOrWhiteSpace(text) && text != "-")
        {
            Clipboard.SetText(text);
            ShowBubbleRequested?.Invoke("已复制到剪贴板");
        }
    }

    private void OpenFolderTag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var cfg = _config.Data.Settings.BackendConfig;
        var path = tag switch
        {
            "Venv" => cfg.VenvPath,
            "Root" => cfg.ComfyRootPath,
            "Models" => string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "" : Path.Combine(cfg.ComfyRootPath, "models"),
            "Input" => InputDirText.Text,
            "Output" => OutputDirText.Text,
            _ => ""
        };
        OpenInExplorer(path);
    }

    private void OpenInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            ShowBubbleRequested?.Invoke("目录不存在");
            return;
        }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowBubbleRequested?.Invoke($"无法打开目录：{ex.Message}"); }
    }

    // ==================== Folders Tab ====================

    private void SharedModelsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        _config.Data.Settings.BackendConfig.EnableSharedModels = SharedModelsToggle.IsChecked == true;
        _config.Save();
        ShowBubbleRequested?.Invoke(_config.Data.Settings.BackendConfig.EnableSharedModels
            ? "已启用额外模型目录（下次启动生效）"
            : "已关闭额外模型目录");
    }

    private void RenderExtraModelFolders()
    {
        ExtraModelFoldersHost.Children.Clear();
        var cfg = _config.Data.Settings.BackendConfig;
        foreach (var folder in cfg.ExtraModelPaths.ToList())
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 8)
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new TextBlock { Text = "📁", FontSize = 15, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var pathTxt = new TextBlock { Text = folder, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            pathTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Grid.SetColumn(pathTxt, 1);

            var countBadge = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            countBadge.SetResourceReference(Border.BackgroundProperty, "BgElevatedBrush");
            var countTxt = new TextBlock { Text = "...", FontSize = 11.5 };
            countTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            countBadge.Child = countTxt;
            Grid.SetColumn(countBadge, 2);

            _ = Task.Run(() => LocalBackendService.CountModelFiles(folder))
                .ContinueWith(t => Dispatcher.BeginInvoke(() => countTxt.Text = t.Result.ToString()));

            var openBtn = new Button { Content = "↗", ToolTip = "打开目录", Style = (Style)FindResource("IconMiniBtnStyle") };
            openBtn.Click += (_, _) => OpenInExplorer(folder);
            Grid.SetColumn(openBtn, 3);

            var delBtn = new Button { Content = "✕", ToolTip = "移除", Style = (Style)FindResource("IconMiniBtnStyle"), Margin = new Thickness(4, 0, 0, 0) };
            delBtn.Click += (_, _) =>
            {
                cfg.ExtraModelPaths.Remove(folder);
                _config.Save();
                RenderExtraModelFolders();
                ShowBubbleRequested?.Invoke("已移除额外模型目录");
            };
            Grid.SetColumn(delBtn, 4);

            grid.Children.Add(icon);
            grid.Children.Add(pathTxt);
            grid.Children.Add(countBadge);
            grid.Children.Add(openBtn);
            grid.Children.Add(delBtn);
            card.Child = grid;
            ExtraModelFoldersHost.Children.Add(card);
        }
    }

    private void AddExtraModelFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择额外的模型根目录（包含 checkpoints / loras 等子目录）" };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            var cfg = _config.Data.Settings.BackendConfig;
            if (!cfg.ExtraModelPaths.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase))
            {
                cfg.ExtraModelPaths.Add(dlg.FolderName);
                _config.Save();
                RenderExtraModelFolders();
                ShowBubbleRequested?.Invoke("已添加额外模型文件夹（下次启动生效）");
            }
        }
    }

    private void BrowseInputDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择 ComfyUI 输入文件夹" };
        if (Directory.Exists(InputDirText.Text)) dlg.InitialDirectory = InputDirText.Text;
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _config.Data.Settings.BackendConfig.InputDirectory = dlg.FolderName;
            InputDirText.Text = dlg.FolderName;
            _config.Save();
            ShowBubbleRequested?.Invoke("已更新输入目录（下次启动生效）");
        }
    }

    private void BrowseOutputDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择 ComfyUI 输出文件夹" };
        if (Directory.Exists(OutputDirText.Text)) dlg.InitialDirectory = OutputDirText.Text;
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _config.Data.Settings.BackendConfig.OutputDirectory = dlg.FolderName;
            OutputDirText.Text = dlg.FolderName;
            // Keep --output-directory in LaunchArgs synchronized if present
            if (Regex.IsMatch(LaunchArgsBox.Text, @"--output-directory\s+", RegexOptions.IgnoreCase))
            {
                var updated = Regex.Replace(
                    LaunchArgsBox.Text,
                    @"--output-directory\s+(""[^""]*""|\S+)",
                    $"--output-directory \"{dlg.FolderName}\"",
                    RegexOptions.IgnoreCase);
                LaunchArgsBox.Text = updated;
                _config.Data.Settings.BackendConfig.LaunchArgs = updated;
            }
            _config.Save();
            ShowBubbleRequested?.Invoke("已更新输出目录（下次启动生效）");
        }
    }

    // ==================== Launch Args & Visual Flags ====================

    private void BrowseComfyRoot_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择 ComfyUI 根目录（包含 main.py）" };
        if (Directory.Exists(ComfyRootBox.Text)) dlg.InitialDirectory = ComfyRootBox.Text;
        if (dlg.ShowDialog() == true)
        {
            ComfyRootBox.Text = dlg.FolderName;
            SaveBasicArgsFromUi();
            _ = RefreshOverviewAsync();
            ConfigPathsChanged?.Invoke();
        }
    }

    private void BrowseVenv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择虚拟环境 venv 目录" };
        if (Directory.Exists(VenvPathBox.Text)) dlg.InitialDirectory = VenvPathBox.Text;
        if (dlg.ShowDialog() == true)
        {
            VenvPathBox.Text = dlg.FolderName;
            var candidatePy = Path.Combine(dlg.FolderName, "Scripts", "python.exe");
            if (File.Exists(candidatePy)) PythonExeBox.Text = candidatePy;
            SaveBasicArgsFromUi();
            ConfigPathsChanged?.Invoke();
        }
    }

    private void BrowsePythonExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择 python.exe", Filter = "Python|python.exe|可执行文件|*.exe" };
        if (dlg.ShowDialog() == true)
        {
            PythonExeBox.Text = dlg.FileName;
            SaveBasicArgsFromUi();
            ConfigPathsChanged?.Invoke();
        }
    }

    private async void AutoDetectPaths_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _config.Data.Settings.BackendConfig;
        if (string.IsNullOrWhiteSpace(ComfyRootBox.Text)) cfg.ComfyRootPath = "";
        else cfg.ComfyRootPath = ComfyRootBox.Text.Trim();
        cfg.VenvPath = "";
        cfg.PythonExePath = "";
        cfg.EnsureDefaults();
        _config.Save();
        LoadFromConfig();
        await RefreshOverviewAsync();
        ConfigPathsChanged?.Invoke();
        ShowBubbleRequested?.Invoke("已重新检测本地 ComfyUI 与 Python 路径");
    }

    private void SaveBasicArgs_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        SaveBasicArgsFromUi();
    }

    private void SaveBasicArgsFromUi()
    {
        var cfg = _config.Data.Settings.BackendConfig;
        cfg.ComfyRootPath = ComfyRootBox.Text.Trim();
        cfg.VenvPath = VenvPathBox.Text.Trim();
        cfg.PythonExePath = PythonExeBox.Text.Trim();
        cfg.LaunchArgs = LaunchArgsBox.Text.Trim();
        cfg.Port = LocalBackendService.ExtractPortFromArgs(cfg.LaunchArgs, cfg.Port);
        _config.Save();
        ShellPromptPrefix.Text = $"(venv) PS {(string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "D:\\AI\\ComfyUI" : cfg.ComfyRootPath)}>";
        RefreshRuntimeStatusUi();
    }

    private void ToggleVisualFlagsBtn_Click(object sender, RoutedEventArgs e)
    {
        var open = VisualFlagsContainer.Visibility != Visibility.Visible;
        VisualFlagsContainer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ToggleVisualFlagsBtn.Content = open ? "⚙ 收起可视化参数面板" : "⚙ 展开可视化参数面板";
        ToggleVisualFlagsBtn.Style = (Style)FindResource(open ? "PillButtonActiveStyle" : "PillButtonStyle");
        if (open) SyncVisualFlagsFromText(LaunchArgsBox.Text);
    }

    private void LaunchArgsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoadingUi || _isSyncingArgs) return;
        SyncVisualFlagsFromText(LaunchArgsBox.Text);
    }

    private void FlagSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = (FlagSearchBox.Text ?? "").Trim();
        FlagSearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in _visualFlagItems)
        {
            item.Card.Visibility = string.IsNullOrEmpty(q) || item.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void ResetArgsBtn_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _config.Data.Settings.BackendConfig;
        var outDir = string.IsNullOrWhiteSpace(cfg.OutputDirectory)
            ? (string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "" : Path.Combine(cfg.ComfyRootPath, "output"))
            : cfg.OutputDirectory;
        LaunchArgsBox.Text = string.IsNullOrWhiteSpace(outDir)
            ? "--listen"
            : $"--listen --output-directory \"{outDir}\"";
        SaveBasicArgsFromUi();
        ShowBubbleRequested?.Invoke("已重置为默认启动参数");
    }

    private void BuildVisualFlagsPanel()
    {
        VisualFlagsHost.Children.Clear();
        _visualFlagItems.Clear();

        void AddSectionHeader(string title)
        {
            var tb = new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 6)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "AccentCyanBrush");
            VisualFlagsHost.Children.Add(tb);
        }

        void AddToggleFlag(string flag, string title, string desc)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 6)
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var cb = new CheckBox { Style = (Style)FindResource("ToggleSwitchStyle") };
            var labelStack = new StackPanel();
            var t1 = new TextBlock { Text = $"{title}  ({flag})", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            t1.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var t2 = new TextBlock { Text = desc, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            t2.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            labelStack.Children.Add(t1);
            labelStack.Children.Add(t2);
            cb.Content = labelStack;

            cb.Click += (_, _) =>
            {
                if (_isSyncingArgs) return;
                SetBooleanFlagInArgs(flag, cb.IsChecked == true);
            };

            card.Child = cb;
            VisualFlagsHost.Children.Add(card);
            _visualFlagItems.Add(new FlagItemUi($"{flag} {title} {desc}", card, raw =>
            {
                cb.IsChecked = HasFlagToken(raw, flag);
            }));
        }

        void AddSelectFlag(string title, string desc, (string Label, string Flag)[] options)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 6)
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });

            var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var t1 = new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            t1.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var t2 = new TextBlock { Text = desc, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            t2.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            labelStack.Children.Add(t1);
            labelStack.Children.Add(t2);

            var combo = new ComboBox { Style = (Style)FindResource("ModernComboBoxStyle"), VerticalAlignment = VerticalAlignment.Center };
            foreach (var opt in options)
                combo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Flag });
            combo.SelectedIndex = 0;

            var groupFlags = options.Select(o => o.Flag).Where(f => !string.IsNullOrEmpty(f)).ToArray();
            combo.SelectionChanged += (_, _) =>
            {
                if (_isSyncingArgs) return;
                var selectedFlag = (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                ReplaceExclusiveFlagsInArgs(groupFlags, selectedFlag);
            };

            Grid.SetColumn(combo, 1);
            grid.Children.Add(labelStack);
            grid.Children.Add(combo);
            card.Child = grid;
            VisualFlagsHost.Children.Add(card);

            var searchMeta = $"{title} {desc} {string.Join(" ", groupFlags)}";
            _visualFlagItems.Add(new FlagItemUi(searchMeta, card, raw =>
            {
                int foundIdx = 0;
                for (int i = 1; i < options.Length; i++)
                {
                    if (HasExactPhrase(raw, options[i].Flag))
                    {
                        foundIdx = i;
                        break;
                    }
                }
                combo.SelectedIndex = foundIdx;
            }));
        }

        // Category 1: Network
        AddSectionHeader("网络与访问");
        AddToggleFlag("--listen", "允许局域网 / 远程连接", "监听所有网卡 (0.0.0.0)，让手机端和局域网设备可以连接本机 ComfyUI");
        AddToggleFlag("--enable-cors-header", "启用跨域 (CORS)", "允许外部网页 / 插件跨域访问 ComfyUI API");
        AddToggleFlag("--disable-auto-launch", "禁止自动弹出系统浏览器", "启动后端时不自动用默认浏览器打开页面（推荐开启）");
        AddToggleFlag("--dont-print-server", "精简控制台输出", "减少每次请求的 HTTP 访问日志刷屏");

        // Category 2: VRAM & Performance
        AddSectionHeader("显存与内存调度");
        AddSelectFlag("显存模式", "控制模型常驻显存还是按需卸载至内存", new[]
        {
            ("自动默认 (Normal)", ""),
            ("仅 GPU 常驻 (--gpu-only)", "--gpu-only"),
            ("高显存模式 (--highvram)", "--highvram"),
            ("低显存模式 (--lowvram)", "--lowvram"),
            ("极低显存 (--novram)", "--novram"),
            ("纯 CPU 运行 (--cpu)", "--cpu")
        });
        AddToggleFlag("--enable-dynamic-vram", "启用动态显存 (Dynamic VRAM)", "在支持的显卡上动态管理模型分片显存");
        AddToggleFlag("--disable-dynamic-vram", "禁用动态显存", "回退至传统估算显存加载方式");
        AddToggleFlag("--disable-smart-memory", "禁用智能内存常驻", "更积极地将模型卸载到系统内存以腾出显存");
        AddToggleFlag("--fast-disk", "高速 NVMe 磁盘直读加速", "优先使用高速磁盘直接加载与卸载，适合 PCIe 4.0/5.0 NVMe");
        AddToggleFlag("--disable-cuda-graphs", "禁用 CUDA Graphs", "遇到部分节点与 CUDA Graph 冲突或报错时可开启");

        // Category 3: Precision & Attention
        AddSectionHeader("计算精度与注意力优化");
        AddSelectFlag("全局浮点精度", "强制全局计算精度（通常保持默认即可）", new[]
        {
            ("自动默认", ""),
            ("强制 FP16 (--force-fp16)", "--force-fp16"),
            ("强制 FP32 (--force-fp32)", "--force-fp32")
        });
        AddSelectFlag("UNet / 扩散模型精度", "指定主模型权重存放精度，FP8 可大幅降低显存占用", new[]
        {
            ("自动默认", ""),
            ("BF16 (--bf16-unet)", "--bf16-unet"),
            ("FP16 (--fp16-unet)", "--fp16-unet"),
            ("FP8 E4M3FN (--fp8_e4m3fn-unet)", "--fp8_e4m3fn-unet"),
            ("FP8 E5M2 (--fp8_e5m2-unet)", "--fp8_e5m2-unet")
        });
        AddSelectFlag("VAE 精度", "若出图发黑或爆显存，可切换 FP32 或 BF16 VAE", new[]
        {
            ("自动默认", ""),
            ("FP32 (--fp32-vae)", "--fp32-vae"),
            ("BF16 (--bf16-vae)", "--bf16-vae"),
            ("FP16 (--fp16-vae)", "--fp16-vae")
        });
        AddToggleFlag("--cpu-vae", "使用 CPU 运行 VAE", "将 VAE 解码放到 CPU 执行，避免高分辨率解码爆显存");
        AddSelectFlag("注意力加速后端 (Attention)", "切换 SageAttention / FlashAttention / PyTorch SDPA 等加速方案", new[]
        {
            ("自动默认", ""),
            ("PyTorch 2.0 SDPA (--use-pytorch-cross-attention)", "--use-pytorch-cross-attention"),
            ("SageAttention (--use-sage-attention)", "--use-sage-attention"),
            ("FlashAttention (--use-flash-attention)", "--use-flash-attention"),
            ("Split Cross Attention (--use-split-cross-attention)", "--use-split-cross-attention"),
            ("Quad Cross Attention (--use-quad-cross-attention)", "--use-quad-cross-attention")
        });
        AddToggleFlag("--disable-xformers", "禁用 xFormers", "关闭 xFormers 加速，使用 PyTorch 原生注意力");
        AddToggleFlag("--fast", "开启实验性极速优化 (--fast)", "启用 FP16 累加 / FP8 矩阵乘法等实验性提速选项");
        AddToggleFlag("--supports-fp8-compute", "启用原生 FP8 计算", "强制按支持 FP8 算力的设备运行（RTX 40/50 系）");

        // Category 4: Preview, Cache & Misc
        AddSectionHeader("预览、缓存与安全");
        AddSelectFlag("采样实时预览方式", "设置采样器运行时的潜在空间预览图算法", new[]
        {
            ("默认 (无预览)", ""),
            ("Auto 自动 (--preview-method auto)", "--preview-method auto"),
            ("Latent2RGB 快速 (--preview-method latent2rgb)", "--preview-method latent2rgb"),
            ("TAESD 高清预览 (--preview-method taesd)", "--preview-method taesd")
        });
        AddSelectFlag("节点执行缓存策略", "控制工作流多次运行时的中间结果缓存行为", new[]
        {
            ("默认 RAM 压力缓存", ""),
            ("经典激进缓存 (--cache-classic)", "--cache-classic"),
            ("高内存优先 (--high-ram)", "--high-ram"),
            ("关闭缓存省内存 (--cache-none)", "--cache-none")
        });
        AddToggleFlag("--disable-metadata", "禁止在图片中写入工作流元数据", "生成的 PNG 不包含工作流 JSON 信息");
        AddToggleFlag("--deterministic", "确定性算法", "尽量让相同种子产生完全一致的图像（速度会略降）");
        AddToggleFlag("--offline", "离线模式", "阻止前端联网并禁用付费 API 节点");
        AddToggleFlag("--disable-all-custom-nodes", "安全模式（禁用全部自定义插件）", "排查插件崩溃问题时临时开启");
    }

    private void SyncVisualFlagsFromText(string raw)
    {
        _isSyncingArgs = true;
        try
        {
            foreach (var f in _visualFlagItems)
                f.SyncFromArgs(raw ?? "");
        }
        finally
        {
            _isSyncingArgs = false;
        }
    }

    private static bool HasFlagToken(string raw, string flag)
    {
        return Regex.IsMatch(raw ?? "", $@"(^|\s){Regex.Escape(flag)}(\s|$)", RegexOptions.IgnoreCase);
    }

    private static bool HasExactPhrase(string raw, string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return false;
        return Regex.IsMatch(raw ?? "", $@"(^|\s){Regex.Escape(phrase)}(\s|$)", RegexOptions.IgnoreCase);
    }

    private void SetBooleanFlagInArgs(string flag, bool enabled)
    {
        _isSyncingArgs = true;
        try
        {
            var cur = LaunchArgsBox.Text ?? "";
            cur = Regex.Replace(cur, $@"(^|\s){Regex.Escape(flag)}(?=\s|$)", " ", RegexOptions.IgnoreCase);
            if (enabled)
            {
                cur = (cur.Trim() + " " + flag).Trim();
            }
            cur = Regex.Replace(cur, @"\s{2,}", " ").Trim();
            LaunchArgsBox.Text = cur;
            SaveBasicArgsFromUi();
        }
        finally
        {
            _isSyncingArgs = false;
        }
    }

    private void ReplaceExclusiveFlagsInArgs(string[] groupFlags, string selectedFlag)
    {
        _isSyncingArgs = true;
        try
        {
            var cur = LaunchArgsBox.Text ?? "";
            foreach (var f in groupFlags)
            {
                cur = Regex.Replace(cur, $@"(^|\s){Regex.Escape(f)}(?=\s|$)", " ", RegexOptions.IgnoreCase);
            }
            if (!string.IsNullOrWhiteSpace(selectedFlag))
            {
                cur = (cur.Trim() + " " + selectedFlag).Trim();
            }
            cur = Regex.Replace(cur, @"\s{2,}", " ").Trim();
            LaunchArgsBox.Text = cur;
            SaveBasicArgsFromUi();
        }
        finally
        {
            _isSyncingArgs = false;
        }
    }

    private void ExitBehaviorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        if (ExitBehaviorCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<BackendExitBehavior>(tag, out var beh))
        {
            _config.Data.Settings.BackendConfig.ExitBehavior = beh;
            _config.Save();
        }
    }

    private void BehaviorToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        var cfg = _config.Data.Settings.BackendConfig;
        cfg.AutoStartOnAppLaunch = AutoStartToggle.IsChecked == true;
        cfg.AutoReloadWorkspaceOnReady = AutoReloadToggle.IsChecked == true;
        _config.Save();
    }

    // ==================== Environment Variables ====================

    private void RenderEnvVars()
    {
        EnvVarsHost.Children.Clear();
        var list = _config.Data.Settings.BackendConfig.EnvVars;
        NoEnvVarsHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < list.Count; i++)
        {
            var pair = list[i];
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var keyBox = new TextBox { Text = pair.Key, Style = (Style)FindResource("ModernTextBoxStyle"), FontFamily = new FontFamily("Consolas"), FontSize = 12.5 };
            keyBox.LostFocus += (_, _) => { pair.Key = keyBox.Text.Trim(); _config.Save(); };

            var eq = new TextBlock { Text = "=", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            eq.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            Grid.SetColumn(eq, 1);

            var valBox = new TextBox { Text = pair.Value, Style = (Style)FindResource("ModernTextBoxStyle"), FontFamily = new FontFamily("Consolas"), FontSize = 12.5 };
            valBox.LostFocus += (_, _) => { pair.Value = valBox.Text.Trim(); _config.Save(); };
            Grid.SetColumn(valBox, 2);

            var delBtn = new Button { Content = "✕", Style = (Style)FindResource("IconMiniBtnStyle"), Margin = new Thickness(6, 0, 0, 0), ToolTip = "删除变量" };
            delBtn.Click += (_, _) =>
            {
                list.Remove(pair);
                _config.Save();
                RenderEnvVars();
            };
            Grid.SetColumn(delBtn, 3);

            row.Children.Add(keyBox);
            row.Children.Add(eq);
            row.Children.Add(valBox);
            row.Children.Add(delBtn);
            EnvVarsHost.Children.Add(row);
        }
    }

    private void AddEnvVarBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.Data.Settings.BackendConfig.EnvVars.Add(new HeaderPair { Key = "", Value = "" });
        _config.Save();
        RenderEnvVars();
    }

    private void QuickEnvPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string raw) return;
        var idx = raw.IndexOf('=');
        if (idx <= 0) return;
        var k = raw[..idx];
        var v = raw[(idx + 1)..];
        var list = _config.Data.Settings.BackendConfig.EnvVars;
        var existing = list.FirstOrDefault(x => string.Equals(x.Key, k, StringComparison.OrdinalIgnoreCase));
        if (existing != null) existing.Value = v;
        else list.Add(new HeaderPair { Key = k, Value = v });
        _config.Save();
        RenderEnvVars();
        ShowBubbleRequested?.Invoke($"已添加环境变量 {k}");
    }

    // ==================== Terminal Tab ====================

    private void TermMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mode)
            SwitchTerminalMode(mode);
    }

    private void SwitchTerminalMode(string mode)
    {
        var isLogs = mode == "Logs";
        BackendLogList.Visibility = isLogs ? Visibility.Visible : Visibility.Collapsed;
        VenvShellOutputBox.Visibility = isLogs ? Visibility.Collapsed : Visibility.Visible;
        ShellInputBar.Visibility = isLogs ? Visibility.Collapsed : Visibility.Visible;
        TermModeLogsBtn.Style = (Style)FindResource(isLogs ? "PillButtonActiveStyle" : "PillButtonStyle");
        TermModeShellBtn.Style = (Style)FindResource(isLogs ? "PillButtonStyle" : "PillButtonActiveStyle");
        if (isLogs) SyncBackendLogBoxNow();
        else ShellCmdBox.Focus();
    }

    private string BuildShellBanner()
    {
        var root = _config.Data.Settings.BackendConfig.ComfyRootPath;
        return $"(venv) ComfyEverywhere 虚拟环境终端 — 工作目录: {(string.IsNullOrWhiteSpace(root) ? "未配置" : root)}{Environment.NewLine}" +
               $"已自动注入 venv\\Scripts 至 PATH，可直接运行 python / pip / git / nvidia-smi 等命令。{Environment.NewLine}{Environment.NewLine}";
    }

    private void CopyTerminalBtn_Click(object sender, RoutedEventArgs e)
    {
        var text = BackendLogList.Visibility == Visibility.Visible
            ? string.Join(Environment.NewLine, _visibleBackendLines)
            : VenvShellOutputBox.Text;
        if (!string.IsNullOrEmpty(text))
        {
            try
            {
                Clipboard.SetText(text);
                ShowBubbleRequested?.Invoke("已复制终端输出");
            }
            catch { }
        }
    }

    private void ClearTerminalBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BackendLogList.Visibility == Visibility.Visible)
        {
            _backend.ClearLogs();
            while (_pendingBackendLogs.TryDequeue(out _)) { }
            _visibleBackendLines.Clear();
        }
        else
        {
            VenvShellOutputBox.Text = BuildShellBanner();
        }
    }

    private async void RunShellBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_shellRunning)
        {
            _shellCts?.Cancel();
            return;
        }
        await ExecuteShellCommandAsync(ShellCmdBox.Text);
    }

    private async void QuickShellCmd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string cmd)
        {
            ShellCmdBox.Text = cmd;
            await ExecuteShellCommandAsync(cmd);
        }
    }

    private async void ShellCmdBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (!_shellRunning) await ExecuteShellCommandAsync(ShellCmdBox.Text);
        }
        else if (e.Key == Key.Up && _cmdHistory.Count > 0)
        {
            _cmdHistoryIndex = Math.Max(0, _cmdHistoryIndex < 0 ? _cmdHistory.Count - 1 : _cmdHistoryIndex - 1);
            ShellCmdBox.Text = _cmdHistory[_cmdHistoryIndex];
            ShellCmdBox.CaretIndex = ShellCmdBox.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _cmdHistory.Count > 0)
        {
            if (_cmdHistoryIndex >= 0 && _cmdHistoryIndex < _cmdHistory.Count - 1)
            {
                _cmdHistoryIndex++;
                ShellCmdBox.Text = _cmdHistory[_cmdHistoryIndex];
                ShellCmdBox.CaretIndex = ShellCmdBox.Text.Length;
            }
            else
            {
                _cmdHistoryIndex = -1;
                ShellCmdBox.Clear();
            }
            e.Handled = true;
        }
    }

    private async Task ExecuteShellCommandAsync(string rawCmd)
    {
        var cmd = (rawCmd ?? "").Trim();
        if (string.IsNullOrEmpty(cmd)) return;

        if (_cmdHistory.Count == 0 || _cmdHistory[^1] != cmd)
            _cmdHistory.Add(cmd);
        _cmdHistoryIndex = -1;
        ShellCmdBox.Clear();

        VenvShellOutputBox.AppendText($"{ShellPromptPrefix.Text} {cmd}{Environment.NewLine}");
        VenvShellOutputBox.ScrollToEnd();

        _shellRunning = true;
        RunShellBtn.Content = "中止";
        RunShellBtn.Style = (Style)FindResource("DangerButtonStyle");
        _shellCts = new CancellationTokenSource();

        try
        {
            var code = await _backend.RunVenvCommandAsync(
                _config.Data.Settings.BackendConfig,
                cmd,
                (line, _) => _pendingShellLogs.Enqueue(StripAnsi(line)),
                _shellCts.Token);

            FlushPendingLogs();
            VenvShellOutputBox.AppendText($"[退出码: {code}]{Environment.NewLine}{Environment.NewLine}");
            VenvShellOutputBox.ScrollToEnd();
        }
        catch (OperationCanceledException)
        {
            VenvShellOutputBox.AppendText($"[已手动中止]{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            VenvShellOutputBox.AppendText($"[执行异常: {ex.Message}]{Environment.NewLine}{Environment.NewLine}");
        }
        finally
        {
            _shellRunning = false;
            RunShellBtn.Content = "执行";
            RunShellBtn.Style = (Style)FindResource("PrimaryButtonStyle");
        }
    }
}
