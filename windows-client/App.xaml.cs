using System;
using System.IO;
using System.Windows;
using System.Threading;
using System.Security.Principal;

namespace ComfyEverywhere;

public partial class App : Application
{
    private EventWaitHandle? _activation;
    private RegisteredWaitHandle? _listener;

    protected override void OnExit(ExitEventArgs e)
    {
        _listener?.Unregister(null);
        _activation?.Dispose();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        using var identity = WindowsIdentity.GetCurrent();
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset,
            $@"Local\ComfyEverywhere.Activate.{identity.User?.Value}", out bool first);
        if (!first)
        {
            _activation.Set();
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ComfyEverywhere");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {args.Exception}\n\n");
            }
            catch { }
            MessageBox.Show($"发生未处理异常：{args.Exception.Message}", "ComfyEverywhere", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        _listener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(window.RestoreFromTray);
        }, null, Timeout.Infinite, false);
    }
}
