using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ComfyEverywhere.Models;
using Microsoft.Win32;

namespace ComfyEverywhere.Helpers;

public static class ThemeManager
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsDarkActive { get; private set; } = true;

    public static bool ResolveIsDark(ThemeMode mode)
    {
        if (mode == ThemeMode.Dark) return true;
        if (mode == ThemeMode.Light) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch { }
        return true;
    }

    public static void ApplyTheme(ThemeMode mode, Window? window = null)
    {
        var dark = ResolveIsDark(mode);
        IsDarkActive = dark;
        var res = Application.Current.Resources;

        if (dark)
        {
            SetBrush(res, "BgDeepBrush", "#0D0F16");
            SetBrush(res, "BgSurfaceBrush", "#161922");
            SetBrush(res, "BgElevatedBrush", "#202430");
            SetBrush(res, "BgCardHoverBrush", "#292F40");
            SetBrush(res, "RailBgBrush", "#12151E");
            SetBrush(res, "BorderSubtleBrush", "#303544");
            SetBrush(res, "TextPrimaryBrush", "#F4F6FF");
            SetBrush(res, "TextSecondaryBrush", "#B7BFD3");
            SetBrush(res, "TextMutedBrush", "#929CB4");
            SetBrush(res, "AccentPrimaryBrush", "#AFA5FF");
            SetBrush(res, "AccentPrimaryHoverBrush", "#7364EB");
            SetBrush(res, "AccentSoftBrush", "#2C294D");
            SetBrush(res, "AccentCyanBrush", "#71D9F8");
            SetBrush(res, "SuccessBrush", "#53D9AE");
            SetBrush(res, "WarningBrush", "#FBC378");
            SetBrush(res, "DangerBrush", "#FF8999");
            SetBrush(res, "InputBgBrush", "#10131C");
            SetBrush(res, "BubbleBgBrush", "#1D2130");
        }
        else
        {
            SetBrush(res, "BgDeepBrush", "#F3F5FA");
            SetBrush(res, "BgSurfaceBrush", "#FFFFFF");
            SetBrush(res, "BgElevatedBrush", "#F0F2F8");
            SetBrush(res, "BgCardHoverBrush", "#E6EAF5");
            SetBrush(res, "RailBgBrush", "#FBFCFF");
            SetBrush(res, "BorderSubtleBrush", "#D9DEEA");
            SetBrush(res, "TextPrimaryBrush", "#171A2B");
            SetBrush(res, "TextSecondaryBrush", "#505B73");
            SetBrush(res, "TextMutedBrush", "#647089");
            SetBrush(res, "AccentPrimaryBrush", "#5644C9");
            SetBrush(res, "AccentPrimaryHoverBrush", "#5240CA");
            SetBrush(res, "AccentSoftBrush", "#ECE9FF");
            SetBrush(res, "AccentCyanBrush", "#006E91");
            SetBrush(res, "SuccessBrush", "#087854");
            SetBrush(res, "WarningBrush", "#975300");
            SetBrush(res, "DangerBrush", "#BE2346");
            SetBrush(res, "InputBgBrush", "#F8F9FD");
            SetBrush(res, "BubbleBgBrush", "#FFFFFF");
        }

        if (window != null)
        {
            ApplyWindowTitleBar(window, dark);
        }
    }

    public static void ApplyWindowTitleBar(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int useDark = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
            }
        }
        catch { }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }
}
