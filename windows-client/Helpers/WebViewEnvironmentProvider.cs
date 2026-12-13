using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace ComfyEverywhere.Helpers;

/// <summary>
/// Shared GPU-accelerated CoreWebView2Environment for all WebView2 controls.
/// Ensures consistent browser flags (GPU rasterization, accelerated 2D canvas,
/// zero-copy, high-performance GPU) without userDataFolder option conflicts.
/// </summary>
public static class WebViewEnvironmentProvider
{
    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static CoreWebView2Environment? _sharedEnv;

    public static async Task<CoreWebView2Environment> GetSharedAsync()
    {
        if (_sharedEnv != null) return _sharedEnv;

        await InitLock.WaitAsync();
        try
        {
            if (_sharedEnv != null) return _sharedEnv;

            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ComfyEverywhere", "WebView2");
            Directory.CreateDirectory(userDataDir);

            // Chromium GPU & Canvas2D hardware acceleration flags for heavy LiteGraph node graphs
            var browserArgs = string.Join(" ", new[]
            {
                "--enable-gpu-rasterization",
                "--enable-zero-copy",
                "--ignore-gpu-blocklist",
                "--enable-accelerated-2d-canvas",
                "--canvas-oop-rasterization",
                "--force-high-performance-gpu",
                "--disable-background-timer-throttling",
                "--disable-renderer-backgrounding"
            });

            var options = new CoreWebView2EnvironmentOptions(browserArgs);
            _sharedEnv = await CoreWebView2Environment.CreateAsync(null, userDataDir, options);
            return _sharedEnv;
        }
        finally
        {
            InitLock.Release();
        }
    }
}
