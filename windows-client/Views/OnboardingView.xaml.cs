using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;

namespace ComfyEverywhere.Views;

public partial class OnboardingView : UserControl
{
    private readonly ComfyApiService _api;
    private ConnectionTestResult? _lastTest;

    public event Action<ServerProfile>? ProfileSaved;

    public OnboardingView(ComfyApiService api)
    {
        InitializeComponent();
        _api = api;
    }

    private void AuthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BasicAuthPanel == null || BearerPanel == null) return;
        var tag = (AuthCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "None";
        BasicAuthPanel.Visibility = tag == "Basic" ? Visibility.Visible : Visibility.Collapsed;
        BearerPanel.Visibility = tag == "Bearer" ? Visibility.Visible : Visibility.Collapsed;
    }

    private ServerProfile BuildDraft()
    {
        var tag = (AuthCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "None";
        return new ServerProfile
        {
            Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "ComfyUI 服务器" : NameBox.Text.Trim(),
            BaseUrl = ConfigStore.NormalizeUrl(UrlBox.Text),
            AuthType = tag switch
            {
                "Basic" => AuthType.Basic,
                "Bearer" => AuthType.Bearer,
                _ => AuthType.None
            },
            Username = UserBox.Text.Trim(),
            Password = PassBox.Password,
            BearerToken = TokenBox.Text.Trim(),
            TrustSelfSignedSsl = SslCheck.IsChecked == true,
            LastLatencyMs = _lastTest?.Success == true ? _lastTest.LatencyMs : null,
            GpuName = _lastTest?.GpuName,
            LoraManagerDetected = _lastTest?.LoraManagerAvailable == true
        };
    }

    private async void TestBtn_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildDraft();
        if (string.IsNullOrWhiteSpace(draft.BaseUrl))
        {
            ShowStatus("请填写 ComfyUI 服务器地址（例如 http://127.0.0.1:8188）", false);
            return;
        }

        TestBtn.IsEnabled = false;
        TestBtn.Content = "测试中...";
        try
        {
            var res = await _api.TestConnectionAsync(draft);
            _lastTest = res;
            if (res.Success)
            {
                var gpu = !string.IsNullOrWhiteSpace(res.GpuName) ? $" · {res.GpuName}" : "";
                var vram = res.VramTotalGb.HasValue ? $" ({res.VramTotalGb.Value:F1} GB)" : "";
                var lm = res.LoraManagerAvailable ? " · 已检测到 LoRA Manager" : " · 未检测到 /loras 插件";
                ShowStatus($"✓ 连接成功 ({res.LatencyMs} ms){gpu}{vram}{lm}", true);
            }
            else
            {
                ShowStatus($"✕ {res.ErrorMessage}", false);
            }
        }
        finally
        {
            TestBtn.IsEnabled = true;
            TestBtn.Content = "测试连接";
        }
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildDraft();
        if (string.IsNullOrWhiteSpace(draft.BaseUrl))
        {
            ShowStatus("请先输入有效的服务器 URL", false);
            return;
        }
        ProfileSaved?.Invoke(draft);
    }

    private void ShowStatus(string text, bool ok)
    {
        StatusBanner.Visibility = Visibility.Visible;
        StatusText.Text = text;
        StatusText.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
    }
}
