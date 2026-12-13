using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public class LocalBackendService
{
    private readonly object _lock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Queue<(string Text, bool IsError)> _logBuffer = new();
    private const int MaxBufferedLines = 1500;

    private Process? _process;
    private bool _isStarting;
    private bool _isExternalRunning;
    private bool _readyFiredForCurrentRun;
    private int _activePort = 8188;
    private DateTime? _startedAt;
    private static readonly HttpClient ProbeHttp = new() { Timeout = TimeSpan.FromMilliseconds(1600) };

    public bool IsManagedRunning
    {
        get
        {
            lock (_lock)
            {
                try { return _process != null && !_process.HasExited; }
                catch { return false; }
            }
        }
    }

    public bool IsExternalRunning => _isExternalRunning;
    public bool IsRunning => IsManagedRunning || _isExternalRunning;
    public bool IsStarting => _isStarting;
    public int ActivePort => _activePort;
    public DateTime? StartedAt => _startedAt;

    public int? ManagedPid
    {
        get
        {
            lock (_lock)
            {
                try { return _process != null && !_process.HasExited ? _process.Id : null; }
                catch { return null; }
            }
        }
    }

    public event Action? StatusChanged;
    public event Action<string, bool>? LogReceived;
    public event Action<string>? BackendReady;

    public List<(string Text, bool IsError)> GetBufferedLogs()
    {
        lock (_lock)
        {
            return new List<(string, bool)>(_logBuffer);
        }
    }

    public void ClearLogs()
    {
        lock (_lock)
        {
            _logBuffer.Clear();
        }
    }

    private void AppendLog(string line, bool isError = false)
    {
        lock (_lock)
        {
            _logBuffer.Enqueue((line, isError));
            while (_logBuffer.Count > MaxBufferedLines)
            {
                _logBuffer.Dequeue();
            }
        }
        LogReceived?.Invoke(line, isError);
    }

    public static int ExtractPortFromArgs(string? args, int fallbackPort = 8188)
    {
        if (!string.IsNullOrWhiteSpace(args))
        {
            var m = Regex.Match(args, @"--port(?:=|\s+)(\d+)", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > 0 && p <= 65535)
                return p;
        }
        return fallbackPort > 0 && fallbackPort <= 65535 ? fallbackPort : 8188;
    }

    public async Task<bool> ProbePortAsync(int port)
    {
        _activePort = port > 0 && port <= 65535 ? port : 8188;
        try
        {
            using var resp = await ProbeHttp.GetAsync($"http://127.0.0.1:{_activePort}/system_stats");
            var alive = resp.IsSuccessStatusCode;
            var external = alive && !IsManagedRunning;
            var changed = external != _isExternalRunning;
            _isExternalRunning = external;
            if (alive && _isStarting)
            {
                _isStarting = false;
                changed = true;
            }
            if (changed) StatusChanged?.Invoke();
            return alive;
        }
        catch
        {
            if (_isExternalRunning)
            {
                _isExternalRunning = false;
                StatusChanged?.Invoke();
            }
            return false;
        }
    }

    public async Task<(bool Ok, string Message)> StartAsync(BackendLaunchConfig cfg)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            return await StartCoreAsync(cfg);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<(bool Ok, string Message)> StartCoreAsync(BackendLaunchConfig cfg)
    {
        if (IsManagedRunning)
            return (true, "ComfyUI 后端已在运行中");

        var root = (cfg.ComfyRootPath ?? "").Trim();
        if (string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root, "main.py")))
            return (false, "未找到 ComfyUI main.py，请检查 ComfyUI 路径设置");

        var pythonExe = cfg.ResolvePythonExecutable();
        if (string.IsNullOrEmpty(pythonExe) || !File.Exists(pythonExe))
            return (false, "未找到 Python 解释器，请检查虚拟环境 / Python 路径");

        var port = ExtractPortFromArgs(cfg.LaunchArgs, cfg.Port);
        _activePort = port;

        // Check if an external ComfyUI is already listening on this port
        if (await ProbePortAsync(port))
        {
            AppendLog($"[ComfyEverywhere] 检测到端口 {port} 已有运行中的 ComfyUI 实例。", false);
            return (true, $"端口 {port} 已有运行中的 ComfyUI 实例");
        }

        // Build final CLI arguments
        var argBuilder = new StringBuilder();
        argBuilder.Append("main.py");

        var userArgs = (cfg.LaunchArgs ?? "").Trim();
        if (!string.IsNullOrEmpty(userArgs))
        {
            argBuilder.Append(' ').Append(userArgs);
        }

        // Ensure port is passed if non-default and not already in LaunchArgs
        if (!Regex.IsMatch(userArgs, @"--port(?:\s|=|$)", RegexOptions.IgnoreCase) && port != 8188)
        {
            argBuilder.Append(" --port ").Append(port);
        }

        // Apply custom input/output directory if user changed it from default and did not specify in raw args
        var defaultInput = Path.Combine(root, "input");
        if (!string.IsNullOrWhiteSpace(cfg.InputDirectory) &&
            !PathsEqual(cfg.InputDirectory, defaultInput) &&
            !Regex.IsMatch(userArgs, @"--input-directory(?:\s|=|$)", RegexOptions.IgnoreCase))
        {
            argBuilder.Append($" --input-directory \"{cfg.InputDirectory.Trim()}\"");
        }

        var defaultOutput = Path.Combine(root, "output");
        if (!string.IsNullOrWhiteSpace(cfg.OutputDirectory) &&
            !PathsEqual(cfg.OutputDirectory, defaultOutput) &&
            !Regex.IsMatch(userArgs, @"--output-directory(?:\s|=|$)", RegexOptions.IgnoreCase))
        {
            argBuilder.Append($" --output-directory \"{cfg.OutputDirectory.Trim()}\"");
        }

        // Generate managed extra_model_paths.yaml if user added extra model directories
        var extraYamlPath = WriteManagedExtraModelPathsYaml(cfg);
        if (!string.IsNullOrEmpty(extraYamlPath))
        {
            argBuilder.Append($" --extra-model-paths-config \"{extraYamlPath}\"");
        }

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = argBuilder.ToString(),
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Activate virtual environment PATH & UTF-8 unbuffered output
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";

        var pyDir = Path.GetDirectoryName(pythonExe);
        if (!string.IsNullOrEmpty(pyDir))
        {
            var curPath = psi.Environment.TryGetValue("PATH", out var pVal) ? pVal : Environment.GetEnvironmentVariable("PATH") ?? "";
            psi.Environment["PATH"] = pyDir + ";" + curPath;
        }
        if (!string.IsNullOrWhiteSpace(cfg.VenvPath) && Directory.Exists(cfg.VenvPath))
        {
            psi.Environment["VIRTUAL_ENV"] = cfg.VenvPath.Trim();
        }

        foreach (var kv in cfg.EnvVars)
        {
            var k = (kv.Key ?? "").Trim();
            if (!string.IsNullOrEmpty(k))
            {
                psi.Environment[k] = kv.Value ?? "";
            }
        }

        try
        {
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _readyFiredForCurrentRun = false;

            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                AppendLog(e.Data, false);
                CheckReadyLine(e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                var isWarnOrErr = e.Data.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                                  e.Data.Contains("traceback", StringComparison.OrdinalIgnoreCase) ||
                                  e.Data.Contains("exception", StringComparison.OrdinalIgnoreCase);
                AppendLog(e.Data, isWarnOrErr);
                CheckReadyLine(e.Data);
            };
            proc.Exited += (_, _) =>
            {
                int exitCode = -1;
                try { exitCode = proc.ExitCode; } catch { }
                lock (_lock)
                {
                    if (_process == proc) _process = null;
                }
                _isStarting = false;
                _startedAt = null;
                AppendLog($"[ComfyEverywhere] ComfyUI 进程已退出 (退出码: {exitCode})", exitCode != 0);
                StatusChanged?.Invoke();
            };

            AppendLog($"[ComfyEverywhere] 正在启动 ComfyUI...", false);
            AppendLog($"> \"{pythonExe}\" {argBuilder}", false);

            if (!proc.Start())
                return (false, "无法启动 Python 进程");

            lock (_lock)
            {
                _process = proc;
            }
            _isStarting = true;
            _isExternalRunning = false;
            _startedAt = DateTime.Now;
            try { proc.StandardInput.Close(); } catch { }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            StatusChanged?.Invoke();

            // Background readiness poll fallback in case stdout message differs
            _ = PollUntilReadyAsync(port, proc);

            return (true, "正在启动 ComfyUI 后端...");
        }
        catch (Exception ex)
        {
            _isStarting = false;
            AppendLog($"[ComfyEverywhere] 启动失败：{ex.Message}", true);
            StatusChanged?.Invoke();
            return (false, $"启动失败：{ex.Message}");
        }
    }

    private void CheckReadyLine(string line)
    {
        if (_readyFiredForCurrentRun) return;
        if (line.Contains("To see the GUI go to:", StringComparison.OrdinalIgnoreCase))
        {
            _readyFiredForCurrentRun = true;
            _isStarting = false;
            StatusChanged?.Invoke();
            BackendReady?.Invoke($"http://127.0.0.1:{_activePort}");
        }
    }

    private async Task PollUntilReadyAsync(int port, Process proc)
    {
        for (int i = 0; i < 120; i++)
        {
            await Task.Delay(1500);
            try { if (proc.HasExited) return; } catch { return; }
            if (_readyFiredForCurrentRun) return;
            try
            {
                using var resp = await ProbeHttp.GetAsync($"http://127.0.0.1:{port}/system_stats");
                if (resp.IsSuccessStatusCode)
                {
                    if (!_readyFiredForCurrentRun)
                    {
                        _readyFiredForCurrentRun = true;
                        _isStarting = false;
                        StatusChanged?.Invoke();
                        BackendReady?.Invoke($"http://127.0.0.1:{port}");
                    }
                    return;
                }
            }
            catch { }
        }
    }

    public async Task<(bool Ok, string Message)> StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            return await StopCoreAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<(bool Ok, string Message)> StopCoreAsync()
    {
        Process? proc;
        lock (_lock)
        {
            proc = _process;
        }

        if (proc == null)
        {
            _isStarting = false;
            StatusChanged?.Invoke();
            return (true, _isExternalRunning
                ? "当前 ComfyUI 是由外部程序启动的，请在其启动器中关闭"
                : "后端未运行");
        }

        try
        {
            AppendLog("[ComfyEverywhere] 正在停止 ComfyUI 进程树...", false);
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                await Task.Run(() => proc.WaitForExit(5000));
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[ComfyEverywhere] 停止进程异常：{ex.Message}", true);
        }
        finally
        {
            lock (_lock)
            {
                if (_process == proc) _process = null;
            }
            _isStarting = false;
            _startedAt = null;
            StatusChanged?.Invoke();
        }

        return (true, "ComfyUI 后端已停止");
    }

    public async Task<(bool Ok, string Message)> RestartAsync(BackendLaunchConfig cfg)
    {
        if (IsManagedRunning)
        {
            await StopAsync();
            await Task.Delay(700);
        }
        return await StartAsync(cfg);
    }

    private static string? WriteManagedExtraModelPathsYaml(BackendLaunchConfig cfg)
    {
        var extras = cfg.ExtraModelPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p.Trim()))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!cfg.EnableSharedModels || extras.Count == 0)
            return null;

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComfyEverywhere");
        Directory.CreateDirectory(dir);
        var yamlPath = Path.Combine(dir, "extra_model_paths_managed.yaml");

        var sb = new StringBuilder();
        sb.AppendLine("# Auto-generated by ComfyEverywhere Backend Launcher");
        for (int i = 0; i < extras.Count; i++)
        {
            var basePath = extras[i].Replace('\\', '/');
            sb.AppendLine($"comfyeverywhere_extra_{i + 1}:");
            sb.AppendLine($"  base_path: \"{basePath}\"");
            sb.AppendLine("  checkpoints: checkpoints/");
            sb.AppendLine("  clip: clip/");
            sb.AppendLine("  clip_vision: clip_vision/");
            sb.AppendLine("  configs: configs/");
            sb.AppendLine("  controlnet: controlnet/");
            sb.AppendLine("  diffusion_models: |");
            sb.AppendLine("    diffusion_models/");
            sb.AppendLine("    unet/");
            sb.AppendLine("  embeddings: embeddings/");
            sb.AppendLine("  loras: loras/");
            sb.AppendLine("  text_encoders: text_encoders/");
            sb.AppendLine("  upscale_models: upscale_models/");
            sb.AppendLine("  vae: vae/");
            sb.AppendLine();
        }
        File.WriteAllText(yamlPath, sb.ToString(), new UTF8Encoding(false));
        return yamlPath;
    }

    public async Task<BackendBuildInfo> InspectBuildInfoAsync(BackendLaunchConfig cfg, string? gitExe)
    {
        var root = (cfg.ComfyRootPath ?? "").Trim();
        var info = new BackendBuildInfo
        {
            RootPath = string.IsNullOrEmpty(root) ? "未配置" : root,
            VenvPath = string.IsNullOrWhiteSpace(cfg.VenvPath) ? (cfg.ResolvePythonExecutable() is { Length: > 0 } py ? py : "未配置") : cfg.VenvPath.Trim()
        };

        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            info.DiskUsageText = "-";
            return info;
        }

        if (!string.IsNullOrEmpty(gitExe) && Directory.Exists(Path.Combine(root, ".git")))
        {
            info.RepoUrl = (await RunQuickGitAsync(gitExe, root, "remote get-url origin")) ?? "-";
            info.Branch = (await RunQuickGitAsync(gitExe, root, "rev-parse --abbrev-ref HEAD")) ?? "-";
            info.FullCommit = (await RunQuickGitAsync(gitExe, root, "rev-parse HEAD")) ?? "-";
            info.ShortCommit = info.FullCommit.Length >= 7 ? info.FullCommit[..7] : info.FullCommit;
            info.LastCommitDate = (await RunQuickGitAsync(gitExe, root, "log -1 --format=%cs")) ?? "-";
        }

        // Count models quickly
        var modelsDir = Path.Combine(root, "models");
        info.ModelFileCount = await Task.Run(() => CountModelFiles(modelsDir));

        return info;
    }

    public Task<string> CalculateDiskUsageAsync(string rootPath, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                return "-";
            long total = 0;
            try
            {
                var opts = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var fi in new DirectoryInfo(rootPath).EnumerateFiles("*", opts))
                {
                    if (ct.IsCancellationRequested) return "已取消";
                    total += fi.Length;
                }
            }
            catch { }

            if (total >= 1024L * 1024L * 1024L)
                return $"{total / (1024.0 * 1024.0 * 1024.0):F1} GB";
            if (total >= 1024L * 1024L)
                return $"{total / (1024.0 * 1024.0):F0} MB";
            return $"{Math.Max(1, total / 1024)} KB";
        }, ct);
    }

    public static int CountModelFiles(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return 0;
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".safetensors", ".ckpt", ".pt", ".pth", ".bin", ".gguf", ".onnx", ".sft" };
        int count = 0;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
            {
                if (exts.Contains(Path.GetExtension(f))) count++;
            }
        }
        catch { }
        return count;
    }

    public async Task<int> RunVenvCommandAsync(
        BackendLaunchConfig cfg,
        string command,
        Action<string, bool> onOutput,
        CancellationToken ct)
    {
        var root = string.IsNullOrWhiteSpace(cfg.ComfyRootPath) || !Directory.Exists(cfg.ComfyRootPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : cfg.ComfyRootPath.Trim();

        var pythonExe = cfg.ResolvePythonExecutable();
        var pyDir = !string.IsNullOrEmpty(pythonExe) ? Path.GetDirectoryName(pythonExe) : null;

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoLogo -NoProfile -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; {command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (!string.IsNullOrEmpty(pyDir))
        {
            var curPath = psi.Environment.TryGetValue("PATH", out var pVal) ? pVal : Environment.GetEnvironmentVariable("PATH") ?? "";
            psi.Environment["PATH"] = pyDir + ";" + curPath;
        }
        if (!string.IsNullOrWhiteSpace(cfg.VenvPath) && Directory.Exists(cfg.VenvPath))
            psi.Environment["VIRTUAL_ENV"] = cfg.VenvPath.Trim();
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var kv in cfg.EnvVars)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key))
                psi.Environment[kv.Key.Trim()] = kv.Value ?? "";
        }

        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data, false); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data, true); };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        await proc.WaitForExitAsync(ct);
        return proc.ExitCode;
    }

    private static async Task<string?> RunQuickGitAsync(string gitExe, string workDir, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = gitExe,
                Arguments = args,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? output.Trim() : null;
        }
        catch { return null; }
    }

    private static bool PathsEqual(string a, string b)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(a.Trim()).TrimEnd('\\', '/'),
                Path.GetFullPath(b.Trim()).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
