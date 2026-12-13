using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ComfyEverywhere.Helpers;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using Microsoft.Web.WebView2.Core;

namespace ComfyEverywhere.Views;

public partial class LoraManagerView : UserControl
{
    private readonly ConfigStore _config;
    private readonly LoraManagerService _loraApi;
    private readonly MemoryImageLoader _imageLoader;
    private readonly PluginManagerService _pluginManager;
    private readonly LocalBackendService _localBackend;
    private bool _isInstallingModded;
    private bool _suppressModdedUiEvents;

    private ServerProfile? _profile;
    private LoraCategory _category = LoraCategory.Loras;
    private LoraSortOption _sortBy = LoraSortOption.DateDesc;
    private string? _selectedFolder;
    private string? _selectedBaseModel;
    private bool _favoritesOnly;
    private bool _isWebViewMode;
    private bool _isSettingsOverlay;
    private bool _folderSidebarVisible = true;
    private bool _loadedOnceForProfile;

    private int _currentPage = 1;
    private bool _hasMore;
    private bool _isLoadingPage;
    private readonly List<LoraModelItem> _items = new();
    private List<FolderTreeNode> _folderTreeRoots = new();
    private readonly HashSet<string> _expandedFolderPaths = new(StringComparer.OrdinalIgnoreCase);
    private List<WorkflowTargetNode> _workflowNodes = new();
    private LoraModelItem? _detailItem;

    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _loadCts;
    private bool _loraWebInitialized;
    private string? _loraInitScriptId;
    private string _originPrefix = "";
    private bool _suppressComboEvents;

    public event Action<string>? ShowBubbleRequested;
    public event Action? RequestWorkspaceRegistryRefresh;
    public event Action? SwitchToWorkspaceRequested;
    public event Action? OpenBackendPathsRequested;
    public event Action<string>? OpenUrlRequested;

    public LoraManagerView(
        ConfigStore config,
        LoraManagerService loraApi,
        MemoryImageLoader imageLoader,
        PluginManagerService pluginManager,
        LocalBackendService localBackend)
    {
        InitializeComponent();
        _config = config;
        _loraApi = loraApi;
        _imageLoader = imageLoader;
        _pluginManager = pluginManager;
        _localBackend = localBackend;

        // Restore persisted sort preference!
        _sortBy = _config.Data.Settings.LoraSortBy;
        SyncSortComboSelection();

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await ReloadListAsync(reset: true);
        };
    }

    private void SyncSortComboSelection()
    {
        _suppressComboEvents = true;
        try
        {
            var tag = _sortBy.ToString();
            foreach (ComboBoxItem item in SortCombo.Items)
            {
                if ((item.Tag as string) == tag)
                {
                    SortCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally { _suppressComboEvents = false; }
    }

    public async Task BindProfileAsync(ServerProfile profile, bool forceReload = false)
    {
        bool changed = _profile == null || _profile.Id != profile.Id || _profile.BaseUrl != profile.BaseUrl || forceReload;
        _profile = profile.Clone();
        if (Uri.TryCreate(ConfigStore.NormalizeUrl(_profile.BaseUrl), UriKind.Absolute, out var uri))
            _originPrefix = uri.GetLeftPart(UriPartial.Authority);

        if (!changed && _loadedOnceForProfile)
        {
            // Keep scroll position intact; just refresh workflow target nodes quietly
            _ = RefreshWorkflowNodesAsync(silent: true);
            return;
        }

        _loadedOnceForProfile = true;
        await Task.WhenAll(
            LoadFoldersAndBaseModelsAsync(),
            ReloadListAsync(reset: true),
            RefreshWorkflowNodesAsync(silent: true));
    }

    public void OnTabActivated()
    {
        if (_profile == null) return;
        RequestWorkspaceRegistryRefresh?.Invoke();
        _ = Task.Delay(350).ContinueWith(_ => Dispatcher.BeginInvoke(() => _ = RefreshWorkflowNodesAsync(silent: true)));
    }

    private async Task LoadFoldersAndBaseModelsAsync()
    {
        if (_profile == null) return;
        try
        {
            var foldersTask = _loraApi.FetchFoldersAsync(_profile, _category);
            var baseTask = _loraApi.FetchBaseModelsAsync(_profile, _category);
            await Task.WhenAll(foldersTask, baseTask);

            var rawFolders = await foldersTask;
            _folderTreeRoots = FolderTreeBuilder.BuildTree(rawFolders);
            if (_expandedFolderPaths.Count == 0)
            {
                // Auto-expand top-level folders initially for crisp desktop browsing
                foreach (var root in _folderTreeRoots)
                    if (root.HasChildren) _expandedFolderPaths.Add(root.FullPath);
            }
            RebuildFolderTreeList(preserveScroll: false);

            var baseModels = await baseTask;
            _suppressComboEvents = true;
            try
            {
                var options = new List<BaseModelFilterOption> { new() { Name = "", Count = 0 } };
                options.AddRange(baseModels);
                BaseModelCombo.ItemsSource = options;
                BaseModelCombo.SelectedIndex = 0;
                _selectedBaseModel = null;
            }
            finally { _suppressComboEvents = false; }
        }
        catch { }
    }

    private void RebuildFolderTreeList(bool preserveScroll)
    {
        double savedOffset = FolderScrollViewer.VerticalOffset;
        var rows = FolderTreeBuilder.FlattenVisible(
            _folderTreeRoots,
            _expandedFolderPaths,
            _selectedFolder,
            FolderFilterBox.Text);
        FolderTreeList.ItemsSource = rows;
        RootFolderBtn.Style = (Style)FindResource(string.IsNullOrEmpty(_selectedFolder) ? "PillButtonActiveStyle" : "PillButtonStyle");

        if (preserveScroll)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                FolderScrollViewer.ScrollToVerticalOffset(savedOffset);
            });
        }
    }

    private async Task ReloadListAsync(bool reset)
    {
        if (_profile == null) return;
        if (_isLoadingPage && !reset) return;

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        _isLoadingPage = true;
        if (reset)
        {
            _currentPage = 1;
            _items.Clear();
            CardsWrapPanel.Children.Clear();
            LoadMoreBtn.Visibility = Visibility.Collapsed;
            GridStatusText.Text = "正在加载模型列表...";
            GridRetryBtn.Visibility = Visibility.Collapsed;
            GridInstallModdedBtn.Visibility = Visibility.Collapsed;
            GridStatusBanner.Visibility = Visibility.Visible;
        }
        else
        {
            LoadMoreBtn.IsEnabled = false;
            LoadMoreBtn.Content = "加载中...";
        }

        try
        {
            var pageRes = await _loraApi.FetchModelsPageAsync(
                _profile,
                _category,
                page: _currentPage,
                pageSize: 48,
                sortBy: _sortBy,
                folder: _selectedFolder,
                search: SearchBox.Text,
                baseModel: _selectedBaseModel,
                favoritesOnly: _favoritesOnly,
                ct: ct);

            if (ct.IsCancellationRequested) return;

            _hasMore = pageRes.HasMore;
            TotalCountText.Text = $"共 {pageRes.Total} 项";

            foreach (var item in pageRes.Items)
            {
                _items.Add(item);
                CardsWrapPanel.Children.Add(BuildModelCard(item, ct));
            }

            if (_items.Count == 0)
            {
                GridStatusText.Text = "当前筛选条件下暂无模型";
                GridRetryBtn.Visibility = Visibility.Collapsed;
                GridInstallModdedBtn.Visibility = Visibility.Collapsed;
                GridStatusBanner.Visibility = Visibility.Visible;
            }
            else
            {
                GridStatusBanner.Visibility = Visibility.Collapsed;
            }

            LoadMoreBtn.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;
            LoadMoreBtn.IsEnabled = true;
            LoadMoreBtn.Content = $"加载更多 ({_items.Count}/{pageRes.Total})";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (reset)
            {
                GridStatusText.Text = $"{ex.Message}\n\n如尚未安装 ComfyUI-Lora-Manager，可点击下方按钮一键安装魔改增强版：";
                GridRetryBtn.Visibility = Visibility.Visible;
                GridInstallModdedBtn.Visibility = Visibility.Visible;
                GridStatusBanner.Visibility = Visibility.Visible;
            }
            else
            {
                ShowBubbleRequested?.Invoke(ex.Message);
            }
        }
        finally
        {
            _isLoadingPage = false;
        }
    }

    private Border BuildModelCard(LoraModelItem item, CancellationToken ct)
    {
        var card = new Border
        {
            Width = 204,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "AccentPrimaryBrush");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(220) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Image preview area
        var imgHost = new Border
        {
            CornerRadius = new CornerRadius(11, 11, 0, 0),
            ClipToBounds = true
        };
        imgHost.SetResourceReference(Border.BackgroundProperty, "BgElevatedBrush");

        var imgGrid = new Grid();
        var placeholder = new TextBlock
        {
            Text = item.Category == LoraCategory.Checkpoints ? "MODEL" : "LoRA",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.35
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        imgGrid.Children.Add(placeholder);

        var img = new Image { Stretch = Stretch.UniformToFill };
        imgGrid.Children.Add(img);

        if (_profile != null && !string.IsNullOrWhiteSpace(item.PreviewUrl))
        {
            var prof = _profile;
            _ = Task.Run(async () =>
            {
                var bmp = await _imageLoader.LoadHttpImageAsync(prof, item.PreviewUrl, decodePixelWidth: 320, ct: ct);
                if (bmp != null)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        img.Source = bmp;
                        placeholder.Visibility = Visibility.Collapsed;
                    });
                }
            }, ct);
        }

        // Top badges (BaseModel + Strength + Favorite)
        var topOverlay = new DockPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(7) };
        if (!string.IsNullOrWhiteSpace(item.BaseModel))
        {
            var bmBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(195, 14, 18, 31)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            bmBadge.Child = new TextBlock { Text = item.BaseModel, FontSize = 10.5, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(bmBadge, Dock.Left);
            topOverlay.Children.Add(bmBadge);
        }

        var favBtn = new Button
        {
            Content = item.FavoriteGlyph,
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(190, 14, 18, 31)),
            Foreground = item.Favorite ? new SolidColorBrush(Color.FromRgb(250, 204, 21)) : Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        favBtn.Click += async (_, ev) =>
        {
            ev.Handled = true;
            await ToggleItemFavoriteAsync(item, favBtn);
        };
        DockPanel.SetDock(favBtn, Dock.Right);
        topOverlay.Children.Add(favBtn);
        imgGrid.Children.Add(topOverlay);

        // Strength pill bottom-left on preview
        if (!string.IsNullOrEmpty(item.StrengthBadge))
        {
            var stBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(200, 124, 108, 255)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(7)
            };
            stBadge.Child = new TextBlock { Text = item.StrengthBadge, FontSize = 10.5, Foreground = Brushes.White, FontWeight = FontWeights.Bold };
            imgGrid.Children.Add(stBadge);
        }

        imgHost.Child = imgGrid;
        imgHost.MouseLeftButtonUp += (_, _) => OpenDetail(item);
        Grid.SetRow(imgHost, 0);
        root.Children.Add(imgHost);

        // Bottom metadata & action buttons
        var infoStack = new StackPanel { Margin = new Thickness(10, 8, 10, 10) };
        var titleTb = new TextBlock
        {
            Text = item.ModelName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.ModelName
        };
        titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        titleTb.MouseLeftButtonUp += (_, _) => OpenDetail(item);
        infoStack.Children.Add(titleTb);

        var subTb = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Folder) ? item.FileSizeLabel : item.Folder,
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 8),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        subTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        infoStack.Children.Add(subTb);

        var btnGrid = new Grid();
        btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var appendBtn = new Button
        {
            Content = item.Category == LoraCategory.Checkpoints ? "应用模型" : "+ 追加",
            Style = (Style)FindResource("PrimaryButtonStyle"),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 6, 0)
        };
        appendBtn.Click += async (_, ev) =>
        {
            ev.Handled = true;
            await SendItemToWorkflowAsync(item, replaceMode: false, item.DefaultStrength, item.DefaultClipStrength);
        };
        Grid.SetColumn(appendBtn, 0);
        btnGrid.Children.Add(appendBtn);

        var replaceBtn = new Button
        {
            Content = item.Category == LoraCategory.Checkpoints ? "详情" : "替换",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 11.5
        };
        replaceBtn.Click += async (_, ev) =>
        {
            ev.Handled = true;
            if (item.Category == LoraCategory.Checkpoints) OpenDetail(item);
            else await SendItemToWorkflowAsync(item, replaceMode: true, item.DefaultStrength, item.DefaultClipStrength);
        };
        Grid.SetColumn(replaceBtn, 1);
        btnGrid.Children.Add(replaceBtn);

        infoStack.Children.Add(btnGrid);
        Grid.SetRow(infoStack, 1);
        root.Children.Add(infoStack);

        card.Child = root;
        return card;
    }

    private async Task ToggleItemFavoriteAsync(LoraModelItem item, Button? btn = null)
    {
        if (_profile == null) return;
        var next = !item.Favorite;
        try
        {
            await _loraApi.ToggleFavoriteAsync(_profile, item, next);
            item.Favorite = next;
            if (btn != null)
            {
                btn.Content = item.FavoriteGlyph;
                btn.Foreground = next ? new SolidColorBrush(Color.FromRgb(250, 204, 21)) : Brushes.White;
            }
            if (_detailItem?.Id == item.Id)
                DetailFavBtn.Content = next ? "★ 已收藏" : "☆ 收藏";
            ShowBubbleRequested?.Invoke(next ? $"已收藏 {item.ModelName}" : $"已取消收藏 {item.ModelName}");
        }
        catch (Exception ex)
        {
            ShowBubbleRequested?.Invoke(ex.Message);
        }
    }

    private async Task RefreshWorkflowNodesAsync(bool silent = false)
    {
        if (_profile == null) return;
        try
        {
            var nodes = await _loraApi.FetchWorkflowRegistryAsync(_profile);
            _workflowNodes = nodes;
            var prevKey = (TargetNodeCombo.SelectedItem as WorkflowTargetNode)?.RegistryKey;
            TargetNodeCombo.ItemsSource = _workflowNodes;
            if (_workflowNodes.Count > 0)
            {
                var match = _workflowNodes.FirstOrDefault(n => n.RegistryKey == prevKey)
                    ?? _workflowNodes.FirstOrDefault(n => n.SupportsLora)
                    ?? _workflowNodes[0];
                TargetNodeCombo.SelectedItem = match;
                NodeStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SuccessBrush");
            }
            else
            {
                NodeStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningBrush");
            }
            if (!silent) ShowBubbleRequested?.Invoke($"检测到 {_workflowNodes.Count} 个可接收工作流节点");
        }
        catch (Exception ex)
        {
            _workflowNodes = new();
            TargetNodeCombo.ItemsSource = null;
            NodeStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextMutedBrush");
            if (!silent) ShowBubbleRequested?.Invoke(ex.Message);
        }
    }

    private async Task SendItemToWorkflowAsync(LoraModelItem item, bool replaceMode, float strength, float? clipStrength)
    {
        if (_profile == null) return;
        try
        {
            if (_workflowNodes.Count == 0)
                await RefreshWorkflowNodesAsync(silent: true);

            var selected = TargetNodeCombo.SelectedItem as WorkflowTargetNode;
            var targets = selected != null ? new List<WorkflowTargetNode> { selected } : _workflowNodes;

            if (item.Category == LoraCategory.Loras)
            {
                var loraTargets = targets.Where(n => n.SupportsLora).ToList();
                if (loraTargets.Count == 0) loraTargets = _workflowNodes.Where(n => n.SupportsLora).ToList();
                var syntax = item.BuildLoraSyntax(strength, clipStrength);
                await _loraApi.SendLoraToWorkflowAsync(_profile, syntax, replaceMode, loraTargets);
                var modeLabel = replaceMode ? "替换" : "追加";
                ShowBubbleRequested?.Invoke($"已{modeLabel} LoRA：{item.ModelName} (×{LoraModelItem.FormatStrength(strength)})");
            }
            else if (item.Category == LoraCategory.Embeddings)
            {
                var textTargets = targets.Where(n => n.HasTextWidget).ToList();
                if (textTargets.Count == 0) textTargets = _workflowNodes.Where(n => n.HasTextWidget).ToList();
                if (textTargets.Count == 0) throw new InvalidOperationException("当前工作流未检测到提示词文本节点");
                await _loraApi.SendTextToWorkflowAsync(_profile, item.BuildEmbeddingSyntax(), textTargets, replaceMode);
                ShowBubbleRequested?.Invoke($"已发送词嵌入：{item.ModelName}");
            }
            else if (item.Category == LoraCategory.Recipes)
            {
                var loraTargets = targets.Where(n => n.SupportsLora).ToList();
                if (loraTargets.Count == 0) loraTargets = _workflowNodes.Where(n => n.SupportsLora).ToList();
                var syntax = await _loraApi.FetchRecipeSyntaxAsync(_profile, item);
                await _loraApi.SendLoraToWorkflowAsync(_profile, syntax, replaceMode, loraTargets);
                var modeLabel = replaceMode ? "替换" : "追加";
                ShowBubbleRequested?.Invoke($"已{modeLabel}配方 LoRA：{item.ModelName}");
            }
            else if (item.Category == LoraCategory.Checkpoints)
            {
                var ckptNode = targets.FirstOrDefault(n => n.WidgetNames.Any(w => w.Contains("ckpt", StringComparison.OrdinalIgnoreCase) || w.Contains("unet", StringComparison.OrdinalIgnoreCase)))
                    ?? _workflowNodes.FirstOrDefault(n => n.WidgetNames.Any(w => w.Contains("ckpt", StringComparison.OrdinalIgnoreCase) || w.Contains("unet", StringComparison.OrdinalIgnoreCase)));
                if (ckptNode == null) throw new InvalidOperationException("当前工作流未检测到模型加载节点 (Checkpoint/UNET)");
                var widgetName = ckptNode.WidgetNames.First(w => w.Contains("ckpt", StringComparison.OrdinalIgnoreCase) || w.Contains("unet", StringComparison.OrdinalIgnoreCase));
                await _loraApi.SendCheckpointToWorkflowAsync(_profile, item, new List<WorkflowTargetNode> { ckptNode }, widgetName);
                ShowBubbleRequested?.Invoke($"已切换模型：{item.ModelName}");
            }

            if (_config.Data.Settings.AutoSwitchAfterLoraSend)
            {
                SwitchToWorkspaceRequested?.Invoke();
            }
        }
        catch (Exception ex)
        {
            ShowBubbleRequested?.Invoke(ex.Message);
        }
    }

    private async void OpenDetail(LoraModelItem item)
    {
        _detailItem = item;
        DetailTitle.Text = item.ModelName;
        DetailSubInfo.Text = $"{item.BaseModel}  ·  {item.FileSizeLabel}  ·  {(string.IsNullOrWhiteSpace(item.Folder) ? "根目录" : item.Folder)}";
        DetailFavBtn.Content = item.Favorite ? "★ 已收藏" : "☆ 收藏";

        DetailStrengthPanel.Visibility = item.Category == LoraCategory.Loras ? Visibility.Visible : Visibility.Collapsed;
        StrengthSlider.Value = Math.Clamp(item.DefaultStrength, -2, 3);
        StrengthValText.Text = StrengthSlider.Value.ToString("0.00");

        if (item.DefaultClipStrength.HasValue)
        {
            UseClipCheck.IsChecked = true;
            ClipSliderPanel.Visibility = Visibility.Visible;
            ClipSlider.Value = Math.Clamp(item.DefaultClipStrength.Value, -2, 3);
            ClipValText.Text = ClipSlider.Value.ToString("0.00");
        }
        else
        {
            UseClipCheck.IsChecked = false;
            ClipSliderPanel.Visibility = Visibility.Collapsed;
            ClipSlider.Value = 1.0;
        }

        if (item.TrainedWords.Count > 0)
        {
            DetailTriggerText.Text = string.Join(", ", item.TrainedWords);
            DetailTriggerPanel.Visibility = Visibility.Visible;
        }
        else DetailTriggerPanel.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(item.Notes))
        {
            DetailNotesText.Text = item.Notes;
            DetailNotesPanel.Visibility = Visibility.Visible;
        }
        else DetailNotesPanel.Visibility = Visibility.Collapsed;

        DetailImage.Source = null;
        DetailOverlay.Visibility = Visibility.Visible;

        if (_profile != null && !string.IsNullOrWhiteSpace(item.PreviewUrl))
        {
            var bmp = await _imageLoader.LoadHttpImageAsync(_profile, item.PreviewUrl, decodePixelWidth: 640);
            if (_detailItem?.Id == item.Id && bmp != null)
                DetailImage.Source = bmp;
        }
    }

    // --- Embedded WebView2 for WebView mode, Recipes & LoRA Settings Modal ---
    private async Task EnsureLoraWebViewAsync()
    {
        if (_loraWebInitialized) return;
        var env = await WebViewEnvironmentProvider.GetSharedAsync();
        await LoraWebView.EnsureCoreWebView2Async(env);
        var core = LoraWebView.CoreWebView2;

        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.IsStatusBarEnabled = false;

        core.ServerCertificateErrorDetected += (_, e) =>
        {
            if (_profile?.TrustSelfSignedSsl == true)
                e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
        };
        core.NewWindowRequested += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Uri) &&
                (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                e.Handled = true;
                var targetUrl = e.Uri;
                Dispatcher.BeginInvoke(() =>
                {
                    var res = BrowserLauncherService.OpenUrl(
                        targetUrl,
                        _config.Data.Settings,
                        Window.GetWindow(this),
                        _profile?.TrustSelfSignedSsl == true);
                    if (!res.Ok) ShowBubbleRequested?.Invoke(res.Message);
                });
            }
        };
        var headers = _profile?.BuildAuthHeaders() ?? new Dictionary<string, string>();
        if (headers.Count > 0 && !string.IsNullOrEmpty(_originPrefix))
        {
            core.AddWebResourceRequestedFilter($"{_originPrefix}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (_profile == null || string.IsNullOrEmpty(_originPrefix)) return;
                if (!e.Request.Uri.StartsWith(_originPrefix, StringComparison.OrdinalIgnoreCase)) return;
                foreach (var kv in _profile.BuildAuthHeaders())
                {
                    if (!e.Request.Headers.Contains(kv.Key))
                        e.Request.Headers.SetHeader(kv.Key, kv.Value);
                }
            };
        }
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                var raw = e.TryGetWebMessageAsString();
                if (string.IsNullOrWhiteSpace(raw)) return;
                using var doc = JsonDocument.Parse(raw);
                var type = ComfyApiService.GetString(doc.RootElement, "type");
                if (type == "workflow_action")
                {
                    var summary = ComfyApiService.GetString(doc.RootElement, "summary") ?? "已发送至工作流";
                    Dispatcher.BeginInvoke(() =>
                    {
                        ShowBubbleRequested?.Invoke(summary);
                        if (_config.Data.Settings.AutoSwitchAfterLoraSend)
                            SwitchToWorkspaceRequested?.Invoke();
                    });
                }
                else if (type == "lora_settings_closed")
                {
                    Dispatcher.BeginInvoke(CloseWebOverlay);
                }
            }
            catch { }
        };
        core.NavigationCompleted += async (_, e) =>
        {
            if (e.IsSuccess && _isSettingsOverlay)
            {
                await LoraWebView.CoreWebView2.ExecuteScriptAsync(WebViewScripts.OpenLoraSettingsScript);
            }
        };

        _loraWebInitialized = true;
    }

    private async Task ShowWebPaneAsync(string section, bool asSettingsOverlay)
    {
        if (_profile == null) return;
        await EnsureLoraWebViewAsync();

        if (_loraInitScriptId != null)
        {
            LoraWebView.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(_loraInitScriptId);
            _loraInitScriptId = null;
        }
        _loraInitScriptId = await LoraWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            WebViewScripts.BuildLoraWebViewInitScript(_profile.BuildAuthHeaders()));

        _isSettingsOverlay = asSettingsOverlay;
        NativePane.Visibility = Visibility.Collapsed;
        NativeFilterBar.Visibility = Visibility.Collapsed;
        WebPane.Visibility = Visibility.Visible;
        WebOverlayBar.Visibility = asSettingsOverlay ? Visibility.Visible : Visibility.Collapsed;
        WebModeToggleBtn.Content = "⚡ 原生视图";

        var targetUrl = _profile.LorasUrl(section);
        if (LoraWebView.Source != null && LoraWebView.Source.AbsoluteUri.StartsWith(targetUrl, StringComparison.OrdinalIgnoreCase))
        {
            if (asSettingsOverlay)
                await LoraWebView.CoreWebView2.ExecuteScriptAsync(WebViewScripts.OpenLoraSettingsScript);
        }
        else
        {
            LoraWebView.CoreWebView2.Navigate(targetUrl);
        }
    }

    private void CloseWebOverlay()
    {
        _isSettingsOverlay = false;
        _isWebViewMode = false;
        WebPane.Visibility = Visibility.Collapsed;
        WebOverlayBar.Visibility = Visibility.Collapsed;
        NativePane.Visibility = Visibility.Visible;
        NativeFilterBar.Visibility = Visibility.Visible;
        WebModeToggleBtn.Content = "🌐 网页视图";
        if (_loraWebInitialized && LoraWebView.CoreWebView2 != null)
            _ = LoraWebView.CoreWebView2.ExecuteScriptAsync(WebViewScripts.CloseLoraSettingsScript);
    }

    private void UpdateCategoryPills()
    {
        var active = (Style)FindResource("PillButtonActiveStyle");
        var normal = (Style)FindResource("PillButtonStyle");
        CatLorasBtn.Style = _category == LoraCategory.Loras ? active : normal;
        CatCheckpointsBtn.Style = _category == LoraCategory.Checkpoints ? active : normal;
        CatEmbeddingsBtn.Style = _category == LoraCategory.Embeddings ? active : normal;
        CatRecipesBtn.Style = _category == LoraCategory.Recipes ? active : normal;
    }

    // --- UI Event Handlers ---
    private async void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<LoraCategory>(tag, out var cat)) return;
        _category = cat;
        UpdateCategoryPills();

        if (_isWebViewMode)
        {
            await ShowWebPaneAsync(_category.ApiPrefix(), asSettingsOverlay: false);
            return;
        }

        _isSettingsOverlay = false;
        WebPane.Visibility = Visibility.Collapsed;
        NativePane.Visibility = Visibility.Visible;
        NativeFilterBar.Visibility = Visibility.Visible;
        _selectedFolder = null;
        _selectedBaseModel = null;
        _expandedFolderPaths.Clear();

        await Task.WhenAll(LoadFoldersAndBaseModelsAsync(), ReloadListAsync(reset: true));
    }

    private void ToggleFolderSidebar_Click(object sender, RoutedEventArgs e)
    {
        _folderSidebarVisible = !_folderSidebarVisible;
        FolderSidebar.Visibility = _folderSidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        FolderColumn.Width = _folderSidebarVisible ? new GridLength(255) : new GridLength(0);
        FolderSidebarToggleBtn.Style = (Style)FindResource(_folderSidebarVisible ? "PillButtonActiveStyle" : "PillButtonStyle");
    }

    private void ExpandAllFolders_Click(object sender, RoutedEventArgs e)
    {
        foreach (var p in FolderTreeBuilder.CollectAllParentPaths(_folderTreeRoots))
            _expandedFolderPaths.Add(p);
        RebuildFolderTreeList(preserveScroll: true);
    }

    private void CollapseAllFolders_Click(object sender, RoutedEventArgs e)
    {
        _expandedFolderPaths.Clear();
        RebuildFolderTreeList(preserveScroll: true);
    }

    private void FolderFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FolderFilterPlaceholder.Visibility = string.IsNullOrEmpty(FolderFilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildFolderTreeList(preserveScroll: false);
    }

    private async void SelectRootFolder_Click(object sender, RoutedEventArgs e)
    {
        _selectedFolder = null;
        RebuildFolderTreeList(preserveScroll: true);
        await ReloadListAsync(reset: true);
    }

    private void FolderChevron_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string path) return;
        if (!_expandedFolderPaths.Add(path))
            _expandedFolderPaths.Remove(path);
        RebuildFolderTreeList(preserveScroll: true);
    }

    private async void FolderRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string path) return;
        _selectedFolder = path;
        RebuildFolderTreeList(preserveScroll: true);
        await ReloadListAsync(reset: true);
    }

    private async void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        var tag = (SortCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (Enum.TryParse<LoraSortOption>(tag, out var sort))
        {
            _sortBy = sort;
            _config.Data.Settings.LoraSortBy = sort;
            _config.Save();
            await ReloadListAsync(reset: true);
        }
    }

    private async void BaseModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        var opt = BaseModelCombo.SelectedItem as BaseModelFilterOption;
        _selectedBaseModel = string.IsNullOrWhiteSpace(opt?.Name) ? null : opt.Name;
        await ReloadListAsync(reset: true);
    }

    private async void FavFilter_Click(object sender, RoutedEventArgs e)
    {
        _favoritesOnly = !_favoritesOnly;
        FavFilterBtn.Content = _favoritesOnly ? "★ 仅收藏" : "☆ 收藏";
        FavFilterBtn.Style = (Style)FindResource(_favoritesOnly ? "PillButtonActiveStyle" : "PillButtonStyle");
        await ReloadListAsync(reset: true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _searchDebounce.Stop();
            await ReloadListAsync(reset: true);
        }
    }

    private async void RefreshRegistry_Click(object sender, RoutedEventArgs e)
    {
        RequestWorkspaceRegistryRefresh?.Invoke();
        await Task.Delay(300);
        await RefreshWorkflowNodesAsync(silent: false);
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null) return;
        ScanBtn.IsEnabled = false;
        ScanBtn.Content = "扫描中...";
        try
        {
            await _loraApi.TriggerScanAsync(_profile, _category);
            ShowBubbleRequested?.Invoke("服务端扫描完成，正在刷新列表");
            await Task.WhenAll(LoadFoldersAndBaseModelsAsync(), ReloadListAsync(reset: true));
        }
        catch (Exception ex)
        {
            ShowBubbleRequested?.Invoke(ex.Message);
        }
        finally
        {
            ScanBtn.IsEnabled = true;
            ScanBtn.Content = "扫描";
        }
    }

    private async void OpenLoraSettings_Click(object sender, RoutedEventArgs e)
    {
        await ShowWebPaneAsync("loras", asSettingsOverlay: true);
    }

    private async void ToggleWebViewMode_Click(object sender, RoutedEventArgs e)
    {
        if (_isWebViewMode || _isSettingsOverlay)
        {
            CloseWebOverlay();
        }
        else
        {
            _isWebViewMode = true;
            await ShowWebPaneAsync(_category.ApiPrefix(), asSettingsOverlay: false);
        }
    }

    private void CloseWebOverlay_Click(object sender, RoutedEventArgs e) => CloseWebOverlay();

    private async void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasMore || _isLoadingPage) return;
        _currentPage++;
        await ReloadListAsync(reset: false);
    }

    private async void CardsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_hasMore || _isLoadingPage || e.ExtentHeight <= 0) return;
        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 280)
        {
            _currentPage++;
            await ReloadListAsync(reset: false);
        }
    }

    private async void GridRetry_Click(object sender, RoutedEventArgs e) => await ReloadListAsync(reset: true);

    public async Task RefreshCurrentAsync()
    {
        if (_isWebViewMode && _loraWebInitialized && LoraWebView.CoreWebView2 != null)
        {
            LoraWebView.CoreWebView2.Reload();
            return;
        }
        await Task.WhenAll(LoadFoldersAndBaseModelsAsync(), ReloadListAsync(reset: true));
    }

    // --- Detail Modal Handlers ---
    private void CloseDetail_Click(object sender, RoutedEventArgs e) => DetailOverlay.Visibility = Visibility.Collapsed;
    private void DetailBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => DetailOverlay.Visibility = Visibility.Collapsed;
    private void DetailCard_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void StrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StrengthValText != null) StrengthValText.Text = e.NewValue.ToString("0.00");
    }

    private void ClipSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ClipValText != null) ClipValText.Text = e.NewValue.ToString("0.00");
    }

    private void UseClipCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ClipSliderPanel != null)
            ClipSliderPanel.Visibility = UseClipCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyTriggers_Click(object sender, RoutedEventArgs e)
    {
        if (_detailItem == null || _detailItem.TrainedWords.Count == 0) return;
        Clipboard.SetText(string.Join(", ", _detailItem.TrainedWords));
        ShowBubbleRequested?.Invoke("已复制触发词到剪贴板");
    }

    private async void InjectTriggers_Click(object sender, RoutedEventArgs e)
    {
        if (_profile == null || _detailItem == null || _detailItem.TrainedWords.Count == 0) return;
        try
        {
            if (_workflowNodes.Count == 0) await RefreshWorkflowNodesAsync(silent: true);
            var textNodes = _workflowNodes.Where(n => n.HasTextWidget).ToList();
            if (textNodes.Count == 0) throw new InvalidOperationException("当前工作流未检测到提示词文本节点");
            await _loraApi.SendTextToWorkflowAsync(_profile, string.Join(", ", _detailItem.TrainedWords), textNodes, replaceMode: false);
            ShowBubbleRequested?.Invoke("已将触发词写入当前工作流提示词节点");
        }
        catch (Exception ex) { ShowBubbleRequested?.Invoke(ex.Message); }
    }

    private async void DetailFav_Click(object sender, RoutedEventArgs e)
    {
        if (_detailItem != null) await ToggleItemFavoriteAsync(_detailItem);
    }

    private async void DetailSendAppend_Click(object sender, RoutedEventArgs e)
    {
        if (_detailItem == null) return;
        float? clip = UseClipCheck.IsChecked == true ? (float)ClipSlider.Value : null;
        await SendItemToWorkflowAsync(_detailItem, replaceMode: false, (float)StrengthSlider.Value, clip);
        DetailOverlay.Visibility = Visibility.Collapsed;
    }

    private async void DetailSendReplace_Click(object sender, RoutedEventArgs e)
    {
        if (_detailItem == null) return;
        float? clip = UseClipCheck.IsChecked == true ? (float)ClipSlider.Value : null;
        await SendItemToWorkflowAsync(_detailItem, replaceMode: true, (float)StrengthSlider.Value, clip);
        DetailOverlay.Visibility = Visibility.Collapsed;
    }

    // --- Modded LoRA Manager 1-Click Installer Handlers ---

    private void OpenModdedInstaller_Click(object sender, RoutedEventArgs e)
    {
        RefreshModdedInstallerStatusUi();
        ModdedInstallOverlay.Visibility = Visibility.Visible;
    }

    private void CloseModdedInstaller_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstallingModded)
        {
            ShowBubbleRequested?.Invoke("正在安装魔改版 LoRA Manager，请稍候完成...");
            return;
        }
        ModdedInstallOverlay.Visibility = Visibility.Collapsed;
    }

    private void ModdedOverlayBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isInstallingModded)
            ModdedInstallOverlay.Visibility = Visibility.Collapsed;
    }

    private void RefreshModdedInstallerStatusUi()
    {
        _suppressModdedUiEvents = true;
        try
        {
            var cfg = _config.Data.Settings.BackendConfig;
            cfg.EnsureDefaults();
            ModdedComfyPathText.Text = string.IsNullOrWhiteSpace(cfg.ComfyRootPath) ? "未配置（请先点击右侧修改路径）" : cfg.ComfyRootPath;
            ModdedAutoReqCheck.IsChecked = cfg.AutoInstallRequirements;
            foreach (ComboBoxItem item in ModdedMirrorCombo.Items)
            {
                if (item.Tag is string tag && tag == cfg.GitMirror.ToString())
                {
                    ModdedMirrorCombo.SelectedItem = item;
                    break;
                }
            }

            var status = _pluginManager.CheckLocalLoraManagerStatus(cfg.ComfyRootPath);
            switch (status)
            {
                case LocalLoraManagerStatus.NotConfigured:
                    ModdedStatusPill.Text = "未配置本地路径";
                    ModdedStatusPill.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                    ModdedStartInstallBtn.Content = "⬇ 一键安装魔改版 LoRA Manager";
                    ModdedStartInstallBtn.IsEnabled = false;
                    break;
                case LocalLoraManagerStatus.NotInstalled:
                    ModdedStatusPill.Text = "未安装";
                    ModdedStatusPill.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    ModdedStartInstallBtn.Content = "⬇ 一键安装魔改版 LoRA Manager";
                    ModdedStartInstallBtn.IsEnabled = true;
                    break;
                case LocalLoraManagerStatus.OfficialInstalled:
                    ModdedStatusPill.Text = "已装原版（可升级）";
                    ModdedStatusPill.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                    ModdedStartInstallBtn.Content = "⬆ 备份原版并安装魔改版";
                    ModdedStartInstallBtn.IsEnabled = true;
                    break;
                case LocalLoraManagerStatus.ModdedInstalled:
                    ModdedStatusPill.Text = "✓ 已安装魔改版";
                    ModdedStatusPill.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
                    ModdedStartInstallBtn.Content = "↻ 重新拉取 / 覆盖安装魔改版";
                    ModdedStartInstallBtn.IsEnabled = true;
                    break;
            }
        }
        finally
        {
            _suppressModdedUiEvents = false;
        }
    }

    private void ModdedMirrorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressModdedUiEvents) return;
        if (ModdedMirrorCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<GitMirrorMode>(tag, out var mode))
        {
            _config.Data.Settings.BackendConfig.GitMirror = mode;
            _config.Save();
        }
    }

    private void ModdedAutoReqCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressModdedUiEvents) return;
        _config.Data.Settings.BackendConfig.AutoInstallRequirements = ModdedAutoReqCheck.IsChecked == true;
        _config.Save();
    }

    private void OpenModdedRepo_Click(object sender, RoutedEventArgs e)
    {
        OpenUrlRequested?.Invoke(PluginManagerService.ModdedLoraManagerRepoUrl);
    }

    private void ModdedEditBackendPath_Click(object sender, RoutedEventArgs e)
    {
        ModdedInstallOverlay.Visibility = Visibility.Collapsed;
        OpenBackendPathsRequested?.Invoke();
    }

    private async void StartModdedInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstallingModded) return;
        var cfg = _config.Data.Settings.BackendConfig;
        cfg.EnsureDefaults();
        if (string.IsNullOrWhiteSpace(cfg.ComfyRootPath) || !Directory.Exists(cfg.ComfyRootPath))
        {
            ShowBubbleRequested?.Invoke("请先配置有效的本地 ComfyUI 目录");
            return;
        }

        _isInstallingModded = true;
        ModdedStartInstallBtn.IsEnabled = false;
        ModdedStartInstallBtn.Content = "正在安装...";
        ModdedRestartBackendBtn.Visibility = Visibility.Collapsed;
        ModdedInstallLogBox.Clear();
        ModdedInstallLogBox.AppendText($"[开始] 准备安装魔改版 ComfyUI-Lora-Manager ({PluginManagerService.ModdedLoraManagerRepoUrl}){Environment.NewLine}");

        try
        {
            var res = await _pluginManager.InstallOrUpgradeModdedLoraManagerAsync(
                cfg,
                (line, _) => Dispatcher.BeginInvoke(() =>
                {
                    ModdedInstallLogBox.AppendText(line + Environment.NewLine);
                    ModdedInstallLogBox.ScrollToEnd();
                }),
                CancellationToken.None);

            ShowBubbleRequested?.Invoke(res.Message);
            RefreshModdedInstallerStatusUi();
            if (res.Ok)
            {
                ModdedRestartBackendBtn.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            ModdedInstallLogBox.AppendText($"[错误] {ex.Message}{Environment.NewLine}");
            ShowBubbleRequested?.Invoke($"安装失败：{ex.Message}");
        }
        finally
        {
            _isInstallingModded = false;
            RefreshModdedInstallerStatusUi();
        }
    }

    private async void ModdedRestartBackend_Click(object sender, RoutedEventArgs e)
    {
        ShowBubbleRequested?.Invoke("正在重启本地 ComfyUI 后端...");
        var res = await _localBackend.RestartAsync(_config.Data.Settings.BackendConfig);
        ShowBubbleRequested?.Invoke(res.Message);
        ModdedInstallOverlay.Visibility = Visibility.Collapsed;
    }
}
