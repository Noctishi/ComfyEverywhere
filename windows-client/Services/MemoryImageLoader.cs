using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

/// <summary>
/// Pure in-memory LRU BitmapImage loader.
/// STRICTLY ZERO disk cache: all bytes are fetched into RAM, decoded via MemoryStream,
/// frozen for cross-thread WPF rendering, and evicted purely from RAM.
/// </summary>
public class MemoryImageLoader
{
    private readonly ComfyApiService _comfyApi;
    private readonly RemoteGalleryService _remoteGallery;
    private readonly SemaphoreSlim _semaphore = new(6, 6);
    private readonly object _cacheLock = new();
    private readonly int _maxEntries;
    private readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Img)>> _cache = new();
    private readonly LinkedList<(string Key, BitmapImage Img)> _lru = new();

    public MemoryImageLoader(ComfyApiService comfyApi, RemoteGalleryService remoteGallery, int maxEntries = 140)
    {
        _comfyApi = comfyApi;
        _remoteGallery = remoteGallery;
        _maxEntries = maxEntries;
    }

    public void ClearMemoryCache()
    {
        lock (_cacheLock)
        {
            _cache.Clear();
            _lru.Clear();
        }
    }

    private BitmapImage? TryGet(string key)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Img;
            }
            return null;
        }
    }

    private void Put(string key, BitmapImage img)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _cache.Remove(key);
            }
            var node = new LinkedListNode<(string, BitmapImage)>((key, img));
            _lru.AddFirst(node);
            _cache[key] = node;
            while (_cache.Count > _maxEntries && _lru.Last != null)
            {
                var last = _lru.Last;
                _lru.RemoveLast();
                _cache.Remove(last.Value.Key);
            }
        }
    }

    public async Task<BitmapImage?> LoadHttpImageAsync(
        ServerProfile profile,
        string url,
        int decodePixelWidth = 360,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var key = $"http:{decodePixelWidth}:{url}";
        var cached = TryGet(key);
        if (cached != null) return cached;

        await _semaphore.WaitAsync(ct);
        try
        {
            cached = TryGet(key);
            if (cached != null) return cached;

            var bytes = await _comfyApi.DownloadBytesAsync(profile, url, ct);
            var img = DecodeFromBytes(bytes, decodePixelWidth);
            if (img != null) Put(key, img);
            return img;
        }
        catch
        {
            return null;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<BitmapImage?> LoadGalleryItemAsync(
        ServerProfile? profile,
        GallerySourceConfig galleryConfig,
        GalleryItem item,
        int decodePixelWidth = 420,
        CancellationToken ct = default)
    {
        var key = $"gal:{decodePixelWidth}:{item.Id}";
        var cached = TryGet(key);
        if (cached != null) return cached;

        await _semaphore.WaitAsync(ct);
        try
        {
            cached = TryGet(key);
            if (cached != null) return cached;

            var bytes = await FetchGalleryBytesAsync(profile, galleryConfig, item, ct);
            var img = DecodeFromBytes(bytes, decodePixelWidth);
            if (img != null && decodePixelWidth > 0) Put(key, img);
            return img;
        }
        catch
        {
            return null;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<byte[]> FetchGalleryBytesAsync(
        ServerProfile? profile,
        GallerySourceConfig galleryConfig,
        GalleryItem item,
        CancellationToken ct = default)
    {
        return item.SourceType switch
        {
            GallerySourceType.LocalFolder => await _remoteGallery.ReadLocalBytesAsync(item.RemotePath, ct),
            GallerySourceType.Smb => await _remoteGallery.ReadSmbBytesAsync(galleryConfig, item.RemotePath, ct),
            GallerySourceType.Ftp => await _remoteGallery.ReadFtpBytesAsync(galleryConfig, item.RemotePath, ct),
            GallerySourceType.WebDav => await _remoteGallery.ReadWebDavBytesAsync(galleryConfig, item.RemotePath, ct),
            _ => profile != null
                ? await _comfyApi.DownloadBytesAsync(profile, item.ImageUrl, ct)
                : throw new InvalidOperationException("未配置 ComfyUI 服务器")
        };
    }

    public static BitmapImage? DecodeFromBytes(byte[] bytes, int decodePixelWidth)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth > 0) bmp.DecodePixelWidth = decodePixelWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
