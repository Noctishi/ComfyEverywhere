using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace ComfyEverywhere.Models;

public enum BackendExitBehavior
{
    Ask,
    MinimizeToTray,
    StopOnExit,
    KeepRunning // Legacy alias, auto-migrated to MinimizeToTray
}

public enum GitMirrorMode
{
    Official,
    GhProxy,
    GhFast,
    Custom
}

public enum PluginStatusKind
{
    Unknown,
    UpToDate,
    UpdateAvailable,
    NotGit,
    Disabled,
    Error
}

public class BackendLaunchConfig
{
    public string ComfyRootPath { get; set; } = "";
    public string VenvPath { get; set; } = "";
    public string PythonExePath { get; set; } = "";
    public string LaunchArgs { get; set; } = "--listen";
    public int Port { get; set; } = 8188;
    public string InputDirectory { get; set; } = "";
    public string OutputDirectory { get; set; } = "";
    public bool EnableSharedModels { get; set; } = true;
    public List<string> ExtraModelPaths { get; set; } = new();
    public List<HeaderPair> EnvVars { get; set; } = new();
    public BackendExitBehavior ExitBehavior { get; set; } = BackendExitBehavior.Ask;
    public bool AutoStartOnAppLaunch { get; set; } = false;
    public bool AutoReloadWorkspaceOnReady { get; set; } = true;

    // Plugin Manager shared preferences
    public bool AutoInstallRequirements { get; set; } = true;
    public GitMirrorMode GitMirror { get; set; } = GitMirrorMode.Official;
    public string CustomGitMirrorPrefix { get; set; } = "https://gh-proxy.com/";
    public bool IncludeNodeNameSearch { get; set; } = false;

    public void EnsureDefaults()
    {
        ExtraModelPaths ??= new List<string>();
        EnvVars ??= new List<HeaderPair>();
        if (ExitBehavior == BackendExitBehavior.KeepRunning)
            ExitBehavior = BackendExitBehavior.MinimizeToTray;
        if (Port <= 0 || Port > 65535) Port = 8188;

        // Auto-discover default local ComfyUI installation if unconfigured
        if (string.IsNullOrWhiteSpace(ComfyRootPath))
        {
            var candidates = new[] { @"D:\AI\ComfyUI", @"C:\ComfyUI", @"D:\ComfyUI" };
            foreach (var c in candidates)
            {
                if (Directory.Exists(c) && File.Exists(Path.Combine(c, "main.py")))
                {
                    ComfyRootPath = c;
                    break;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(ComfyRootPath))
        {
            if (string.IsNullOrWhiteSpace(VenvPath))
            {
                var venvCandidate = Path.Combine(ComfyRootPath, "venv");
                if (Directory.Exists(venvCandidate)) VenvPath = venvCandidate;
            }
            if (string.IsNullOrWhiteSpace(PythonExePath))
            {
                PythonExePath = ResolvePythonExecutable();
            }
            if (string.IsNullOrWhiteSpace(InputDirectory))
            {
                InputDirectory = Path.Combine(ComfyRootPath, "input");
            }
            if (string.IsNullOrWhiteSpace(OutputDirectory))
            {
                OutputDirectory = Path.Combine(ComfyRootPath, "output");
                if (string.Equals(LaunchArgs?.Trim(), "--listen", StringComparison.OrdinalIgnoreCase))
                {
                    LaunchArgs = $"--listen --output-directory \"{OutputDirectory}\"";
                }
            }
        }
    }

    public string ResolvePythonExecutable()
    {
        if (!string.IsNullOrWhiteSpace(PythonExePath) && File.Exists(PythonExePath))
            return PythonExePath;

        if (!string.IsNullOrWhiteSpace(VenvPath))
        {
            var p1 = Path.Combine(VenvPath, "Scripts", "python.exe");
            if (File.Exists(p1)) return p1;
            var p2 = Path.Combine(VenvPath, "python.exe");
            if (File.Exists(p2)) return p2;
        }

        if (!string.IsNullOrWhiteSpace(ComfyRootPath))
        {
            var embedded = Path.Combine(ComfyRootPath, "python_embeded", "python.exe");
            if (File.Exists(embedded)) return embedded;
            var venvPy = Path.Combine(ComfyRootPath, "venv", "Scripts", "python.exe");
            if (File.Exists(venvPy)) return venvPy;
            var parentEmbedded = Path.Combine(Directory.GetParent(ComfyRootPath)?.FullName ?? "", "python_embeded", "python.exe");
            if (File.Exists(parentEmbedded)) return parentEmbedded;
        }

        return PythonExePath ?? "";
    }

    public string RewriteGitUrl(string url)
    {
        var clean = (url ?? "").Trim();
        if (string.IsNullOrEmpty(clean)) return clean;
        if (!clean.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            return clean;

        return GitMirror switch
        {
            GitMirrorMode.GhProxy => "https://gh-proxy.com/" + clean,
            GitMirrorMode.GhFast => "https://ghfast.top/" + clean,
            GitMirrorMode.Custom when !string.IsNullOrWhiteSpace(CustomGitMirrorPrefix) =>
                CustomGitMirrorPrefix.Trim().TrimEnd('/') + "/" + clean,
            _ => clean
        };
    }
}

public class BackendBuildInfo
{
    public string RepoUrl { get; set; } = "-";
    public string Branch { get; set; } = "-";
    public string FullCommit { get; set; } = "-";
    public string ShortCommit { get; set; } = "-";
    public string LastCommitDate { get; set; } = "-";
    public string VenvPath { get; set; } = "-";
    public string RootPath { get; set; } = "-";
    public string DiskUsageText { get; set; } = "计算中...";
    public int ModelFileCount { get; set; }
}

public class InstalledPluginItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _statusText = "未检查";
    private PluginStatusKind _statusKind = PluginStatusKind.Unknown;
    private int _behindCount;
    private bool _isDisabled;
    private string _shortCommit = "未知";
    private string _commitDate = "未知";

    public string FolderName { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsGitRepo { get; set; }
    public string RepoUrl { get; set; } = "";
    public bool HasRequirements { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsDisabled
    {
        get => _isDisabled;
        set
        {
            if (_isDisabled != value)
            {
                _isDisabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ToggleButtonText));
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public string ShortCommit
    {
        get => _shortCommit;
        set { if (_shortCommit != value) { _shortCommit = value; OnPropertyChanged(); } }
    }

    public string CommitDate
    {
        get => _commitDate;
        set { if (_commitDate != value) { _commitDate = value; OnPropertyChanged(); } }
    }

    public string StatusText
    {
        get => _statusText;
        set { if (_statusText != value) { _statusText = value; OnPropertyChanged(); } }
    }

    public PluginStatusKind StatusKind
    {
        get => _statusKind;
        set
        {
            if (_statusKind != value)
            {
                _statusKind = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUpdate));
            }
        }
    }

    public int BehindCount
    {
        get => _behindCount;
        set { if (_behindCount != value) { _behindCount = value; OnPropertyChanged(); } }
    }

    [JsonIgnore] public bool HasUpdate => StatusKind == PluginStatusKind.UpdateAvailable;
    [JsonIgnore] public string DisplayName => IsDisabled ? $"{FolderName}（已禁用）" : FolderName;
    [JsonIgnore] public string RepoDisplay => string.IsNullOrWhiteSpace(RepoUrl) ? (IsGitRepo ? "本地 Git 仓库" : "非 Git 仓库") : RepoUrl;
    [JsonIgnore] public string ToggleButtonText => IsDisabled ? "启用" : "禁用";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class MarketPluginItem : INotifyPropertyChanged
{
    private bool _isInstalled;
    private bool _isInstalling;

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string ReferenceUrl { get; set; } = "";
    public string CloneUrl { get; set; } = "";
    public string InstallType { get; set; } = "git-clone";
    public List<string> NodeNames { get; set; } = new();

    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled != value)
            {
                _isInstalled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(InstallButtonText));
                OnPropertyChanged(nameof(CanInstall));
            }
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        set
        {
            if (_isInstalling != value)
            {
                _isInstalling = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(InstallButtonText));
                OnPropertyChanged(nameof(CanInstall));
            }
        }
    }

    [JsonIgnore]
    public string InstallButtonText => IsInstalling ? "安装中..." : (IsInstalled ? "已安装" : "安装");

    [JsonIgnore]
    public bool CanInstall => !IsInstalled && !IsInstalling && !string.IsNullOrWhiteSpace(CloneUrl);

    [JsonIgnore]
    public string NodeCountHint => NodeNames.Count > 0 ? $"含 {NodeNames.Count} 个节点" : "";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class GitCommitEntry
{
    public string ShortHash { get; set; } = "";
    public string FullHash { get; set; } = "";
    public string Date { get; set; } = "";
    public string Author { get; set; } = "";
    public string Subject { get; set; } = "";
    public bool IsCurrent { get; set; }

    public string DisplayLine => IsCurrent
        ? $"● [当前] {ShortHash}  {Date}  {Subject}"
        : $"   {ShortHash}  {Date}  {Subject}";
}

public class WorkflowMissingPluginItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private bool _isInstalled;

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string CloneUrl { get; set; } = "";
    public List<string> MissingNodes { get; set; } = new();
    public bool IsUnknown { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled != value)
            {
                _isInstalled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(CanSelect));
            }
        }
    }

    [JsonIgnore]
    public bool CanSelect => !IsUnknown && !IsInstalled;

    [JsonIgnore]
    public string MissingNodesText => string.Join(", ", MissingNodes);

    [JsonIgnore]
    public string StatusLabel => IsUnknown ? "未匹配仓库" : (IsInstalled ? "已安装" : "待安装");

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
