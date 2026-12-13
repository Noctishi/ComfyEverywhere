using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;
using Microsoft.Win32;

namespace ComfyEverywhere.Views;

public partial class GalleryView : UserControl
{
    private readonly ConfigStore _config;
    private readonly ComfyApiService _comfyApi;
    private readonly RemoteGalleryService _remoteGallery;
    private readonly MemoryImageLoader _imageLoader;

    private ServerProfile? _profile;
    private GallerySourceType? _sourceType;
    private string _currentRemotePath = "";
    private List<RemoteDirectoryEntry> _currentFolders = new();
    private List<GalleryItem> _items = new();
    private int _renderedItemCount;
    private const int GalleryBatchSize = 60;
    private int _lightboxIndex = -1;
    private byte[]? _lightboxCurrentBytes;
    private int _lightboxPixelW;
    private int _lightboxPixelH;
    private CancellationTokenSource? _loadCts;
    private bool _loadedOnce;
    private bool _suppressLocalCombo;

    // Multi-select & pan state
    private bool _multiSelectMode;
    private readonly HashSet<string> _selectedItemIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Border Card, Border Badge)> _cardWidgets = new(StringComparer.OrdinalIgnoreCase);
    private bool _isPanning;
    private Point _panStart;
    private double _panOriginX;
    private double _panOriginY;

    // Modal callback state
    private Func<string, Task>? _nameModalConfirmAction;
    private List<(string ItemPath, string LeafName, bool IsFolder)> _pendingMoveTargets = new();
    private string? _absoluteLocalMoveDest;

    public event Action? OpenGallerySettingsRequested;
    public event Action<string>? ShowBubbleRequested;

    public bool IsLightboxOpen => LightboxOverlay.Visibility == Visibility.Visible;
    private bool IsWritableSource => _sourceType != null && _sourceType != GallerySourceType.ComfyHistory;

    public GalleryView(
        ConfigStore config,
        ComfyApiService comfyApi,
        RemoteGalleryService remoteGallery,
        MemoryImageLoader imageLoader)
    {
        InitializeComponent();
        _config = config;
        _comfyApi = comfyApi;
        _remoteGallery = remoteGallery;
        _imageLoader = imageLoader;
        _sourceType = _config.Data.Settings.GalleryConfig.ResolvedActiveSource();
        UpdateSourcePills();
    }

    public async Task BindProfileAsync(ServerProfile? profile, bool forceReload = false)
    {
        _profile = profile?.Clone();
        var prev = _sourceType;
        _sourceType = _config.Data.Settings.GalleryConfig.ResolvedActiveSource();
        UpdateSourcePills();
        if (forceReload || !_loadedOnce || prev != _sourceType)
        {
            _loadedOnce = true;
            await RefreshAsync();
        }
    }

    private void UpdateSourcePills()
    {
        var gCfg = _config.Data.Settings.GalleryConfig;
        var active = (Style)FindResource("PillButtonActiveStyle");
        var normal = (Style)FindResource("PillButtonStyle");

        SrcHistoryBtn.Visibility = gCfg.EnableComfyHistory ? Visibility.Visible : Visibility.Collapsed;
        SrcLocalBtn.Visibility = gCfg.EnableLocalFolder ? Visibility.Visible : Visibility.Collapsed;
        SrcSmbBtn.Visibility = gCfg.EnableSmb ? Visibility.Visible : Visibility.Collapsed;
        SrcFtpBtn.Visibility = gCfg.EnableFtp ? Visibility.Visible : Visibility.Collapsed;
        SrcWebDavBtn.Visibility = gCfg.EnableWebDav ? Visibility.Visible : Visibility.Collapsed;

        SrcHistoryBtn.Style = _sourceType == GallerySourceType.ComfyHistory ? active : normal;
        SrcLocalBtn.Style = _sourceType == GallerySourceType.LocalFolder ? active : normal;
        SrcSmbBtn.Style = _sourceType == GallerySourceType.Smb ? active : normal;
        SrcFtpBtn.Style = _sourceType == GallerySourceType.Ftp ? active : normal;
        SrcWebDavBtn.Style = _sourceType == GallerySourceType.WebDav ? active : normal;

        RemoteNavBar.Visibility = IsWritableSource ? Visibility.Visible : Visibility.Collapsed;
        LocalFolderControls.Visibility = _sourceType == GallerySourceType.LocalFolder ? Visibility.Visible : Visibility.Collapsed;
        if (!IsWritableSource && _multiSelectMode)
        {
            _multiSelectMode = false;
            _selectedItemIds.Clear();
            UpdateMultiSelectBarUi();
        }
        SyncLocalFoldersCombo();
    }

    private void SyncLocalFoldersCombo()
    {
        _suppressLocalCombo = true;
        try
        {
            var gCfg = _config.Data.Settings.GalleryConfig;
            gCfg.LocalFolders ??= new List<string>();
            if (!string.IsNullOrWhiteSpace(gCfg.LocalFolderPath) &&
                !gCfg.LocalFolders.Any(p => string.Equals(p, gCfg.LocalFolderPath, StringComparison.OrdinalIgnoreCase)))
            {
                gCfg.LocalFolders.Insert(0, gCfg.LocalFolderPath);
            }
            LocalFoldersCombo.ItemsSource = null;
            LocalFoldersCombo.ItemsSource = gCfg.LocalFolders;
            if (!string.IsNullOrWhiteSpace(gCfg.LocalFolderPath))
            {
                LocalFoldersCombo.SelectedItem = gCfg.LocalFolders
                    .FirstOrDefault(p => string.Equals(p, gCfg.LocalFolderPath, StringComparison.OrdinalIgnoreCase));
            }
            RemoveLocalFolderBtn.IsEnabled = gCfg.LocalFolders.Count > 0;
        }
        finally { _suppressLocalCombo = false; }
    }

    private double ComputeAdaptiveCardWidth()
    {
        var avail = GalleryScroll.ActualWidth - 48;
        if (avail < 400) return 208;
        int cols = Math.Max(3, (int)Math.Floor(avail / 224.0));
        double w = Math.Floor((avail - (cols * 12)) / cols);
        return Math.Clamp(w, 178, 250);
    }

    private void GalleryScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ImagesWrapPanel.Children.Count == 0) return;
        double cardW = ComputeAdaptiveCardWidth();
        foreach (var child in ImagesWrapPanel.Children.OfType<Border>())
        {
            child.Width = cardW;
            if (child.Child is Grid g && g.RowDefinitions.Count > 0)
                g.RowDefinitions[0].Height = new GridLength(cardW);
        }
    }

    private void ReleaseRenderedImageSources()
    {
        foreach (var card in ImagesWrapPanel.Children.OfType<Border>())
        {
            if (card.Child is Grid g && g.Children.Count > 0 && g.Children[0] is Border imgHost && imgHost.Child is Grid imgGrid)
            {
                foreach (var img in imgGrid.Children.OfType<Image>())
                    img.Source = null;
            }
        }
    }

    private void AppendNextGalleryBatch(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        if (_renderedItemCount >= _items.Count)
        {
            GalleryLoadMoreBtn.Visibility = Visibility.Collapsed;
            SummaryText.Text = $"共 {_items.Count} 张图片";
            return;
        }

        double cardW = ComputeAdaptiveCardWidth();
        int end = Math.Min(_items.Count, _renderedItemCount + GalleryBatchSize);
        for (int i = _renderedItemCount; i < end; i++)
        {
            ImagesWrapPanel.Children.Add(BuildGalleryCard(_items[i], i, cardW, ct));
        }
        _renderedItemCount = end;

        if (_renderedItemCount < _items.Count)
        {
            int rem = _items.Count - _renderedItemCount;
            GalleryLoadMoreBtn.Content = $"加载更多图片（已显示 {_renderedItemCount} / {_items.Count}，剩余 {rem} 张）";
            GalleryLoadMoreBtn.Visibility = Visibility.Visible;
            SummaryText.Text = $"已加载 {_renderedItemCount} / {_items.Count} 张";
        }
        else
        {
            GalleryLoadMoreBtn.Visibility = Visibility.Collapsed;
            SummaryText.Text = $"共 {_items.Count} 张图片";
        }
    }

    private void GalleryScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_loadCts == null || _loadCts.IsCancellationRequested) return;
        if (_renderedItemCount >= _items.Count) return;
        if (GalleryScroll.ScrollableHeight > 0 &&
            GalleryScroll.VerticalOffset >= GalleryScroll.ScrollableHeight - 360)
        {
            AppendNextGalleryBatch(_loadCts.Token);
        }
    }

    private void GalleryLoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (_loadCts == null || _loadCts.IsCancellationRequested) return;
        AppendNextGalleryBatch(_loadCts.Token);
    }

    public async Task RefreshAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        FoldersWrapPanel.Children.Clear();
        FoldersWrapPanel.Visibility = Visibility.Collapsed;
        ReleaseRenderedImageSources();
        ImagesWrapPanel.Children.Clear();
        GalleryLoadMoreBtn.Visibility = Visibility.Collapsed;
        _renderedItemCount = 0;
        _cardWidgets.Clear();
        _selectedItemIds.Clear();
        _currentFolders.Clear();
        _items.Clear();
        GalleryScroll.ScrollToTop();
        UpdateMultiSelectBarUi();
        SummaryText.Text = "";

        var gCfg = _config.Data.Settings.GalleryConfig;
        _sourceType = gCfg.ResolvedActiveSource();
        UpdateSourcePills();

        if (_sourceType == null)
        {
            StatusText.Text = "当前未开启任何画廊数据源，请点击右上角「画廊设置」按需开启要使用的数据源。";
            StatusPickFolderBtn.Visibility = Visibility.Collapsed;
            StatusConfigBtn.Visibility = Visibility.Visible;
            StatusRetryBtn.Visibility = Visibility.Collapsed;
            StatusBox.Visibility = Visibility.Visible;
            return;
        }

        StatusText.Text = _sourceType switch
        {
            GallerySourceType.LocalFolder => "正在扫描本地文件夹...",
            GallerySourceType.Smb => "正在连接 SMB 共享目录...",
            GallerySourceType.Ftp => "正在连接 FTP 远程目录...",
            GallerySourceType.WebDav => "正在连接 WebDAV 远程目录...",
            _ => "正在加载 ComfyUI 历史输出..."
        };
        StatusPickFolderBtn.Visibility = Visibility.Collapsed;
        StatusConfigBtn.Visibility = Visibility.Collapsed;
        StatusRetryBtn.Visibility = Visibility.Collapsed;
        StatusBox.Visibility = Visibility.Visible;

        try
        {
            if (_sourceType == GallerySourceType.ComfyHistory)
            {
                if (_profile == null) throw new InvalidOperationException("请先配置 ComfyUI 服务器");
                _items = await _comfyApi.FetchHistoryAsync(_profile, maxItems: 80, ct: ct);
            }
            else if (_sourceType == GallerySourceType.LocalFolder)
            {
                var listing = await _remoteGallery.ListLocalDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                _currentFolders = listing.Folders;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }
            else if (_sourceType == GallerySourceType.Smb)
            {
                var listing = await _remoteGallery.ListSmbDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                _currentFolders = listing.Folders;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }
            else if (_sourceType == GallerySourceType.Ftp)
            {
                var listing = await _remoteGallery.ListFtpDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                _currentFolders = listing.Folders;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }
            else if (_sourceType == GallerySourceType.WebDav)
            {
                var listing = await _remoteGallery.ListWebDavDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                _currentFolders = listing.Folders;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }

            if (ct.IsCancellationRequested) return;

            AppendNextGalleryBatch(ct);

            if (_items.Count == 0 && FoldersWrapPanel.Children.Count == 0)
            {
                StatusText.Text = _sourceType switch
                {
                    GallerySourceType.ComfyHistory => "暂无生图历史记录，运行一次工作流后这里会自动显示最新作品",
                    GallerySourceType.LocalFolder => "当前本地文件夹中没有图片或子目录",
                    _ => "当前远程目录中没有图片或子目录"
                };
                StatusBox.Visibility = Visibility.Visible;
            }
            else
            {
                StatusBox.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            StatusPickFolderBtn.Visibility = _sourceType == GallerySourceType.LocalFolder ? Visibility.Visible : Visibility.Collapsed;
            StatusConfigBtn.Visibility = (_sourceType == GallerySourceType.Smb || _sourceType == GallerySourceType.Ftp || _sourceType == GallerySourceType.WebDav) ? Visibility.Visible : Visibility.Collapsed;
            StatusRetryBtn.Visibility = Visibility.Visible;
            StatusBox.Visibility = Visibility.Visible;
        }
    }

    private void RenderRemoteFolders(RemoteGalleryListing listing)
    {
        if (_sourceType == GallerySourceType.LocalFolder)
        {
            var root = _config.Data.Settings.GalleryConfig.LocalFolderPath;
            CurrentPathText.Text = string.IsNullOrEmpty(listing.CurrentPath)
                ? root
                : Path.Combine(root, listing.CurrentPath.Replace('/', Path.DirectorySeparatorChar));
        }
        else
        {
            CurrentPathText.Text = string.IsNullOrEmpty(listing.CurrentPath) ? "/ (根目录)" : "/" + listing.CurrentPath;
        }
        UpFolderBtn.IsEnabled = !string.IsNullOrEmpty(listing.CurrentPath);

        if (listing.Folders.Count > 0)
        {
            FoldersWrapPanel.Visibility = Visibility.Visible;
            foreach (var dir in listing.Folders)
            {
                var btn = new Button
                {
                    Content = $"📁 {dir.Name}",
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Padding = new Thickness(12, 7, 12, 7),
                    Margin = new Thickness(0, 0, 8, 8),
                    ToolTip = "左键打开 · 右键重命名 / 移动 / 删除"
                };
                var dirCopy = dir;
                btn.Click += async (_, _) =>
                {
                    _currentRemotePath = dirCopy.FullPath;
                    await RefreshAsync();
                };

                // Context Menu for folder management
                var cm = new ContextMenu();
                var openMi = new MenuItem { Header = "📂 打开文件夹" };
                openMi.Click += async (_, _) => { _currentRemotePath = dirCopy.FullPath; await RefreshAsync(); };
                var renameMi = new MenuItem { Header = "✎ 重命名文件夹" };
                renameMi.Click += (_, _) => OpenRenameModal(dirCopy.FullPath, dirCopy.Name, isFolder: true);
                var moveMi = new MenuItem { Header = "↪ 移动到..." };
                moveMi.Click += (_, _) => OpenMoveModal(new List<(string, string, bool)> { (dirCopy.FullPath, dirCopy.Name, true) });
                var delMi = new MenuItem { Header = "🗑 删除文件夹" };
                delMi.Click += async (_, _) => await ConfirmDeleteAsync(new List<(string, string, bool)> { (dirCopy.FullPath, dirCopy.Name, true) });
                cm.Items.Add(openMi);
                cm.Items.Add(new Separator());
                cm.Items.Add(renameMi);
                cm.Items.Add(moveMi);
                cm.Items.Add(delMi);
                btn.ContextMenu = cm;

                FoldersWrapPanel.Children.Add(btn);
            }
        }
    }

    private Border BuildGalleryCard(GalleryItem item, int index, double cardWidth, CancellationToken ct)
    {
        var card = new Border
        {
            Width = cardWidth,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1.5),
            Cursor = Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var selBadge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "✓",
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        selBadge.SetResourceReference(Border.BackgroundProperty, "AccentPrimaryBrush");
        _cardWidgets[item.Id] = (card, selBadge);

        card.MouseEnter += (_, _) =>
        {
            if (!_selectedItemIds.Contains(item.Id))
                card.SetResourceReference(Border.BorderBrushProperty, "AccentPrimaryBrush");
        };
        card.MouseLeave += (_, _) =>
        {
            if (!_selectedItemIds.Contains(item.Id))
                card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        };
        card.MouseLeftButtonUp += async (_, _) =>
        {
            if (_multiSelectMode)
            {
                ToggleCardSelection(item);
            }
            else
            {
                var curIdx = _items.FindIndex(x => x.Id == item.Id);
                if (curIdx >= 0) await OpenLightboxAsync(curIdx);
            }
        };

        // Right-click ContextMenu for image operations
        if (IsWritableSource)
        {
            var cm = new ContextMenu();
            var viewMi = new MenuItem { Header = "🔍 预览大图" };
            viewMi.Click += async (_, _) =>
            {
                var curIdx = _items.FindIndex(x => x.Id == item.Id);
                if (curIdx >= 0) await OpenLightboxAsync(curIdx);
            };
            var renameMi = new MenuItem { Header = "✎ 重命名" };
            renameMi.Click += (_, _) => OpenRenameModal(item.RemotePath, item.Filename, isFolder: false);
            var moveMi = new MenuItem { Header = "↪ 移动到..." };
            moveMi.Click += (_, _) => OpenMoveModal(new List<(string, string, bool)> { (item.RemotePath, item.Filename, false) });
            var delMi = new MenuItem { Header = "🗑 删除文件" };
            delMi.Click += async (_, _) => await ConfirmDeleteAsync(new List<(string, string, bool)> { (item.RemotePath, item.Filename, false) });
            cm.Items.Add(viewMi);
            cm.Items.Add(new Separator());
            cm.Items.Add(renameMi);
            cm.Items.Add(moveMi);
            cm.Items.Add(delMi);
            card.ContextMenu = cm;
        }

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cardWidth) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var imgHost = new Border { CornerRadius = new CornerRadius(10.5, 10.5, 0, 0), ClipToBounds = true };
        imgHost.SetResourceReference(Border.BackgroundProperty, "BgElevatedBrush");

        var imgGrid = new Grid();
        var loadingLbl = new TextBlock
        {
            Text = "加载中...",
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.5
        };
        loadingLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        imgGrid.Children.Add(loadingLbl);

        var img = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Fant);
        imgGrid.Children.Add(img);
        imgGrid.Children.Add(selBadge);
        imgHost.Child = imgGrid;

        var prof = _profile;
        var gCfg = _config.Data.Settings.GalleryConfig;
        _ = Task.Run(async () =>
        {
            if (ct.IsCancellationRequested) return;
            var bmp = await _imageLoader.LoadGalleryItemAsync(prof, gCfg, item, decodePixelWidth: 320, ct: ct);
            if (ct.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                if (bmp != null)
                {
                    img.Source = bmp;
                    loadingLbl.Visibility = Visibility.Collapsed;
                }
                else
                {
                    loadingLbl.Text = "预览失败";
                }
            }, DispatcherPriority.Background);
        }, ct);

        Grid.SetRow(imgHost, 0);
        grid.Children.Add(imgHost);

        var footer = new StackPanel { Margin = new Thickness(10, 8, 10, 9) };
        var nameTb = new TextBlock
        {
            Text = item.Filename,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = IsWritableSource ? $"{item.Filename}（右键可重命名/移动/删除）" : item.Filename
        };
        nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        footer.Children.Add(nameTb);

        var sub = !string.IsNullOrEmpty(item.ModelName) ? item.ModelName : item.SizeFormatted;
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
            footer.Children.Add(subTb);
        }

        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);

        card.Child = grid;
        return card;
    }

    // ==================== Multi-Select ====================

    private void ToggleMultiSelect_Click(object sender, RoutedEventArgs e)
    {
        _multiSelectMode = !_multiSelectMode;
        if (!_multiSelectMode)
        {
            foreach (var id in _selectedItemIds.ToList())
            {
                if (_cardWidgets.TryGetValue(id, out var w))
                {
                    w.Badge.Visibility = Visibility.Collapsed;
                    w.Card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
                }
            }
            _selectedItemIds.Clear();
        }
        UpdateMultiSelectBarUi();
    }

    private void ToggleCardSelection(GalleryItem item)
    {
        if (_selectedItemIds.Contains(item.Id))
        {
            _selectedItemIds.Remove(item.Id);
            if (_cardWidgets.TryGetValue(item.Id, out var w))
            {
                w.Badge.Visibility = Visibility.Collapsed;
                w.Card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
            }
        }
        else
        {
            _selectedItemIds.Add(item.Id);
            if (_cardWidgets.TryGetValue(item.Id, out var w))
            {
                w.Badge.Visibility = Visibility.Visible;
                w.Card.SetResourceReference(Border.BorderBrushProperty, "AccentPrimaryBrush");
            }
        }
        UpdateMultiSelectBarUi();
    }

    private void SelectAllImages_Click(object sender, RoutedEventArgs e)
    {
        bool allSelected = _selectedItemIds.Count == _items.Count && _items.Count > 0;
        _selectedItemIds.Clear();
        foreach (var item in _items)
        {
            if (!allSelected) _selectedItemIds.Add(item.Id);
            if (_cardWidgets.TryGetValue(item.Id, out var w))
            {
                w.Badge.Visibility = !allSelected ? Visibility.Visible : Visibility.Collapsed;
                w.Card.SetResourceReference(Border.BorderBrushProperty, !allSelected ? "AccentPrimaryBrush" : "BorderSubtleBrush");
            }
        }
        UpdateMultiSelectBarUi();
    }

    private void UpdateMultiSelectBarUi()
    {
        MultiSelectBar.Visibility = _multiSelectMode ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectToggleBtn.Style = (Style)FindResource(_multiSelectMode ? "PillButtonActiveStyle" : "PillButtonStyle");
        SelectionCountText.Text = $"已选择 {_selectedItemIds.Count} 张图片";
        BatchMoveBtn.IsEnabled = _selectedItemIds.Count > 0;
        BatchDeleteBtn.IsEnabled = _selectedItemIds.Count > 0;
    }

    private void BatchMove_Click(object sender, RoutedEventArgs e)
    {
        var targets = _items
            .Where(i => _selectedItemIds.Contains(i.Id))
            .Select(i => (i.RemotePath, i.Filename, false))
            .ToList();
        if (targets.Count == 0) return;
        OpenMoveModal(targets);
    }

    private async void BatchDelete_Click(object sender, RoutedEventArgs e)
    {
        var targets = _items
            .Where(i => _selectedItemIds.Contains(i.Id))
            .Select(i => (i.RemotePath, i.Filename, false))
            .ToList();
        if (targets.Count == 0) return;
        await ConfirmDeleteAsync(targets);
    }

    // ==================== Create Folder / Rename / Move / Delete Modals ====================

    private void CreateFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!IsWritableSource || _sourceType == null) return;
        NameModalTitle.Text = "新建文件夹";
        NameModalHint.Text = $"将在当前目录下创建新文件夹：";
        NameModalInput.Text = "";
        _nameModalConfirmAction = async newName =>
        {
            await _remoteGallery.CreateDirectoryAsync(_config.Data.Settings.GalleryConfig, _sourceType.Value, _currentRemotePath, newName);
            ShowBubbleRequested?.Invoke($"已新建文件夹：{newName}");
            await RefreshAsync();
        };
        NameModalOverlay.Visibility = Visibility.Visible;
        NameModalInput.Focus();
    }

    private void OpenRenameModal(string itemPath, string currentName, bool isFolder, bool fromLightbox = false)
    {
        if (!IsWritableSource || _sourceType == null) return;
        NameModalTitle.Text = isFolder ? "重命名文件夹" : "重命名文件";
        NameModalHint.Text = $"原名称：{currentName}";
        NameModalInput.Text = currentName;
        _nameModalConfirmAction = async newName =>
        {
            await _remoteGallery.RenameItemAsync(
                _config.Data.Settings.GalleryConfig,
                _sourceType.Value,
                itemPath,
                isFolder,
                _currentRemotePath,
                newName);
            _imageLoader.ClearMemoryCache();
            ShowBubbleRequested?.Invoke($"已重命名为：{newName}");
            if (fromLightbox) CloseLightbox();
            await RefreshAsync();
        };
        NameModalOverlay.Visibility = Visibility.Visible;
        NameModalInput.Focus();
        if (!isFolder)
        {
            var dotIdx = currentName.LastIndexOf('.');
            if (dotIdx > 0) NameModalInput.Select(0, dotIdx);
            else NameModalInput.SelectAll();
        }
        else NameModalInput.SelectAll();
    }

    private void NameModalCancel_Click(object sender, RoutedEventArgs e) => NameModalOverlay.Visibility = Visibility.Collapsed;

    private async void NameModalInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await ExecuteNameModalConfirmAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; NameModalOverlay.Visibility = Visibility.Collapsed; }
    }

    private async void NameModalConfirm_Click(object sender, RoutedEventArgs e) => await ExecuteNameModalConfirmAsync();

    private async Task ExecuteNameModalConfirmAsync()
    {
        var input = (NameModalInput.Text ?? "").Trim();
        if (string.IsNullOrEmpty(input))
        {
            ShowBubbleRequested?.Invoke("名称不能为空");
            return;
        }
        var action = _nameModalConfirmAction;
        NameModalOverlay.Visibility = Visibility.Collapsed;
        if (action == null) return;
        try
        {
            await action(input);
        }
        catch (Exception ex)
        {
            ShowBubbleRequested?.Invoke($"操作失败：{ex.Message}");
        }
    }

    private void OpenMoveModal(List<(string ItemPath, string LeafName, bool IsFolder)> targets, bool fromLightbox = false)
    {
        if (!IsWritableSource || _sourceType == null || targets.Count == 0) return;
        _pendingMoveTargets = targets;
        _absoluteLocalMoveDest = null;
        MoveModalTitle.Text = targets.Count == 1 ? $"移动：{targets[0].LeafName}" : $"批量移动 {targets.Count} 个项目";
        MoveTargetPathBox.Text = _currentRemotePath;
        MoveBrowseLocalBtn.Visibility = _sourceType == GallerySourceType.LocalFolder ? Visibility.Visible : Visibility.Collapsed;

        MoveQuickFoldersHost.Children.Clear();

        void AddQuickTarget(string label, string relPath)
        {
            var b = new Button
            {
                Content = label,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 0, 0, 6)
            };
            b.Click += (_, _) =>
            {
                _absoluteLocalMoveDest = null;
                MoveTargetPathBox.Text = relPath;
            };
            MoveQuickFoldersHost.Children.Add(b);
        }

        AddQuickTarget("🏠 画廊根目录 (/)", "");
        if (!string.IsNullOrEmpty(_currentRemotePath))
        {
            var idx = _currentRemotePath.LastIndexOf('/');
            var parent = idx > 0 ? _currentRemotePath[..idx] : "";
            AddQuickTarget($"↑ 上级目录 ({(string.IsNullOrEmpty(parent) ? "/" : "/" + parent)})", parent);
        }
        foreach (var dir in _currentFolders)
        {
            // Don't offer moving a folder into itself
            if (targets.Any(t => t.IsFolder && string.Equals(t.ItemPath, dir.FullPath, StringComparison.OrdinalIgnoreCase)))
                continue;
            AddQuickTarget($"📁 {dir.Name}   (/{dir.FullPath})", dir.FullPath);
        }

        MoveModalOverlay.Tag = fromLightbox;
        MoveModalOverlay.Visibility = Visibility.Visible;
    }

    private void MoveBrowseLocal_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择目标本地文件夹" };
        if (Directory.Exists(_config.Data.Settings.GalleryConfig.LocalFolderPath))
            dlg.InitialDirectory = _config.Data.Settings.GalleryConfig.LocalFolderPath;
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _absoluteLocalMoveDest = dlg.FolderName;
            MoveTargetPathBox.Text = dlg.FolderName;
        }
    }

    private void MoveModalCancel_Click(object sender, RoutedEventArgs e) => MoveModalOverlay.Visibility = Visibility.Collapsed;

    private async void MoveModalConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (!IsWritableSource || _sourceType == null || _pendingMoveTargets.Count == 0) return;
        var rawBox = (MoveTargetPathBox.Text ?? "").Trim();
        var targetRel = rawBox.Replace('\\', '/').Trim('/');
        var absLocal = _absoluteLocalMoveDest;
        if (_sourceType == GallerySourceType.LocalFolder && Path.IsPathRooted(rawBox))
            absLocal = rawBox;

        bool fromLightbox = MoveModalOverlay.Tag is true;
        MoveModalOverlay.Visibility = Visibility.Collapsed;

        int ok = 0;
        string? lastErr = null;
        foreach (var t in _pendingMoveTargets)
        {
            try
            {
                await _remoteGallery.MoveItemAsync(
                    _config.Data.Settings.GalleryConfig,
                    _sourceType.Value,
                    t.ItemPath,
                    t.LeafName,
                    t.IsFolder,
                    targetRel,
                    absLocal);
                ok++;
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }

        _imageLoader.ClearMemoryCache();
        if (fromLightbox) CloseLightbox();
        ShowBubbleRequested?.Invoke(lastErr == null
            ? $"已成功移动 {ok} 个项目"
            : $"已移动 {ok}/{_pendingMoveTargets.Count}，部分失败：{lastErr}");
        await RefreshAsync();
    }

    private async Task ConfirmDeleteAsync(List<(string ItemPath, string LeafName, bool IsFolder)> targets, bool fromLightbox = false)
    {
        if (!IsWritableSource || _sourceType == null || targets.Count == 0) return;
        var prompt = targets.Count == 1
            ? $"确定要永久删除{(targets[0].IsFolder ? "文件夹（含其全部子内容）" : "文件")}「{targets[0].LeafName}」吗？\n此操作无法撤销！"
            : $"确定要永久删除选中的 {targets.Count} 个文件吗？\n此操作无法撤销！";
        if (MessageBox.Show(prompt, "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        int ok = 0;
        string? lastErr = null;
        foreach (var t in targets)
        {
            try
            {
                await _remoteGallery.DeleteItemAsync(_config.Data.Settings.GalleryConfig, _sourceType.Value, t.ItemPath, t.IsFolder);
                ok++;
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }

        _imageLoader.ClearMemoryCache();
        ShowBubbleRequested?.Invoke(lastErr == null ? $"已删除 {ok} 个项目" : $"已删除 {ok}/{targets.Count}，部分失败：{lastErr}");

        if (fromLightbox)
        {
            var prevIdx = _lightboxIndex;
            await RefreshAsync();
            if (_items.Count > 0)
                await OpenLightboxAsync(Math.Min(prevIdx, _items.Count - 1));
            else
                CloseLightbox();
        }
        else
        {
            await RefreshAsync();
        }
    }

    // ==================== Monitor-Adaptive Lightbox Viewer ====================

    private void ResetLightboxTransform()
    {
        LightboxScale.ScaleX = 1;
        LightboxScale.ScaleY = 1;
        LightboxPan.X = 0;
        LightboxPan.Y = 0;
        UpdateLightboxZoomBadge();
    }

    private void UpdateLightboxZoomBadge()
    {
        int pct = (int)Math.Round(LightboxScale.ScaleX * 100);
        var dims = _lightboxPixelW > 0 && _lightboxPixelH > 0 ? $"{_lightboxPixelW}×{_lightboxPixelH} · " : "";
        LightboxResolutionBadge.Text = pct == 100 ? $"{dims}适应屏幕 (100%)" : $"{dims}{pct}%";
    }

    private async Task OpenLightboxAsync(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        _lightboxIndex = index;
        var item = _items[index];

        _lightboxPixelW = 0;
        _lightboxPixelH = 0;
        ResetLightboxTransform();
        LightboxFilename.Text = $"{item.Filename}  ({index + 1}/{_items.Count})";
        LightboxImage.Source = null;
        _lightboxCurrentBytes = null;
        LightboxLoadingText.Text = "正在加载原图...";
        LightboxLoadingText.Visibility = Visibility.Visible;
        LightboxOverlay.Visibility = Visibility.Visible;

        bool canWrite = item.SourceType != GallerySourceType.ComfyHistory;
        LightboxRenameBtn.Visibility = canWrite ? Visibility.Visible : Visibility.Collapsed;
        LightboxMoveBtn.Visibility = canWrite ? Visibility.Visible : Visibility.Collapsed;
        LightboxDeleteBtn.Visibility = canWrite ? Visibility.Visible : Visibility.Collapsed;
        RevealExplorerBtn.Visibility = item.SourceType == GallerySourceType.LocalFolder ? Visibility.Visible : Visibility.Collapsed;

        MetaFilename.Text = item.Filename;
        MetaDims.Text = string.IsNullOrEmpty(item.SizeFormatted) ? "加载中..." : item.SizeFormatted;
        MetaSource.Text = item.SourceType switch
        {
            GallerySourceType.LocalFolder => $"本地文件: {item.RemotePath}",
            GallerySourceType.Smb => $"SMB: {item.RemotePath}",
            GallerySourceType.Ftp => $"FTP: {item.RemotePath}",
            GallerySourceType.WebDav => $"WebDAV: {item.RemotePath}",
            _ => $"ComfyUI 输出 ({item.Type})"
        };

        bool hasComfyMeta = !string.IsNullOrEmpty(item.PositivePrompt) || !string.IsNullOrEmpty(item.ModelName) || !string.IsNullOrEmpty(item.Sampler);
        MetaComfyPanel.Visibility = hasComfyMeta ? Visibility.Visible : Visibility.Collapsed;
        if (hasComfyMeta)
        {
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(item.ModelName)) lines.Add($"模型：{item.ModelName}");
            if (item.LorasUsed.Count > 0) lines.Add($"LoRA：{string.Join(", ", item.LorasUsed)}");
            if (!string.IsNullOrEmpty(item.Sampler)) lines.Add($"采样器：{item.Sampler}");
            if (!string.IsNullOrEmpty(item.Steps)) lines.Add($"步数：{item.Steps}  |  CFG：{item.Cfg}");
            if (!string.IsNullOrEmpty(item.Seed)) lines.Add($"种子：{item.Seed}");
            MetaParams.Text = string.Join("\n", lines);
            MetaPositive.Text = string.IsNullOrEmpty(item.PositivePrompt) ? "（无）" : item.PositivePrompt;
            bool hasNeg = !string.IsNullOrEmpty(item.NegativePrompt);
            MetaNegHeader.Visibility = hasNeg ? Visibility.Visible : Visibility.Collapsed;
            MetaNegBox.Visibility = hasNeg ? Visibility.Visible : Visibility.Collapsed;
            MetaNegative.Text = item.NegativePrompt;
        }

        try
        {
            var bytes = await _imageLoader.FetchGalleryBytesAsync(_profile, _config.Data.Settings.GalleryConfig, item);
            if (_lightboxIndex != index) return;
            _lightboxCurrentBytes = bytes;
            var fullBmp = MemoryImageLoader.DecodeFromBytes(bytes, decodePixelWidth: 0);
            LightboxImage.Source = fullBmp;
            if (fullBmp != null)
            {
                _lightboxPixelW = fullBmp.PixelWidth;
                _lightboxPixelH = fullBmp.PixelHeight;
                MetaDims.Text = $"{_lightboxPixelW} × {_lightboxPixelH} px  ·  {item.SizeFormatted}";
                UpdateLightboxZoomBadge();
            }
            LightboxLoadingText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            var detail = ex.Message;
            if (ex.InnerException != null && !detail.Contains(ex.InnerException.Message))
            {
                var deepest = ex;
                while (deepest.InnerException != null) deepest = deepest.InnerException;
                detail = $"{ex.Message}\n({deepest.Message})";
            }
            LightboxLoadingText.Text = $"加载原图失败：{detail}";
        }
    }

    public void CloseLightbox()
    {
        LightboxOverlay.Visibility = Visibility.Collapsed;
        LightboxImage.Source = null;
        _lightboxCurrentBytes = null;
        _lightboxIndex = -1;
    }

    public async Task StepLightboxAsync(int delta)
    {
        if (!IsLightboxOpen || _items.Count == 0) return;
        var next = (_lightboxIndex + delta + _items.Count) % _items.Count;
        await OpenLightboxAsync(next);
    }

    private void LightboxImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.15 : 0.87;
        var next = Math.Clamp(LightboxScale.ScaleX * factor, 0.5, 6.0);
        LightboxScale.ScaleX = next;
        LightboxScale.ScaleY = next;
        if (next <= 1.01)
        {
            LightboxPan.X = 0;
            LightboxPan.Y = 0;
        }
        UpdateLightboxZoomBadge();
        e.Handled = true;
    }

    private void LightboxViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ResetLightboxTransform();
            e.Handled = true;
            return;
        }
        if (LightboxScale.ScaleX > 1.01)
        {
            _isPanning = true;
            _panStart = e.GetPosition(LightboxViewport);
            _panOriginX = LightboxPan.X;
            _panOriginY = LightboxPan.Y;
            LightboxViewport.CaptureMouse();
            LightboxViewport.Cursor = Cursors.SizeAll;
        }
    }

    private void LightboxViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        var pos = e.GetPosition(LightboxViewport);
        LightboxPan.X = _panOriginX + (pos.X - _panStart.X);
        LightboxPan.Y = _panOriginY + (pos.Y - _panStart.Y);
    }

    private void LightboxViewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            LightboxViewport.ReleaseMouseCapture();
            LightboxViewport.Cursor = Cursors.Arrow;
        }
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e) => ResetLightboxTransform();

    private void LightboxRename_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _items.Count) return;
        var item = _items[_lightboxIndex];
        OpenRenameModal(item.RemotePath, item.Filename, isFolder: false, fromLightbox: true);
    }

    private void LightboxMove_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _items.Count) return;
        var item = _items[_lightboxIndex];
        OpenMoveModal(new List<(string, string, bool)> { (item.RemotePath, item.Filename, false) }, fromLightbox: true);
    }

    private async void LightboxDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _items.Count) return;
        var item = _items[_lightboxIndex];
        await ConfirmDeleteAsync(new List<(string, string, bool)> { (item.RemotePath, item.Filename, false) }, fromLightbox: true);
    }

    private async void Source_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<GallerySourceType>(tag, out var src)) return;
        _sourceType = src;
        _currentRemotePath = "";
        _config.Data.Settings.GalleryConfig.SourceType = src;
        _config.Save();
        UpdateSourcePills();
        await RefreshAsync();
    }

    private async void UpFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentRemotePath)) return;
        var idx = _currentRemotePath.LastIndexOf('/');
        _currentRemotePath = idx > 0 ? _currentRemotePath[..idx] : "";
        await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void OpenConfig_Click(object sender, RoutedEventArgs e) => OpenGallerySettingsRequested?.Invoke();

    private async void PickLocalFolder_Click(object sender, RoutedEventArgs e)
    {
        var gCfg = _config.Data.Settings.GalleryConfig;
        var dlg = new OpenFolderDialog
        {
            Title = "添加本地画廊文件夹",
            InitialDirectory = Directory.Exists(gCfg.LocalFolderPath) ? gCfg.LocalFolderPath : ""
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            gCfg.LocalFolders ??= new List<string>();
            if (!gCfg.LocalFolders.Any(p => string.Equals(p, dlg.FolderName, StringComparison.OrdinalIgnoreCase)))
                gCfg.LocalFolders.Add(dlg.FolderName);
            gCfg.LocalFolderPath = dlg.FolderName;
            gCfg.EnableLocalFolder = true;
            gCfg.SourceType = GallerySourceType.LocalFolder;
            _config.Save();
            _sourceType = GallerySourceType.LocalFolder;
            _currentRemotePath = "";
            _imageLoader.ClearMemoryCache();
            UpdateSourcePills();
            ShowBubbleRequested?.Invoke($"已添加本地画廊：{dlg.FolderName}");
            await RefreshAsync();
        }
    }

    private async void LocalFoldersCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLocalCombo) return;
        if (LocalFoldersCombo.SelectedItem is string path && !string.IsNullOrWhiteSpace(path))
        {
            _config.Data.Settings.GalleryConfig.LocalFolderPath = path;
            _config.Save();
            _currentRemotePath = "";
            _imageLoader.ClearMemoryCache();
            await RefreshAsync();
        }
    }

    private async void RemoveLocalFolder_Click(object sender, RoutedEventArgs e)
    {
        var gCfg = _config.Data.Settings.GalleryConfig;
        if (string.IsNullOrWhiteSpace(gCfg.LocalFolderPath)) return;
        var removed = gCfg.LocalFolderPath;
        gCfg.LocalFolders?.RemoveAll(p => string.Equals(p, removed, StringComparison.OrdinalIgnoreCase));
        gCfg.LocalFolderPath = gCfg.LocalFolders?.FirstOrDefault() ?? "";
        _config.Save();
        _currentRemotePath = "";
        _imageLoader.ClearMemoryCache();
        UpdateSourcePills();
        ShowBubbleRequested?.Invoke($"已移除本地画廊：{Path.GetFileName(removed.TrimEnd('\\', '/'))}");
        await RefreshAsync();
    }

    private void RevealExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _items.Count) return;
        var path = _items[_lightboxIndex].RemotePath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
        }
    }

    private void CloseLightbox_Click(object sender, RoutedEventArgs e) => CloseLightbox();
    private async void PrevImage_Click(object sender, RoutedEventArgs e) => await StepLightboxAsync(-1);
    private async void NextImage_Click(object sender, RoutedEventArgs e) => await StepLightboxAsync(1);

    private void CopyPositive_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(MetaPositive.Text))
        {
            Clipboard.SetText(MetaPositive.Text);
            ShowBubbleRequested?.Invoke("已复制正向提示词");
        }
    }

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxCurrentBytes == null || _lightboxIndex < 0 || _lightboxIndex >= _items.Count) return;
        var item = _items[_lightboxIndex];
        var dlg = new SaveFileDialog
        {
            FileName = item.Filename,
            Filter = "图片文件 (*.png;*.jpg;*.webp)|*.png;*.jpg;*.jpeg;*.webp|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllBytes(dlg.FileName, _lightboxCurrentBytes);
            ShowBubbleRequested?.Invoke($"已另存为：{Path.GetFileName(dlg.FileName)}");
        }
    }
}
