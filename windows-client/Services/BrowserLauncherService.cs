using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using ComfyEverywhere.Models;
using ComfyEverywhere.Views;
using Microsoft.Win32;

namespace ComfyEverywhere.Services;

public static class BrowserLauncherService
{
    public static string? ResolveBrowserExecutable(ExternalBrowserMode mode, string? customPath = null)
    {
        if (mode == ExternalBrowserMode.Custom)
        {
            var clean = (customPath ?? "").Trim().Trim('"');
            return !string.IsNullOrEmpty(clean) && File.Exists(clean) ? clean : null;
        }

        string? exeName = mode switch
        {
            ExternalBrowserMode.Edge => "msedge.exe",
            ExternalBrowserMode.Chrome => "chrome.exe",
            ExternalBrowserMode.Firefox => "firefox.exe",
            ExternalBrowserMode.Brave => "brave.exe",
            _ => null
        };
        if (exeName == null) return null;

        // 1. Check Windows App Paths registry (HKCU & HKLM)
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
                var val = key?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    var cleaned = val.Trim().Trim('"');
                    if (File.Exists(cleaned)) return cleaned;
                }
            }
            catch { }
        }

        // 2. Check well-known installation paths
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var candidates = mode switch
        {
            ExternalBrowserMode.Edge => new[]
            {
                Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(localApp, @"Microsoft\Edge\Application\msedge.exe")
            },
            ExternalBrowserMode.Chrome => new[]
            {
                Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(localApp, @"Google\Chrome\Application\chrome.exe")
            },
            ExternalBrowserMode.Firefox => new[]
            {
                Path.Combine(pf, @"Mozilla Firefox\firefox.exe"),
                Path.Combine(pf86, @"Mozilla Firefox\firefox.exe"),
                Path.Combine(localApp, @"Mozilla Firefox\firefox.exe")
            },
            ExternalBrowserMode.Brave => new[]
            {
                Path.Combine(pf, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                Path.Combine(pf86, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                Path.Combine(localApp, @"BraveSoftware\Brave-Browser\Application\brave.exe")
            },
            _ => Array.Empty<string>()
        };

        foreach (var path in candidates)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return path;
        }

        return null;
    }

    public static bool IsBrowserDetected(ExternalBrowserMode mode, string? customPath = null)
    {
        if (mode is ExternalBrowserMode.BuiltIn or ExternalBrowserMode.SystemDefault)
            return true;
        return ResolveBrowserExecutable(mode, customPath) != null;
    }

    public static (bool Ok, string Message) OpenUrl(string url, AppSettings settings, Window? owner = null, bool trustSelfSignedSsl = false)
    {
        if (string.IsNullOrWhiteSpace(url))
            return (false, "无效的网页地址");

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return (false, "仅支持打开 http/https 网页链接");
        }

        var mode = settings?.BrowserMode ?? ExternalBrowserMode.BuiltIn;
        if (mode == ExternalBrowserMode.BuiltIn)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                var win = new BuiltInBrowserWindow(uri.AbsoluteUri, trustSelfSignedSsl);
                if (owner != null && owner.IsLoaded) win.Owner = owner;
                win.Show();
            });
            return (true, "已在内置浏览器中打开");
        }

        if (mode == ExternalBrowserMode.SystemDefault)
        {
            return LaunchViaShell(uri.AbsoluteUri);
        }

        var exePath = ResolveBrowserExecutable(mode, settings?.CustomBrowserPath);
        if (!string.IsNullOrEmpty(exePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"\"{uri.AbsoluteUri}\"",
                    UseShellExecute = false
                });
                return (true, $"已通过 {mode.DisplayLabel()} 打开");
            }
            catch (Exception ex)
            {
                return (false, $"启动 {mode.DisplayLabel()} 失败：{ex.Message}");
            }
        }

        // Fallback to Windows shell if chosen external browser wasn't found
        var fallback = LaunchViaShell(uri.AbsoluteUri);
        return fallback.Ok
            ? (true, $"未找到 {mode.DisplayLabel()}，已回退至系统默认浏览器打开")
            : (false, $"未找到 {mode.DisplayLabel()}，请检查安装路径或在设置中指定自定义浏览器");
    }

    public static (bool Ok, string Message) LaunchViaShell(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return (true, "已在系统默认浏览器中打开");
        }
        catch (Exception ex)
        {
            return (false, $"打开浏览器失败：{ex.Message}");
        }
    }
}
