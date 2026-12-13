using System;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace ComfyEverywhere.Helpers;

public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _statusItem;
    private readonly Forms.ToolStripMenuItem _restartBackendItem;
    private bool _balloonShownOnce;
    private bool _disposed;

    public event Action? ShowWindowRequested;
    public event Action? RestartBackendRequested;
    public event Action? ExitAndStopBackendRequested;

    public TrayIconService()
    {
        Icon icon;
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            icon = streamInfo != null ? new Icon(streamInfo.Stream) : SystemIcons.Application;
        }
        catch
        {
            icon = SystemIcons.Application;
        }

        var menu = new Forms.ContextMenuStrip();

        var openItem = new Forms.ToolStripMenuItem("打开 ComfyEverywhere");
        openItem.Font = new Font(openItem.Font, System.Drawing.FontStyle.Bold);
        openItem.Click += (_, _) => ShowWindowRequested?.Invoke();

        _statusItem = new Forms.ToolStripMenuItem("ComfyUI 后端：已停止") { Enabled = false };

        _restartBackendItem = new Forms.ToolStripMenuItem("重启 ComfyUI 后端");
        _restartBackendItem.Click += (_, _) => RestartBackendRequested?.Invoke();

        var exitItem = new Forms.ToolStripMenuItem("退出 ComfyEverywhere（停止后端）");
        exitItem.Click += (_, _) => ExitAndStopBackendRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_statusItem);
        menu.Items.Add(_restartBackendItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "ComfyEverywhere",
            ContextMenuStrip = menu,
            Visible = false
        };

        _notifyIcon.DoubleClick += (_, _) => ShowWindowRequested?.Invoke();
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                ShowWindowRequested?.Invoke();
        };
    }

    public void UpdateBackendStatus(bool isManagedRunning, bool isExternalRunning, bool isStarting)
    {
        if (_disposed) return;
        string statusText = isStarting
            ? "ComfyUI 后端：启动中..."
            : isManagedRunning
                ? "ComfyUI 后端：运行中（托管）"
                : isExternalRunning
                    ? "ComfyUI 后端：外部运行中"
                    : "ComfyUI 后端：已停止";

        _statusItem.Text = statusText;
        _restartBackendItem.Enabled = isManagedRunning || isStarting;
        _notifyIcon.Text = isManagedRunning ? "ComfyEverywhere — 后端运行中" : "ComfyEverywhere";
    }

    public void ShowInTray(bool backendRunning)
    {
        if (_disposed) return;
        _notifyIcon.Visible = true;
        if (!_balloonShownOnce)
        {
            _balloonShownOnce = true;
            var msg = backendRunning
                ? "ComfyEverywhere 已最小化至系统托盘，ComfyUI 后端继续在后台运行。右键托盘图标退出时将自动停止后端。"
                : "ComfyEverywhere 已最小化至系统托盘，点击托盘图标可随时恢复窗口。";
            _notifyIcon.ShowBalloonTip(2600, "ComfyEverywhere", msg, Forms.ToolTipIcon.Info);
        }
    }

    public void HideFromTray()
    {
        if (_disposed) return;
        _notifyIcon.Visible = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        catch { }
    }
}
