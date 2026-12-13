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
    private List<GalleryItem> _items = new();
    private int _lightboxIndex = -1;
    private byte[]? _lightboxCurrentBytes;
    private CancellationTokenSource? _loadCts;
    private bool _loadedOnce;
    private bool _suppressLocalCombo;

    public event Action? OpenGallerySettingsRequested;
    public event Action<string>? ShowBubbleRequested;

    public bool IsLightboxOpen => LightboxOverlay.Visibility == Visibility.Visible;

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

        // Only show sources that the user explicitly enabled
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

        RemoteNavBar.Visibility = (_sourceType != null && _sourceType != GallerySourceType.ComfyHistory)
            ? Visibility.Visible
            : Visibility.Collapsed;
        LocalFolderControls.Visibility = _sourceType == GallerySourceType.LocalFolder ? Visibility.Visible : Visibility.Collapsed;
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

    public async Task RefreshAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        FoldersWrapPanel.Children.Clear();
        FoldersWrapPanel.Visibility = Visibility.Collapsed;
        ImagesWrapPanel.Children.Clear();
        _items.Clear();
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
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }
            else if (_sourceType == GallerySourceType.Smb)
            {
                var listing = await _remoteGallery.ListSmbDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }
            else if (_sourceType == GallerySourceType.Ftp)
            {
                var listing = await _remoteGallery.ListFtpDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }
            else if (_sourceType == GallerySourceType.WebDav)
            {
                var listing = await _remoteGallery.ListWebDavDirectoryAsync(gCfg, _currentRemotePath, ct);
                _currentRemotePath = listing.CurrentPath;
                RenderRemoteFolders(listing);
                _items = listing.Images;
            }

            if (ct.IsCancellationRequested) return;

            SummaryText.Text = $"共 {_items.Count} 张图片";
            for (int i = 0; i < _items.Count; i++)
            {
                ImagesWrapPanel.Children.Add(BuildGalleryCard(_items[i], i, ct));
            }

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
                    Margin = new Thickness(0, 0, 8, 8)
                };
                var targetPath = dir.FullPath;
                btn.Click += async (_, _) =>
                {
                    _currentRemotePath = targetPath;
                    await RefreshAsync();
                };
                FoldersWrapPanel.Children.Add(btn);
            }
        }
    }

    private Border BuildGalleryCard(GalleryItem item, int index, CancellationToken ct)
    {
        var card = new Border
        {
            Width = 220,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "AccentPrimaryBrush");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        card.MouseLeftButtonUp += async (_, _) => await OpenLightboxAsync(index);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(220) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var imgHost = new Border { CornerRadius = new CornerRadius(11, 11, 0, 0), ClipToBounds = true };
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
        imgGrid.Children.Add(img);
        imgHost.Child = imgGrid;

        var prof = _profile;
        var gCfg = _config.Data.Settings.GalleryConfig;
        _ = Task.Run(async () =>
        {
            var bmp = await _imageLoader.LoadGalleryItemAsync(prof, gCfg, item, decodePixelWidth: 380, ct: ct);
            await Dispatcher.InvokeAsync(() =>
            {
                if (bmp != null)
                {
                    img.Source = bmp;
                    loadingLbl.Visibility = Visibility.Collapsed;
                }
                else
                {
                    loadingLbl.Text = "预览失败";
                }
            });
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
            ToolTip = item.Filename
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

    private async Task OpenLightboxAsync(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        _lightboxIndex = index;
        var item = _items[index];

        LightboxScale.ScaleX = 1;
        LightboxScale.ScaleY = 1;
        LightboxFilename.Text = $"{item.Filename}  ({index + 1}/{_items.Count})";
        LightboxImage.Source = null;
        _lightboxCurrentBytes = null;
        LightboxLoadingText.Visibility = Visibility.Visible;
        LightboxOverlay.Visibility = Visibility.Visible;

        MetaFilename.Text = item.Filename;
        RevealExplorerBtn.Visibility = item.SourceType == GallerySourceType.LocalFolder ? Visibility.Visible : Visibility.Collapsed;
        MetaSource.Text = item.SourceType switch
        {
            GallerySourceType.LocalFolder => $"本地文件: {item.RemotePath}  {item.SizeFormatted}",
            GallerySourceType.Smb => $"SMB: {item.RemotePath}  {item.SizeFormatted}",
            GallerySourceType.Ftp => $"FTP: {item.RemotePath}  {item.SizeFormatted}",
            GallerySourceType.WebDav => $"WebDAV: {item.RemotePath}  {item.SizeFormatted}",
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

    private void LightboxImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.15 : 0.87;
        var next = Math.Clamp(LightboxScale.ScaleX * factor, 0.5, 4.5);
        LightboxScale.ScaleX = next;
        LightboxScale.ScaleY = next;
        e.Handled = true;
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e)
    {
        LightboxScale.ScaleX = 1;
        LightboxScale.ScaleY = 1;
    }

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
