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
            SetBrush(res, "BgDeepBrush", "#0B0E17");
            SetBrush(res, "BgSurfaceBrush", "#121624");
            SetBrush(res, "BgElevatedBrush", "#1A2034");
            SetBrush(res, "BgCardHoverBrush", "#222A42");
            SetBrush(res, "RailBgBrush", "#0E121F");
            SetBrush(res, "BorderSubtleBrush", "#26304A");
            SetBrush(res, "TextPrimaryBrush", "#F1F5FF");
            SetBrush(res, "TextSecondaryBrush", "#98A4C2");
            SetBrush(res, "TextMutedBrush", "#667291");
            SetBrush(res, "AccentPrimaryBrush", "#7C6CFF");
            SetBrush(res, "AccentPrimaryHoverBrush", "#9284FF");
            SetBrush(res, "AccentSoftBrush", "#232148");
            SetBrush(res, "AccentCyanBrush", "#38BDF8");
            SetBrush(res, "SuccessBrush", "#22C55E");
            SetBrush(res, "WarningBrush", "#F59E0B");
            SetBrush(res, "DangerBrush", "#EF4444");
            SetBrush(res, "InputBgBrush", "#0F1320");
            SetBrush(res, "BubbleBgBrush", "#1B2238");
        }
        else
        {
            SetBrush(res, "BgDeepBrush", "#F4F6FB");
            SetBrush(res, "BgSurfaceBrush", "#FFFFFF");
            SetBrush(res, "BgElevatedBrush", "#EEF1F8");
            SetBrush(res, "BgCardHoverBrush", "#E3E8F4");
            SetBrush(res, "RailBgBrush", "#EAEFF9");
            SetBrush(res, "BorderSubtleBrush", "#D3DBE9");
            SetBrush(res, "TextPrimaryBrush", "#141A29");
            SetBrush(res, "TextSecondaryBrush", "#515E7A");
            SetBrush(res, "TextMutedBrush", "#7F8CA8");
            SetBrush(res, "AccentPrimaryBrush", "#6252F6");
            SetBrush(res, "AccentPrimaryHoverBrush", "#7668FA");
            SetBrush(res, "AccentSoftBrush", "#E7E4FF");
            SetBrush(res, "AccentCyanBrush", "#0284C7");
            SetBrush(res, "SuccessBrush", "#16A34A");
            SetBrush(res, "WarningBrush", "#D97706");
            SetBrush(res, "DangerBrush", "#DC2626");
            SetBrush(res, "InputBgBrush", "#F8FAFF");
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
