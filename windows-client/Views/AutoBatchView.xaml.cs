using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;

namespace ComfyEverywhere.Views;

public partial class AutoBatchView : UserControl
{
    private readonly ConfigStore _config;
    private readonly ComfyApiService _comfyApi;
    private readonly LoraManagerService _loraApi;
    private readonly WorkspaceView _workspaceView;

    private ServerProfile? _profile;
    private List<FolderTreeNode> _folderRoots = new();
    private readonly HashSet<string> _expandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedFolder;
    private List<WorkflowTargetNode> _workflowNodes = new();

    private readonly ObservableCollection<AutoBatchTaskItem> _tasks = new();

    private CancellationTokenSource? _runCts;
    private volatile bool _isRunning;
    private volatile bool _isPaused;
    private TaskCompletionSource<string>? _currentTaskCompletion;
    private int _expectedCompletions;
    private int _observedCompletions;
    private bool _observedStart;
    private readonly object _captureLock = new();
    private string _capturedPromptId = "";
    private readonly List<WorkspaceView.GeneratedImageRef> _capturedImages = new();

    public event Action<string>? ShowBubbleRequested;
    public event Action? SwitchToWorkspaceRequested;

    public AutoBatchView(
        ConfigStore config,
        ComfyApiService comfyApi,
        LoraManagerService loraApi,
        WorkspaceView workspaceView)
    {
        InitializeComponent();
        _config = config;
        _comfyApi = comfyApi;
        _loraApi = loraApi;
        _workspaceView = workspaceView;

        TaskListView.ItemsSource = _tasks;
        InitSortOptions();
        _workspaceView.WsTaskEventReceived += OnWorkspaceWsTaskEvent;
        _workspaceView.WsPromptIdReceived += OnWorkspacePromptIdReceived;
        _workspaceView.WsGeneratedImagesReceived += OnWorkspaceGeneratedImagesReceived;
    }

    private void InitSortOptions()
    {
        SortCombo.Items.Clear();
        foreach (AutoBatchSortOption opt in Enum.GetValues(typeof(AutoBatchSortOption)))
        {
            SortCombo.Items.Add(new ComboBoxItem
            {
                Content = opt.DisplayLabel(),
                Tag = opt
            });
        }
        SortCombo.SelectedIndex = 0; // NameAsc
    }

    public async Task OnTabActivatedAsync()
    {
        var active = _config.ActiveProfile;
        if (active == null) return;
        bool profileChanged = _profile == null || _profile.Id != active.Id || _profile.BaseUrl != active.BaseUrl;
        _profile = active.Clone();

        if (profileChanged || _folderRoots.Count == 0)
        {
            await RefreshFoldersAndNodesAsync();
        }
        else
        {
            await RefreshWorkflowNodesAsync();
        }
    }

    private async Task RefreshFoldersAndNodesAsync()
    {
        if (_profile == null) return;
        try
        {
            var foldersTask = _loraApi.FetchFoldersAsync(_profile, LoraCategory.Loras);
            var nodesTask = RefreshWorkflowNodesAsync();
            var rawFolders = await foldersTask;
            await nodesTask;

            _folderRoots = FolderTreeBuilder.BuildTree(rawFolders);
            if (_expandedFolders.Count == 0)
            {
                foreach (var r in _folderRoots)
                    _expandedFolders.Add(r.FullPath);
            }
            RebuildVisibleFolderList();
        }
        catch (Exception ex)
        {
            AppendLog($"加载目录或节点失败：{ex.Message}");
        }
    }

    private async Task RefreshWorkflowNodesAsync()
    {
        if (_profile == null) return;
        try
        {
            await _workspaceView.RefreshLoraRegistryAsync();
            await Task.Delay(200);
            var nodes = await _loraApi.FetchWorkflowRegistryAsync(_profile);
            _workflowNodes = nodes.Where(n => n.SupportsLora).ToList();

            var prevSelected = (TargetNodeCombo.SelectedItem as WorkflowTargetNode)?.RegistryKey;
            var items = new List<WorkflowTargetNode>
            {
                new() { RegistryKey = "__AUTO__", NodeIdRaw = "AUTO", Title = "自动（全部兼容节点）" }
            };
            items.AddRange(_workflowNodes);

            TargetNodeCombo.ItemsSource = items;
            var toSelect = items.FirstOrDefault(i => i.RegistryKey == prevSelected) ?? items[0];
            TargetNodeCombo.SelectedItem = toSelect;
            NodeDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
                _workflowNodes.Count > 0 ? "SuccessBrush" : "WarningBrush");
        }
        catch
        {
            _workflowNodes.Clear();
            TargetNodeCombo.ItemsSource = new List<WorkflowTargetNode>
            {
                new() { RegistryKey = "__AUTO__", NodeIdRaw = "AUTO", Title = "未检测到兼容 LoRA 节点" }
            };
            TargetNodeCombo.SelectedIndex = 0;
            NodeDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "DangerBrush");
        }
    }

    private void RebuildVisibleFolderList()
    {
        double savedOffset = FolderScrollViewer.VerticalOffset;
        var rows = FolderTreeBuilder.FlattenVisible(_folderRoots, _expandedFolders, _selectedFolder, FolderFilterBox.Text);
        FolderTreeList.ItemsSource = rows;
        RootFolderBtn.Style = (Style)FindResource(string.IsNullOrEmpty(_selectedFolder)
            ? "PillButtonActiveStyle" : "PillButtonStyle");
        SelectedScopeText.Text = string.IsNullOrEmpty(_selectedFolder)
            ? "当前范围：全部目录（根目录）"
            : $"当前范围：{_selectedFolder}";
        Dispatcher.BeginInvoke(() => FolderScrollViewer.ScrollToVerticalOffset(savedOffset));
    }

    private AutoBatchSortOption GetSelectedSort()
    {
        if (SortCombo.SelectedItem is ComboBoxItem item && item.Tag is AutoBatchSortOption opt)
            return opt;
        return AutoBatchSortOption.NameAsc;
    }

    private AutoBatchTraversalMode GetSelectedTraversal()
    {
        if (TraversalCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag &&
            Enum.TryParse<AutoBatchTraversalMode>(tag, out var mode))
            return mode;
        return AutoBatchTraversalMode.HierarchicalByFolder;
    }

    private AutoBatchComboMode GetSelectedComboMode()
    {
        if (ComboModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag &&
            Enum.TryParse<AutoBatchComboMode>(tag, out var mode))
            return mode;
        return AutoBatchComboMode.PresetsThenRules;
    }

    private async void ScanQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            ShowBubbleRequested?.Invoke("任务正在运行中，请先停止后再重新扫描");
            return;
        }
        _profile = _config.ActiveProfile?.Clone();
        if (_profile == null)
        {
            ShowBubbleRequested?.Invoke("请先配置 ComfyUI 服务器");
            return;
        }

        ScanQueueBtn.IsEnabled = false;
        ScanQueueBtn.Content = "⏳ 正在扫描 LoRA 与触发词规则...";
        try
        {
            if (_folderRoots.Count == 0)
            {
                var rawFolders = await _loraApi.FetchFoldersAsync(_profile, LoraCategory.Loras);
                _folderRoots = FolderTreeBuilder.BuildTree(rawFolders);
                RebuildVisibleFolderList();
            }

            var traversal = GetSelectedTraversal();
            var sort = GetSelectedSort();
            var comboMode = GetSelectedComboMode();
            bool includeAcc = IncludeAccessoriesCheck.IsChecked == true;
            bool includeUnclassified = IncludeUnclassifiedCheck.IsChecked == true;

            float? overrideStrength = null;
            var strengthRaw = (OverrideStrengthBox.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(strengthRaw) &&
                float.TryParse(strengthRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedStr))
            {
                overrideStrength = parsedStr;
            }

            AppendLog($"开始扫描：目录=[{(string.IsNullOrEmpty(_selectedFolder) ? "全部目录" : _selectedFolder)}]，遍历=[{traversal}]，排序=[{sort.DisplayLabel()}]");
            var loras = await _loraApi.FetchLorasForAutoBatchAsync(_profile, _selectedFolder, traversal, sort, _folderRoots);

            _tasks.Clear();
            int index = 1;
            int classifiedLoras = 0;

            foreach (var lora in loras)
            {
                if (lora.TriggerWordProfile != null &&
                    (lora.TriggerWordProfile.HasAnyClassification || lora.TriggerWordProfile.HasAnyPresets))
                {
                    classifiedLoras++;
                }

                var combos = TriggerComboRuleEngine.GenerateForLora(lora, comboMode, includeAcc, includeUnclassified);
                var allWords = TriggerComboRuleEngine.CollectAllWords(lora);

                foreach (var c in combos)
                {
                    _tasks.Add(new AutoBatchTaskItem
                    {
                        Index = index++,
                        Lora = lora,
                        ComboTitle = c.Title,
                        RuleSource = c.RuleSource,
                        ActiveTriggerWords = c.ActiveWords,
                        AllTriggerWords = allWords,
                        EffectiveStrength = overrideStrength ?? lora.DefaultStrength,
                        EffectiveClipStrength = overrideStrength.HasValue ? null : lora.DefaultClipStrength
                    });
                }
            }

            EmptyStatePanel.Visibility = _tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            QueueStatsText.Text = $"共 {loras.Count} 个 LoRA（已分类 {classifiedLoras} 个）→ {_tasks.Count} 个自动任务";
            ProgressSummaryText.Text = $"就绪：0 / {_tasks.Count}";
            BatchProgressBar.Value = 0;
            AppendLog($"扫描完成：{loras.Count} 个 LoRA 展开为 {_tasks.Count} 个生成任务。");
            ShowBubbleRequested?.Invoke($"已生成 {_tasks.Count} 个自动化任务");
        }
        catch (Exception ex)
        {
            AppendLog($"扫描失败：{ex.Message}");
            ShowBubbleRequested?.Invoke($"扫描失败：{ex.Message}");
        }
        finally
        {
            ScanQueueBtn.IsEnabled = true;
            ScanQueueBtn.Content = "🔍 扫描目录并生成任务队列";
        }
    }

    private async void StartBatch_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        _profile = _config.ActiveProfile?.Clone();
        if (_profile == null)
        {
            ShowBubbleRequested?.Invoke("请先配置 ComfyUI 服务器");
            return;
        }

        var enabledTasks = _tasks.Where(t => t.IsEnabled && t.Status != AutoBatchTaskStatus.Completed).ToList();
        if (enabledTasks.Count == 0)
        {
            ShowBubbleRequested?.Invoke("没有可执行的待处理任务（可点击「重置状态」重新运行）");
            return;
        }

        int batchCount = int.TryParse(BatchCountBox.Text?.Trim(), out var bc) ? Math.Clamp(bc, 1, 50) : 1;
        double cooldownSec = double.TryParse(CooldownSecBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var cs)
            ? Math.Clamp(cs, 0.2, 30.0) : 1.0;

        var selectedTarget = TargetNodeCombo.SelectedItem as WorkflowTargetNode;
        var targetList = (selectedTarget != null && selectedTarget.RegistryKey != "__AUTO__" && !string.IsNullOrEmpty(selectedTarget.NodeIdRaw))
            ? new List<WorkflowTargetNode> { selectedTarget }
            : new List<WorkflowTargetNode>();

        _isRunning = true;
        _isPaused = false;
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;

        UpdateRunnerButtons();
        int doneCount = 0;
        int failedCount = 0;
        int totalToRun = enabledTasks.Count;

        AppendLog($"=== 开始自动化批量执行：共 {totalToRun} 个任务，每组 {batchCount} 张 ===");

        try
        {
            foreach (var task in enabledTasks)
            {
                ct.ThrowIfCancellationRequested();

                while (_isPaused && !ct.IsCancellationRequested)
                {
                    await Task.Delay(250, ct);
                }
                ct.ThrowIfCancellationRequested();

                if (!task.IsEnabled)
                {
                    task.Status = AutoBatchTaskStatus.Skipped;
                    continue;
                }

                task.Status = AutoBatchTaskStatus.Running;
                task.StatusDetail = "切换 LoRA...";
                Dispatcher.Invoke(() => TaskListView.ScrollIntoView(task));
                UpdateProgressUi(doneCount, totalToRun, $"执行中 #{task.Index}: {task.Lora.ModelName} [{task.ComboTitle}]");

                try
                {
                    // Snapshot recent history IDs before queuing if post-gen script is enabled
                    bool postScriptEnabledAtStart = Dispatcher.Invoke(() => AutoPostScriptCheck.IsChecked == true);
                    HashSet<string>? preQueueHistoryIds = postScriptEnabledAtStart
                        ? await _comfyApi.FetchRecentHistoryPromptIdsAsync(_profile, 8, ct)
                        : null;

                    lock (_captureLock)
                    {
                        _capturedPromptId = "";
                        _capturedImages.Clear();
                    }

                    // Step 1: Replace LoRA in workflow node via ComfyUI-Lora-Manager API
                    var loraSyntax = task.Lora.BuildLoraSyntax(task.EffectiveStrength, task.EffectiveClipStrength);
                    AppendLog($"[#{task.Index}] 发送 LoRA: {loraSyntax} | 组合: {task.ComboTitle}");
                    await _loraApi.SendLoraToWorkflowAsync(_profile, loraSyntax, replaceMode: true, targetList, ct);

                    // Wait briefly for ComfyUI-Lora-Manager WS trigger_word_update to reach TriggerWord Toggle
                    await Task.Delay(550, ct);

                    // Step 2: Prepare WS completion waiter BEFORE queuing prompt
                    _expectedCompletions = batchCount;
                    _observedCompletions = 0;
                    _observedStart = false;
                    _currentTaskCompletion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

                    task.StatusDetail = "应用触发词并入队...";
                    var queueRes = await _workspaceView.ApplyTriggersAndQueueAsync(
                        task.ActiveTriggerWords,
                        task.AllTriggerWords,
                        task.Lora.TriggerWordProfile?.Items,
                        task.Lora.TriggerWordProfile?.Presets,
                        batchCount);

                    if (!queueRes.Ok)
                    {
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(queueRes.Error) ? "入队失败" : queueRes.Error);
                    }

                    task.StatusDetail = queueRes.UpdatedNodes > 0
                        ? $"生成中 ({batchCount}张)"
                        : $"已入队(无切换节点)";

                    // Step 3: Wait for ComfyUI execution completion via WS + /queue safety fallback
                    var outcome = await WaitForGenerationFinishAsync(_profile, _currentTaskCompletion, ct);
                    if (outcome == "COMPLETED")
                    {
                        bool runPostScript = Dispatcher.Invoke(() => AutoPostScriptCheck.IsChecked == true);
                        if (runPostScript)
                        {
                            var prefix = Dispatcher.Invoke(() => (PresetNamePrefixBox.Text ?? "").Trim());
                            if (string.IsNullOrEmpty(prefix)) prefix = "套装";
                            task.StatusDetail = "更新预设与预览图...";
                            await RunPostGenRenameAndPreviewAsync(_profile, task, prefix, preQueueHistoryIds, ct);
                        }
                        else
                        {
                            task.StatusDetail = $"完成 ({batchCount}张)";
                        }
                        task.Status = AutoBatchTaskStatus.Completed;
                        doneCount++;
                        AppendLog($"[#{task.Index}] 完成：{task.Lora.ModelName} [{task.ComboTitle}]");
                    }
                    else if (outcome == "INTERRUPTED")
                    {
                        task.Status = AutoBatchTaskStatus.Failed;
                        task.StatusDetail = "任务被中断";
                        AppendLog($"[#{task.Index}] ComfyUI 任务被中断，停止后续队列。");
                        break;
                    }
                    else
                    {
                        task.Status = AutoBatchTaskStatus.Failed;
                        task.StatusDetail = outcome;
                        failedCount++;
                        AppendLog($"[#{task.Index}] 执行失败：{outcome}");
                    }
                }
                catch (OperationCanceledException)
                {
                    task.Status = AutoBatchTaskStatus.Pending;
                    task.StatusDetail = "已取消";
                    throw;
                }
                catch (Exception ex)
                {
                    task.Status = AutoBatchTaskStatus.Failed;
                    task.StatusDetail = ex.Message;
                    failedCount++;
                    AppendLog($"[#{task.Index}] 出错：{ex.Message}");
                }
                finally
                {
                    _currentTaskCompletion = null;
                }

                UpdateProgressUi(doneCount + failedCount, totalToRun, $"已完成 {doneCount} / 失败 {failedCount} / 共 {totalToRun}");

                if (doneCount + failedCount < totalToRun)
                {
                    await Task.Delay(TimeSpan.FromSeconds(cooldownSec), ct);
                }
            }

            AppendLog($"=== 批量执行结束：成功 {doneCount}，失败 {failedCount} ===");
            ShowBubbleRequested?.Invoke($"批量生图结束：完成 {doneCount} 项" + (failedCount > 0 ? $"，失败 {failedCount} 项" : ""));
        }
        catch (OperationCanceledException)
        {
            AppendLog("=== 批量任务已手动停止 ===");
            ShowBubbleRequested?.Invoke("已停止批量任务");
        }
        finally
        {
            _isRunning = false;
            _isPaused = false;
            _currentTaskCompletion = null;
            _runCts?.Dispose();
            _runCts = null;
            UpdateRunnerButtons();
        }
    }

    private void OnWorkspacePromptIdReceived(string promptId)
    {
        if (string.IsNullOrWhiteSpace(promptId)) return;
        lock (_captureLock)
        {
            _capturedPromptId = promptId;
        }
    }

    private void OnWorkspaceGeneratedImagesReceived(string promptId, List<WorkspaceView.GeneratedImageRef> images)
    {
        if (images == null || images.Count == 0) return;
        lock (_captureLock)
        {
            if (!string.IsNullOrWhiteSpace(promptId))
                _capturedPromptId = promptId;
            _capturedImages.AddRange(images);
        }
    }

    private static HashSet<string> NormalizeWordSet(IEnumerable<string>? words)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (words == null) return set;
        foreach (var w in words)
        {
            var clean = (w ?? "").Trim().TrimEnd(',').Trim();
            if (!string.IsNullOrEmpty(clean)) set.Add(clean);
        }
        return set;
    }

    private async Task RunPostGenRenameAndPreviewAsync(
        ServerProfile profile,
        AutoBatchTaskItem task,
        string prefix,
        HashSet<string>? preQueueHistoryIds,
        CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(task.Lora.FilePath))
            {
                AppendLog($"[#{task.Index}] 后处理跳过：未获取到 LoRA 文件路径");
                return;
            }

            // 1. Resolve the generated image (prefer WS captured 'output' images; fall back to /history)
            List<(string Filename, string Subfolder, string Type)> candidates;
            string promptIdSnapshot;
            lock (_captureLock)
            {
                promptIdSnapshot = _capturedPromptId;
                candidates = _capturedImages.Select(i => (i.Filename, i.Subfolder, i.Type)).ToList();
            }

            if (candidates.Count == 0 || !candidates.Any(c => string.Equals(c.Type, "output", StringComparison.OrdinalIgnoreCase)))
            {
                await Task.Delay(350, ct);
                var fromHistory = await _comfyApi.FetchPromptOutputImagesAsync(profile, promptIdSnapshot, preQueueHistoryIds, ct);
                if (fromHistory.Count > 0)
                    candidates.AddRange(fromHistory);
            }

            if (candidates.Count == 0)
            {
                AppendLog($"[#{task.Index}] 后处理提示：未捕获到本次生图输出，仅执行预设重命名");
            }

            string uploadedPreviewUrl = "";
            if (candidates.Count > 0)
            {
                // Pick the LAST 'output' image (final stage in multi-pass workflows), or last image overall
                var chosenImg = candidates.LastOrDefault(c => string.Equals(c.Type, "output", StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(chosenImg.Filename))
                    chosenImg = candidates[^1];

                var viewUrl = _comfyApi.BuildViewImageUrl(profile, chosenImg.Filename, chosenImg.Subfolder, chosenImg.Type);
                var imgBytes = await _comfyApi.DownloadBytesAsync(profile, viewUrl, ct);
                if (imgBytes.Length > 0)
                {
                    uploadedPreviewUrl = await _loraApi.UploadTriggerWordPreviewBytesAsync(profile, imgBytes, chosenImg.Filename, ct);
                }
            }

            // 2. Fetch latest profile for this single LoRA so consecutive outfits accumulate cleanly
            var (twProfile, globalCats) = await _loraApi.FetchTriggerWordProfileAsync(profile, task.Lora.FilePath, task.Lora.FileName, ct);

            // 3. Find matching preset by normalized word set (or create if task came from numbering rules)
            var targetSet = NormalizeWordSet(task.ActiveTriggerWords);
            TriggerWordPreset? matchedPreset = null;
            if (targetSet.Count > 0)
            {
                matchedPreset = twProfile.Presets.FirstOrDefault(p =>
                {
                    var pSet = NormalizeWordSet(p.Words);
                    return pSet.Count == targetSet.Count && pSet.SetEquals(targetSet);
                });
            }

            // 4. Pick smallest unused "{prefix}{N}" (套装1, 套装2, 套装3...) within this single LoRA
            var usedNames = new HashSet<string>(
                twProfile.Presets
                    .Where(p => !ReferenceEquals(p, matchedPreset))
                    .Select(p => (p.Name ?? "").Trim()),
                StringComparer.OrdinalIgnoreCase);

            int seq = 1;
            string nextName;
            while (true)
            {
                nextName = $"{prefix}{seq}";
                if (!usedNames.Contains(nextName)) break;
                seq++;
            }

            if (matchedPreset != null)
            {
                matchedPreset.Name = nextName;
                if (!string.IsNullOrWhiteSpace(uploadedPreviewUrl))
                    matchedPreset.PreviewUrl = uploadedPreviewUrl;
            }
            else if (task.ActiveTriggerWords.Count > 0)
            {
                twProfile.Presets.Add(new TriggerWordPreset
                {
                    Id = $"preset_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{seq}",
                    Name = nextName,
                    Words = task.ActiveTriggerWords.Select(w => w.Trim()).Where(w => !string.IsNullOrEmpty(w)).ToList(),
                    PreviewUrl = uploadedPreviewUrl
                });
            }
            else
            {
                AppendLog($"[#{task.Index}] 后处理跳过：该任务无可用触发词，无法保存为预设");
                task.StatusDetail = "完成(无触发词)";
                return;
            }

            // 5. Persist updated profile back to ComfyUI-Lora-Manager
            var saved = await _loraApi.SaveTriggerWordProfileAsync(profile, task.Lora.FilePath, twProfile, globalCats, ct);
            task.Lora.TriggerWordProfile = saved;
            Dispatcher.Invoke(() =>
            {
                task.ComboTitle = nextName;
                task.StatusDetail = string.IsNullOrWhiteSpace(uploadedPreviewUrl)
                    ? $"已改名: {nextName}"
                    : $"✓ {nextName}+预览图";
            });
            AppendLog($"[#{task.Index}] 后处理脚本完成：预设已重命名为「{nextName}」" +
                      (string.IsNullOrWhiteSpace(uploadedPreviewUrl) ? "（未获取到预览图）" : "并替换预览图"));
        }
        catch (Exception ex)
        {
            AppendLog($"[#{task.Index}] 后处理脚本异常（不影响生图结果）：{ex.Message}");
            task.StatusDetail = "生图完成(后处理失败)";
        }
    }

    private void OnWorkspaceWsTaskEvent(string eventName, int queueRemaining)
    {
        var tcs = _currentTaskCompletion;
        if (tcs == null || tcs.Task.IsCompleted) return;

        if (eventName == "STARTED")
        {
            _observedStart = true;
        }
        else if (eventName == "ERROR")
        {
            tcs.TrySetResult("ComfyUI 执行报错");
        }
        else if (eventName == "INTERRUPTED")
        {
            tcs.TrySetResult("INTERRUPTED");
        }
        else if (eventName == "COMPLETED")
        {
            _observedCompletions++;
            if (queueRemaining == 0 || _observedCompletions >= _expectedCompletions)
            {
                tcs.TrySetResult("COMPLETED");
            }
        }
        else if (eventName == "STATUS" && queueRemaining == 0 && _observedStart)
        {
            tcs.TrySetResult("COMPLETED");
        }
    }

    private async Task<string> WaitForGenerationFinishAsync(
        ServerProfile profile,
        TaskCompletionSource<string> wsTcs,
        CancellationToken ct)
    {
        using var cancelReg = ct.Register(() => wsTcs.TrySetCanceled(ct));
        var startTime = DateTime.UtcNow;
        int emptyQueueConsecutive = 0;

        while (!wsTcs.Task.IsCompleted)
        {
            var delayTask = Task.Delay(3000, ct);
            var finished = await Task.WhenAny(wsTcs.Task, delayTask);
            if (finished == wsTcs.Task)
                return await wsTcs.Task;

            // Safety fallback: poll /queue every 3s so instant cached prompts or missed WS frames never hang
            if ((DateTime.UtcNow - startTime).TotalSeconds >= 3.5)
            {
                var (running, pending) = await _comfyApi.GetQueueCountsAsync(profile, ct);
                if (running == 0 && pending == 0)
                {
                    emptyQueueConsecutive++;
                    if (emptyQueueConsecutive >= 2 || _observedStart)
                    {
                        wsTcs.TrySetResult("COMPLETED");
                        return "COMPLETED";
                    }
                }
                else if (running > 0 || pending > 0)
                {
                    _observedStart = true;
                    emptyQueueConsecutive = 0;
                }
            }
        }

        return await wsTcs.Task;
    }

    private void PauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRunning) return;
        _isPaused = !_isPaused;
        PauseBtn.Content = _isPaused ? "▶ 继续" : "⏸ 暂停";
        AppendLog(_isPaused ? "已暂停（当前张生成完成后将停留在队列中）" : "已恢复批量执行");
    }

    private async void StopBatch_Click(object sender, RoutedEventArgs e)
    {
        if (!_isRunning) return;
        _runCts?.Cancel();
        if (_profile != null)
        {
            await _comfyApi.InterruptAsync(_profile);
        }
    }

    private void UpdateRunnerButtons()
    {
        Dispatcher.Invoke(() =>
        {
            StartBtn.IsEnabled = !_isRunning;
            ScanQueueBtn.IsEnabled = !_isRunning;
            PauseBtn.IsEnabled = _isRunning;
            StopBtn.IsEnabled = _isRunning;
            PauseBtn.Content = _isPaused ? "▶ 继续" : "⏸ 暂停";
        });
    }

    private void UpdateProgressUi(int current, int total, string label)
    {
        Dispatcher.Invoke(() =>
        {
            BatchProgressBar.Maximum = Math.Max(1, total);
            BatchProgressBar.Value = Math.Min(current, total);
            ProgressSummaryText.Text = label;
        });
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        Dispatcher.Invoke(() =>
        {
            if (LogBox.Text.Length > 0) LogBox.AppendText(Environment.NewLine);
            LogBox.AppendText(line);
            LogBox.ScrollToEnd();
        });
    }

    // Folder Tree Handlers
    private void FolderFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FolderFilterPlaceholder.Visibility = string.IsNullOrEmpty(FolderFilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildVisibleFolderList();
    }

    private void SelectRootFolder_Click(object sender, RoutedEventArgs e)
    {
        _selectedFolder = null;
        RebuildVisibleFolderList();
    }

    private void FolderChevron_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            if (!_expandedFolders.Remove(path)) _expandedFolders.Add(path);
            RebuildVisibleFolderList();
        }
    }

    private void FolderRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            _selectedFolder = path;
            RebuildVisibleFolderList();
        }
    }

    private void ExpandAllFolders_Click(object sender, RoutedEventArgs e)
    {
        foreach (var p in FolderTreeBuilder.CollectAllParentPaths(_folderRoots)) _expandedFolders.Add(p);
        RebuildVisibleFolderList();
    }

    private void CollapseAllFolders_Click(object sender, RoutedEventArgs e)
    {
        _expandedFolders.Clear();
        RebuildVisibleFolderList();
    }

    // Toolbar & Queue Helpers
    private async void RefreshNodes_Click(object sender, RoutedEventArgs e)
    {
        await RefreshFoldersAndNodesAsync();
        ShowBubbleRequested?.Invoke("已刷新目录树与工作流节点");
    }

    private void SwitchToWorkspace_Click(object sender, RoutedEventArgs e) => SwitchToWorkspaceRequested?.Invoke();

    private void SelectAllTasks_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _tasks) t.IsEnabled = true;
    }

    private void InvertSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _tasks) t.IsEnabled = !t.IsEnabled;
    }

    private void ResetTaskStates_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        foreach (var t in _tasks)
        {
            t.Status = AutoBatchTaskStatus.Pending;
            t.StatusDetail = "";
        }
        BatchProgressBar.Value = 0;
        ProgressSummaryText.Text = $"已重置：0 / {_tasks.Count}";
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();
}
