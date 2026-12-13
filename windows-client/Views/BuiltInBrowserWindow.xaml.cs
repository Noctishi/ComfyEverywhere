using System;
using System.Windows;
using System.Windows.Input;
using ComfyEverywhere.Helpers;
using ComfyEverywhere.Services;
using Microsoft.Web.WebView2.Core;

namespace ComfyEverywhere.Views;

public partial class BuiltInBrowserWindow : Window
{
    private readonly string _initialUrl;
    private readonly bool _trustSelfSignedSsl;

    public BuiltInBrowserWindow(string url, bool trustSelfSignedSsl = false)
    {
        InitializeComponent();
        _initialUrl = url;
        _trustSelfSignedSsl = trustSelfSignedSsl;
        AddressBox.Text = url;
        Loaded += async (_, _) => await InitAsync();
    }

    private async System.Threading.Tasks.Task InitAsync()
    {
        try
        {
            var env = await WebViewEnvironmentProvider.GetSharedAsync();
            await BrowserWebView.EnsureCoreWebView2Async(env);
            var core = BrowserWebView.CoreWebView2;

            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;

            core.ServerCertificateErrorDetected += (_, e) =>
            {
                if (_trustSelfSignedSsl)
                    e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
            };

            core.SourceChanged += (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    AddressBox.Text = core.Source ?? "";
                    BackBtn.IsEnabled = core.CanGoBack;
                    ForwardBtn.IsEnabled = core.CanGoForward;
                });
            };

            core.DocumentTitleChanged += (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    Title = string.IsNullOrWhiteSpace(core.DocumentTitle)
                        ? "ComfyEverywhere 内置浏览器"
                        : $"{core.DocumentTitle} — 内置浏览器";
                });
            };

            core.NewWindowRequested += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Uri) &&
                    (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    e.Handled = true;
                    core.Navigate(e.Uri);
                }
            };

            core.Navigate(_initialUrl);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"内置浏览器初始化失败：{ex.Message}", "ComfyEverywhere", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (BrowserWebView.CoreWebView2?.CanGoBack == true)
            BrowserWebView.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (BrowserWebView.CoreWebView2?.CanGoForward == true)
            BrowserWebView.CoreWebView2.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        BrowserWebView.CoreWebView2?.Reload();
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var raw = (AddressBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            raw = "https://" + raw;
        }
        BrowserWebView.CoreWebView2?.Navigate(raw);
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = BrowserWebView.CoreWebView2?.Source ?? AddressBox.Text;
        if (!string.IsNullOrWhiteSpace(url))
        {
            try { Clipboard.SetText(url); } catch { }
        }
    }

    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        var url = BrowserWebView.CoreWebView2?.Source ?? AddressBox.Text;
        if (!string.IsNullOrWhiteSpace(url))
            BrowserLauncherService.LaunchViaShell(url);
    }
}
