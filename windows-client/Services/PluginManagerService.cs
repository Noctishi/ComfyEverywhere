using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public enum LocalLoraManagerStatus
{
    NotConfigured,
    NotInstalled,
    OfficialInstalled,
    ModdedInstalled
}

public class PluginManagerService
{
    public const string ModdedLoraManagerRepoUrl =
        "https://github.com/Noctishi/ComfyUI-Lora-Manager-Enhanced";
    public const string ModdedLoraManagerFolderName = "comfyui-lora-manager";

    private const string OnlineCustomNodeListUrl =
        "https://raw.githubusercontent.com/ltdrdata/ComfyUI-Manager/main/custom-node-list.json";
    private const string OnlineExtensionNodeMapUrl =
        "https://raw.githubusercontent.com/ltdrdata/ComfyUI-Manager/main/extension-node-map.json";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    private static readonly HashSet<string> BuiltinUiPseudoNodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Note", "MarkdownNote", "Reroute", "PrimitiveNode", "SetNode", "GetNode"
    };

    public string? GitExecutable { get; private set; }
    public string GitVersion { get; private set; } = "未检测到 Git";
    public bool IsGitReady => !string.IsNullOrEmpty(GitExecutable);

    public async Task DetectGitAsync(string? comfyRoot = null)
    {
        var candidates = new List<string> { "git" };
        candidates.Add(@"C:\Program Files\Git\cmd\git.exe");
        candidates.Add(@"C:\Program Files\Git\bin\git.exe");
        candidates.Add(@"C:\Program Files (x86)\Git\cmd\git.exe");

        if (!string.IsNullOrWhiteSpace(comfyRoot))
        {
            var parent = Directory.GetParent(comfyRoot)?.FullName;
            if (!string.IsNullOrEmpty(parent))
            {
                candidates.Add(Path.Combine(parent, "git", "cmd", "git.exe"));
                candidates.Add(Path.Combine(parent, "PortableGit", "cmd", "git.exe"));
            }
        }

        foreach (var cand in candidates)
        {
            if (cand != "git" && !File.Exists(cand)) continue;
            var (code, stdout, _) = await RunCaptureAsync(cand, "--version", Environment.CurrentDirectory, CancellationToken.None);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                GitExecutable = cand;
                GitVersion = stdout.Trim();
                return;
            }
        }

        GitExecutable = null;
        GitVersion = "未检测到 Git（请先安装 Git for Windows）";
    }

    public async Task<(string Branch, string ShortHash, string FullHash, string Date, string RepoUrl)> GetCoreInfoAsync(string comfyRoot)
    {
        if (!IsGitReady || string.IsNullOrWhiteSpace(comfyRoot) || !Directory.Exists(Path.Combine(comfyRoot, ".git")))
            return ("非 Git 仓库", "-", "-", "-", "-");

        var branch = (await RunCaptureAsync(GitExecutable!, "rev-parse --abbrev-ref HEAD", comfyRoot, CancellationToken.None)).Stdout.Trim();
        var fullHash = (await RunCaptureAsync(GitExecutable!, "rev-parse HEAD", comfyRoot, CancellationToken.None)).Stdout.Trim();
        var shortHash = fullHash.Length >= 8 ? fullHash[..8] : fullHash;
        var date = (await RunCaptureAsync(GitExecutable!, "log -1 --format=%cd --date=format:\"%Y-%m-%d %H:%M\"", comfyRoot, CancellationToken.None)).Stdout.Trim().Trim('"');
        var repo = (await RunCaptureAsync(GitExecutable!, "remote get-url origin", comfyRoot, CancellationToken.None)).Stdout.Trim();
        return (branch, shortHash, fullHash, date, repo);
    }

    public async Task<(bool Ok, int BehindCount, string Summary)> CheckRepoUpdateAsync(string repoDir, CancellationToken ct)
    {
        if (!IsGitReady) return (false, 0, "Git 未就绪");
        if (!HasGitDir(repoDir)) return (false, 0, "非 Git 仓库");

        var fetch = await RunCaptureAsync(GitExecutable!, "fetch --quiet", repoDir, ct);
        if (fetch.ExitCode != 0)
        {
            var err = string.IsNullOrWhiteSpace(fetch.Stderr) ? "网络或权限错误" : fetch.Stderr.Trim().Split('\n').First();
            return (false, 0, $"检查失败：{err}");
        }

        var countRes = await RunCaptureAsync(GitExecutable!, "rev-list HEAD..@{u} --count", repoDir, ct);
        if (countRes.ExitCode != 0)
        {
            // Detached HEAD or no upstream — try origin/HEAD
            countRes = await RunCaptureAsync(GitExecutable!, "rev-list HEAD..origin/HEAD --count", repoDir, ct);
        }

        if (countRes.ExitCode == 0 && int.TryParse(countRes.Stdout.Trim(), out var behind))
        {
            return behind > 0
                ? (true, behind, $"有 {behind} 个新提交")
                : (true, 0, "已是最新");
        }

        return (true, 0, "游离版本 (Detached)");
    }

    public async Task<List<GitCommitEntry>> GetCommitHistoryAsync(string repoDir, int maxCount = 40, CancellationToken ct = default)
    {
        var list = new List<GitCommitEntry>();
        if (!IsGitReady || !HasGitDir(repoDir)) return list;

        var curHash = (await RunCaptureAsync(GitExecutable!, "rev-parse HEAD", repoDir, ct)).Stdout.Trim();
        var res = await RunCaptureAsync(
            GitExecutable!,
            $"log -n {maxCount} --date=format:\"%Y-%m-%d %H:%M\" --pretty=format:\"%h|%H|%ad|%an|%s\"",
            repoDir,
            ct);

        if (res.ExitCode != 0) return list;
        foreach (var rawLine in res.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().Trim('"');
            var parts = line.Split('|', 5);
            if (parts.Length < 5) continue;
            list.Add(new GitCommitEntry
            {
                ShortHash = parts[0],
                FullHash = parts[1],
                Date = parts[2],
                Author = parts[3],
                Subject = parts[4],
                IsCurrent = string.Equals(parts[1], curHash, StringComparison.OrdinalIgnoreCase)
            });
        }
        return list;
    }

    public async Task<(bool Ok, string Message)> PullRepoAsync(
        string repoDir,
        string? pythonExe,
        bool installReqs,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        if (!IsGitReady) return (false, "未检测到 Git");
        onLog($"[Git] 正在拉取更新：{repoDir}", false);
        var code = await RunStreamingAsync(GitExecutable!, "pull --ff-only", repoDir, onLog, ct);
        if (code != 0)
        {
            // Fallback to normal git pull if branch diverged or ff-only failed
            onLog("[Git] --ff-only 失败，尝试常规 git pull...", false);
            code = await RunStreamingAsync(GitExecutable!, "pull", repoDir, onLog, ct);
        }

        if (code != 0)
            return (false, $"git pull 失败 (退出码 {code})");

        if (installReqs)
        {
            var reqPath = Path.Combine(repoDir, "requirements.txt");
            if (File.Exists(reqPath) && !string.IsNullOrWhiteSpace(pythonExe) && File.Exists(pythonExe))
            {
                onLog($"[Pip] 正在安装依赖：{reqPath}", false);
                var pipCode = await RunStreamingAsync(pythonExe, $"-m pip install -r \"{reqPath}\"", repoDir, onLog, ct);
                if (pipCode != 0)
                    return (true, "代码已更新，但部分依赖安装失败（详见终端日志）");
            }
        }

        return (true, "更新完成");
    }

    public async Task<(bool Ok, string Message)> CheckoutCommitAsync(
        string repoDir,
        string commitHash,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        if (!IsGitReady) return (false, "未检测到 Git");
        onLog($"[Git] 正在切换版本至 {commitHash} ...", false);
        var code = await RunStreamingAsync(GitExecutable!, $"checkout {commitHash}", repoDir, onLog, ct);
        return code == 0 ? (true, $"已切换至 {commitHash}") : (false, $"切换版本失败 (退出码 {code})");
    }

    public async Task<List<InstalledPluginItem>> ScanInstalledPluginsAsync(string comfyRoot, CancellationToken ct = default)
    {
        var results = new List<InstalledPluginItem>();
        if (string.IsNullOrWhiteSpace(comfyRoot)) return results;
        var customNodesDir = Path.Combine(comfyRoot, "custom_nodes");
        if (!Directory.Exists(customNodesDir)) return results;

        var dirs = new List<(string Path, bool Disabled)>();
        foreach (var dir in Directory.GetDirectories(customNodesDir))
        {
            var name = Path.GetFileName(dir);
            if (string.Equals(name, "__pycache__", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(name, ".disabled", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var disabledDir in Directory.GetDirectories(dir))
                {
                    var dName = Path.GetFileName(disabledDir);
                    if (!string.Equals(dName, "__pycache__", StringComparison.OrdinalIgnoreCase))
                        dirs.Add((disabledDir, true));
                }
                continue;
            }
            dirs.Add((dir, false));
        }

        using var sem = new SemaphoreSlim(8);
        var tasks = dirs.Select(async entry =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var name = Path.GetFileName(entry.Path);
                var isGit = HasGitDir(entry.Path);
                var item = new InstalledPluginItem
                {
                    FolderName = name,
                    FullPath = entry.Path,
                    IsDisabled = entry.Disabled,
                    IsGitRepo = isGit,
                    HasRequirements = File.Exists(Path.Combine(entry.Path, "requirements.txt")),
                    StatusKind = entry.Disabled
                        ? PluginStatusKind.Disabled
                        : (isGit ? PluginStatusKind.Unknown : PluginStatusKind.NotGit),
                    StatusText = entry.Disabled
                        ? "已禁用"
                        : (isGit ? "待检查" : "非 Git 仓库")
                };

                if (isGit && IsGitReady)
                {
                    var urlRes = await RunCaptureAsync(GitExecutable!, "remote get-url origin", entry.Path, ct);
                    if (urlRes.ExitCode == 0) item.RepoUrl = urlRes.Stdout.Trim();

                    var logRes = await RunCaptureAsync(
                        GitExecutable!,
                        "log -1 --date=format:\"%Y-%m-%d %H:%M\" --pretty=format:\"%h|%ad\"",
                        entry.Path,
                        ct);
                    if (logRes.ExitCode == 0)
                    {
                        var parts = logRes.Stdout.Trim().Trim('"').Split('|', 2);
                        if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0])) item.ShortCommit = parts[0];
                        if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1])) item.CommitDate = parts[1];
                    }
                }
                return item;
            }
            finally
            {
                sem.Release();
            }
        });

        var items = await Task.WhenAll(tasks);
        return items
            .OrderBy(i => i.IsDisabled ? 1 : 0)
            .ThenBy(i => i.FolderName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<(bool Ok, string Message)> TogglePluginEnabledAsync(InstalledPluginItem item, string comfyRoot)
    {
        return await Task.Run(() =>
        {
            try
            {
                var customNodesDir = Path.Combine(comfyRoot, "custom_nodes");
                var disabledDir = Path.Combine(customNodesDir, ".disabled");
                Directory.CreateDirectory(disabledDir);

                var targetPath = item.IsDisabled
                    ? Path.Combine(customNodesDir, item.FolderName)
                    : Path.Combine(disabledDir, item.FolderName);

                if (Directory.Exists(targetPath))
                    return (false, $"目标目录已存在：{targetPath}");

                Directory.Move(item.FullPath, targetPath);
                item.FullPath = targetPath;
                item.IsDisabled = !item.IsDisabled;
                item.StatusKind = item.IsDisabled ? PluginStatusKind.Disabled : (item.IsGitRepo ? PluginStatusKind.Unknown : PluginStatusKind.NotGit);
                item.StatusText = item.IsDisabled ? "已禁用" : (item.IsGitRepo ? "已启用" : "非 Git 仓库");
                return (true, item.IsDisabled ? $"已禁用 {item.FolderName}（重启 ComfyUI 后生效）" : $"已启用 {item.FolderName}（重启 ComfyUI 后生效）");
            }
            catch (Exception ex)
            {
                return (false, $"操作失败：{ex.Message}");
            }
        });
    }

    public async Task<(bool Ok, string Message)> InstallRequirementsAsync(
        InstalledPluginItem item,
        string pythonExe,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        var reqPath = Path.Combine(item.FullPath, "requirements.txt");
        if (!File.Exists(reqPath))
            return (false, $"{item.FolderName} 没有 requirements.txt");
        if (string.IsNullOrWhiteSpace(pythonExe) || !File.Exists(pythonExe))
            return (false, "未配置有效的 Python 路径");

        onLog($"[Pip] 正在安装 {item.FolderName} 的依赖...", false);
        var code = await RunStreamingAsync(pythonExe, $"-m pip install -r \"{reqPath}\"", item.FullPath, onLog, ct);
        return code == 0 ? (true, $"已安装 {item.FolderName} 依赖") : (false, $"依赖安装失败 (退出码 {code})");
    }

    public async Task<(bool Ok, string Message)> UninstallPluginAsync(InstalledPluginItem item, Action<string, bool> onLog)
    {
        return await Task.Run(() =>
        {
            try
            {
                onLog($"[卸载] 正在移除目录：{item.FullPath}", false);
                ForceDeleteDirectory(item.FullPath);
                onLog($"[卸载] 已完成移除 {item.FolderName}", false);
                return (true, $"已卸载 {item.FolderName}");
            }
            catch (Exception ex)
            {
                onLog($"[卸载] 失败：{ex.Message}", true);
                return (false, $"卸载失败：{ex.Message}");
            }
        });
    }

    public async Task<(List<MarketPluginItem> Items, string SourceNote)> LoadMarketPluginsAsync(
        BackendLaunchConfig cfg,
        IEnumerable<InstalledPluginItem> installed,
        bool forceOnline,
        CancellationToken ct)
    {
        string? listJson = null;
        string? nodeMapJson = null;
        string sourceNote = "本地 ComfyUI-Manager 缓存";

        var localListPath = string.IsNullOrWhiteSpace(cfg.ComfyRootPath)
            ? ""
            : Path.Combine(cfg.ComfyRootPath, "custom_nodes", "ComfyUI-Manager", "custom-node-list.json");
        var localNodeMapPath = string.IsNullOrWhiteSpace(cfg.ComfyRootPath)
            ? ""
            : Path.Combine(cfg.ComfyRootPath, "custom_nodes", "ComfyUI-Manager", "extension-node-map.json");

        if (!forceOnline && File.Exists(localListPath))
        {
            listJson = await File.ReadAllTextAsync(localListPath, ct);
            if (File.Exists(localNodeMapPath))
                nodeMapJson = await File.ReadAllTextAsync(localNodeMapPath, ct);
        }

        if (listJson == null)
        {
            try
            {
                var listUrl = RewriteRawGithubUrl(OnlineCustomNodeListUrl, cfg);
                listJson = await Http.GetStringAsync(listUrl, ct);
                sourceNote = "GitHub 官方市场（在线拉取）";
                try
                {
                    var mapUrl = RewriteRawGithubUrl(OnlineExtensionNodeMapUrl, cfg);
                    nodeMapJson = await Http.GetStringAsync(mapUrl, ct);
                }
                catch { }
            }
            catch
            {
                if (File.Exists(localListPath))
                {
                    listJson = await File.ReadAllTextAsync(localListPath, ct);
                    if (File.Exists(localNodeMapPath))
                        nodeMapJson = await File.ReadAllTextAsync(localNodeMapPath, ct);
                    sourceNote = "在线拉取失败，已回退本地缓存";
                }
                else
                {
                    throw;
                }
            }
        }

        // Parse extension-node-map for node-name search
        var repoToNodes = ParseNodeMapByRepo(nodeMapJson);

        // Build lookup sets of installed plugins
        var installedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var inst in installed)
        {
            installedFolders.Add(inst.FolderName);
            var norm = NormalizeRepoKey(inst.RepoUrl);
            if (!string.IsNullOrEmpty(norm)) installedUrls.Add(norm);
        }

        var items = new List<MarketPluginItem>();
        using var doc = JsonDocument.Parse(listJson);
        if (doc.RootElement.TryGetProperty("custom_nodes", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                var title = GetStr(el, "title");
                var author = GetStr(el, "author");
                var desc = GetStr(el, "description");
                var reference = GetStr(el, "reference");
                var installType = GetStr(el, "install_type");
                var cloneUrl = "";

                if (el.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in files.EnumerateArray())
                    {
                        var fStr = f.GetString();
                        if (!string.IsNullOrWhiteSpace(fStr))
                        {
                            cloneUrl = fStr.Trim();
                            break;
                        }
                    }
                }
                if (string.IsNullOrEmpty(cloneUrl)) cloneUrl = reference;

                var repoKey = NormalizeRepoKey(cloneUrl);
                var folderGuess = GuessFolderNameFromUrl(cloneUrl);
                var isInst = (!string.IsNullOrEmpty(repoKey) && installedUrls.Contains(repoKey)) ||
                             (!string.IsNullOrEmpty(folderGuess) && installedFolders.Contains(folderGuess));

                repoToNodes.TryGetValue(repoKey, out var nodeNames);

                items.Add(new MarketPluginItem
                {
                    Title = string.IsNullOrWhiteSpace(title) ? folderGuess : title,
                    Author = author,
                    Description = desc,
                    ReferenceUrl = reference,
                    CloneUrl = cloneUrl,
                    InstallType = installType,
                    IsInstalled = isInst,
                    NodeNames = nodeNames ?? new List<string>()
                });
            }
        }

        return (items, sourceNote);
    }

    public async Task<(bool Ok, string Message)> InstallPluginFromUrlAsync(
        BackendLaunchConfig cfg,
        string rawGitUrl,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        if (!IsGitReady) return (false, "未检测到 Git");
        var cleanUrl = (rawGitUrl ?? "").Trim();
        if (string.IsNullOrEmpty(cleanUrl)) return (false, "仓库链接为空");

        var customNodesDir = Path.Combine(cfg.ComfyRootPath.Trim(), "custom_nodes");
        if (!Directory.Exists(customNodesDir))
            return (false, $"未找到 custom_nodes 目录：{customNodesDir}");

        var folderName = GuessFolderNameFromUrl(cleanUrl);
        if (string.IsNullOrEmpty(folderName))
            return (false, "无法从链接解析插件目录名");

        var targetDir = Path.Combine(customNodesDir, folderName);
        if (Directory.Exists(targetDir))
            return (false, $"目录已存在：{folderName}");

        var effectiveUrl = cfg.RewriteGitUrl(cleanUrl);
        onLog($"[安装] 正在克隆 {folderName} ({effectiveUrl})...", false);

        var cloneCode = await RunStreamingAsync(
            GitExecutable!,
            $"clone --recursive \"{effectiveUrl}\" \"{targetDir}\"",
            customNodesDir,
            onLog,
            ct);

        if (cloneCode != 0)
        {
            if (Directory.Exists(targetDir))
            {
                try { ForceDeleteDirectory(targetDir); } catch { }
            }
            return (false, $"git clone 失败 (退出码 {cloneCode})");
        }

        // If mirror was used, reset origin remote back to clean official URL so future git commands remain clean
        if (!string.Equals(effectiveUrl, cleanUrl, StringComparison.OrdinalIgnoreCase))
        {
            await RunCaptureAsync(GitExecutable!, $"remote set-url origin \"{cleanUrl}\"", targetDir, ct);
        }

        var pythonExe = cfg.ResolvePythonExecutable();
        var reqPath = Path.Combine(targetDir, "requirements.txt");
        if (cfg.AutoInstallRequirements && File.Exists(reqPath) && !string.IsNullOrWhiteSpace(pythonExe) && File.Exists(pythonExe))
        {
            onLog($"[Pip] 正在安装 {folderName} 的依赖 requirements.txt ...", false);
            var pipCode = await RunStreamingAsync(pythonExe, $"-m pip install -r \"{reqPath}\"", targetDir, onLog, ct);
            if (pipCode != 0)
                return (true, $"{folderName} 已克隆，但依赖安装有报错（重启 ComfyUI 前请检查日志）");
        }

        onLog($"[安装] {folderName} 安装完成！重启 ComfyUI 后生效。", false);
        return (true, $"已安装 {folderName}（重启 ComfyUI 生效）");
    }

    public LocalLoraManagerStatus CheckLocalLoraManagerStatus(string? comfyRoot)
    {
        var root = (comfyRoot ?? "").Trim();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(Path.Combine(root, "custom_nodes")))
            return LocalLoraManagerStatus.NotConfigured;

        var customNodes = Path.Combine(root, "custom_nodes");
        var candidates = new[]
        {
            Path.Combine(customNodes, "comfyui-lora-manager"),
            Path.Combine(customNodes, "ComfyUI-Lora-Manager")
        };

        var existing = candidates.FirstOrDefault(Directory.Exists);
        if (existing == null)
            return LocalLoraManagerStatus.NotInstalled;

        var moddedMarker = Path.Combine(existing, "py", "utils", "trigger_word_profiles.py");
        return File.Exists(moddedMarker)
            ? LocalLoraManagerStatus.ModdedInstalled
            : LocalLoraManagerStatus.OfficialInstalled;
    }

    public async Task<(bool Ok, string Message)> InstallOrUpgradeModdedLoraManagerAsync(
        BackendLaunchConfig cfg,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        if (!IsGitReady)
            await DetectGitAsync(cfg.ComfyRootPath);
        if (!IsGitReady)
            return (false, "未检测到 Git，请先安装 Git for Windows");

        var root = (cfg.ComfyRootPath ?? "").Trim();
        var customNodesDir = string.IsNullOrEmpty(root) ? "" : Path.Combine(root, "custom_nodes");
        if (string.IsNullOrEmpty(customNodesDir) || !Directory.Exists(customNodesDir))
            return (false, "未配置有效的本地 ComfyUI 目录（请先在【后端 → 启动参数】中设置 ComfyUI 根目录）");

        var targetDir = Path.Combine(customNodesDir, ModdedLoraManagerFolderName);
        var altDir = Path.Combine(customNodesDir, "ComfyUI-Lora-Manager");
        string? existingDir = Directory.Exists(targetDir) ? targetDir : (Directory.Exists(altDir) ? altDir : null);
        string? backupDir = null;

        // Safely back up existing installation (official or older modded)
        if (existingDir != null)
        {
            var backupRoot = Path.Combine(root, "custom_nodes_backup");
            Directory.CreateDirectory(backupRoot);
            backupDir = Path.Combine(backupRoot, $"comfyui-lora-manager_backup_{DateTime.Now:yyyyMMdd_HHmmss}");
            onLog($"[备份] 检测到本地已有 LoRA Manager，正在备份至：{backupDir}", false);
            try
            {
                Directory.Move(existingDir, backupDir);
                onLog("[备份] 原目录备份完成。", false);
            }
            catch (Exception ex)
            {
                onLog($"[备份] 移动原目录失败（可能 ComfyUI 正在占用文件，请先停止后端）：{ex.Message}", true);
                return (false, $"备份原目录失败，请先停止本地 ComfyUI 后重试：{ex.Message}");
            }
        }

        var effectiveUrl = cfg.RewriteGitUrl(ModdedLoraManagerRepoUrl);
        onLog($"[安装] 正在克隆魔改版 LoRA Manager ({effectiveUrl})...", false);
        var cloneCode = await RunStreamingAsync(
            GitExecutable!,
            $"clone --depth 1 \"{effectiveUrl}\" \"{targetDir}\"",
            customNodesDir,
            onLog,
            ct);

        if (cloneCode != 0)
        {
            if (Directory.Exists(targetDir))
            {
                try { ForceDeleteDirectory(targetDir); } catch { }
            }
            // Roll back backup if clone failed
            if (backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(targetDir))
            {
                try
                {
                    Directory.Move(backupDir, existingDir!);
                    onLog("[回滚] 克隆失败，已自动恢复原 LoRA Manager 目录。", true);
                }
                catch { }
            }
            return (false, $"克隆失败 (退出码 {cloneCode})，可尝试切换 GitHub 加速镜像后重试");
        }

        // Normalize origin remote back to clean official GitHub URL
        if (!string.Equals(effectiveUrl, ModdedLoraManagerRepoUrl, StringComparison.OrdinalIgnoreCase))
        {
            await RunCaptureAsync(GitExecutable!, $"remote set-url origin \"{ModdedLoraManagerRepoUrl}.git\"", targetDir, ct);
        }

        // Restore user's settings.json, trigger_word_profiles.json, and trigger_previews from backup if present
        if (backupDir != null && Directory.Exists(backupDir))
        {
            try
            {
                var oldSettings = Path.Combine(backupDir, "settings.json");
                if (File.Exists(oldSettings))
                {
                    File.Copy(oldSettings, Path.Combine(targetDir, "settings.json"), overwrite: true);
                    onLog("[迁移] 已保留原 settings.json 配置。", false);
                }
                var oldProfiles = Path.Combine(backupDir, "data", "trigger_word_profiles.json");
                if (File.Exists(oldProfiles))
                {
                    Directory.CreateDirectory(Path.Combine(targetDir, "data"));
                    File.Copy(oldProfiles, Path.Combine(targetDir, "data", "trigger_word_profiles.json"), overwrite: true);
                    onLog("[迁移] 已保留原有触发词分类与预设数据。", false);
                }
                var oldPreviews = Path.Combine(backupDir, "data", "trigger_previews");
                if (Directory.Exists(oldPreviews))
                {
                    var newPreviews = Path.Combine(targetDir, "data", "trigger_previews");
                    Directory.CreateDirectory(newPreviews);
                    foreach (var f in Directory.GetFiles(oldPreviews))
                        File.Copy(f, Path.Combine(newPreviews, Path.GetFileName(f)), overwrite: true);
                    onLog("[迁移] 已保留原有触发词预览图。", false);
                }
            }
            catch (Exception ex)
            {
                onLog($"[迁移] 提示：部分旧配置复制跳过：{ex.Message}", false);
            }
        }

        var pythonExe = cfg.ResolvePythonExecutable();
        var reqPath = Path.Combine(targetDir, "requirements.txt");
        if (cfg.AutoInstallRequirements && File.Exists(reqPath) && !string.IsNullOrWhiteSpace(pythonExe) && File.Exists(pythonExe))
        {
            onLog("[Pip] 正在安装 requirements.txt 依赖...", false);
            var pipCode = await RunStreamingAsync(pythonExe, $"-m pip install -r \"{reqPath}\"", targetDir, onLog, ct);
            if (pipCode != 0)
            {
                onLog($"[Pip] 依赖安装返回非零退出码 ({pipCode})，请检查日志。", true);
                return (true, "魔改版已安装，但部分依赖安装有警告（重启 ComfyUI 后验证）");
            }
        }

        onLog("[完成] 魔改版 LoRA Manager 安装成功！重启 ComfyUI 后端即可使用。", false);
        return (true, "魔改版 LoRA Manager 安装完成！请重启 ComfyUI 生效");
    }

    public async Task<(List<WorkflowMissingPluginItem> Missing, int TotalNodeTypes, bool UsedLiveObjectInfo)> AnalyzeWorkflowFileAsync(
        string workflowJsonPath,
        BackendLaunchConfig cfg,
        IEnumerable<InstalledPluginItem> installed,
        IEnumerable<MarketPluginItem> marketItems,
        CancellationToken ct)
    {
        var jsonText = await File.ReadAllTextAsync(workflowJsonPath, ct);
        var usedTypes = ExtractWorkflowNodeTypes(jsonText);

        // 1. Check live /object_info if local ComfyUI is reachable
        HashSet<string>? liveRegisteredNodes = null;
        bool usedLive = false;
        try
        {
            var port = LocalBackendService.ExtractPortFromArgs(cfg.LaunchArgs, cfg.Port);
            using var quickHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var resp = await quickHttp.GetAsync($"http://127.0.0.1:{port}/object_info", ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var objDoc = JsonDocument.Parse(body);
                if (objDoc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    liveRegisteredNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in objDoc.RootElement.EnumerateObject())
                        liveRegisteredNodes.Add(prop.Name);
                    usedLive = true;
                }
            }
        }
        catch { }

        // 2. Load extension-node-map.json
        string? nodeMapJson = null;
        var localMap = string.IsNullOrWhiteSpace(cfg.ComfyRootPath)
            ? ""
            : Path.Combine(cfg.ComfyRootPath, "custom_nodes", "ComfyUI-Manager", "extension-node-map.json");
        if (File.Exists(localMap))
        {
            nodeMapJson = await File.ReadAllTextAsync(localMap, ct);
        }
        else
        {
            try
            {
                nodeMapJson = await Http.GetStringAsync(RewriteRawGithubUrl(OnlineExtensionNodeMapUrl, cfg), ct);
            }
            catch { }
        }

        var nodeToRepo = new Dictionary<string, (string RepoUrl, string TitleAux)>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(nodeMapJson))
        {
            using var mapDoc = JsonDocument.Parse(nodeMapJson);
            if (mapDoc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in mapDoc.RootElement.EnumerateObject())
                {
                    var repoUrl = prop.Name;
                    if (prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() == 0) continue;
                    var nodeArr = prop.Value[0];
                    var auxTitle = "";
                    if (prop.Value.GetArrayLength() > 1 && prop.Value[1].ValueKind == JsonValueKind.Object)
                    {
                        auxTitle = GetStr(prop.Value[1], "title_aux");
                    }
                    if (nodeArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var n in nodeArr.EnumerateArray())
                        {
                            var nodeType = n.GetString();
                            if (!string.IsNullOrWhiteSpace(nodeType) && !nodeToRepo.ContainsKey(nodeType))
                                nodeToRepo[nodeType] = (repoUrl, auxTitle);
                        }
                    }
                }
            }
        }

        var installedRepoKeys = new HashSet<string>(
            installed.Select(i => NormalizeRepoKey(i.RepoUrl)).Where(k => !string.IsNullOrEmpty(k)),
            StringComparer.OrdinalIgnoreCase);
        var installedFolders = new HashSet<string>(
            installed.Select(i => i.FolderName),
            StringComparer.OrdinalIgnoreCase);

        var marketByRepo = marketItems
            .Where(m => !string.IsNullOrWhiteSpace(m.CloneUrl))
            .GroupBy(m => NormalizeRepoKey(m.CloneUrl), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var grouped = new Dictionary<string, WorkflowMissingPluginItem>(StringComparer.OrdinalIgnoreCase);
        var unknownNodes = new List<string>();

        foreach (var nodeType in usedTypes)
        {
            if (BuiltinUiPseudoNodes.Contains(nodeType)) continue;
            if (liveRegisteredNodes != null && liveRegisteredNodes.Contains(nodeType)) continue;

            if (nodeToRepo.TryGetValue(nodeType, out var hit))
            {
                var repoKey = NormalizeRepoKey(hit.RepoUrl);
                var folder = GuessFolderNameFromUrl(hit.RepoUrl);
                bool alreadyInstalled = installedRepoKeys.Contains(repoKey) || installedFolders.Contains(folder);

                // If live object_info was not available, skip repos we know are installed
                if (!usedLive && alreadyInstalled) continue;

                if (!grouped.TryGetValue(repoKey, out var entry))
                {
                    marketByRepo.TryGetValue(repoKey, out var mItem);
                    entry = new WorkflowMissingPluginItem
                    {
                        Title = mItem?.Title ?? (!string.IsNullOrWhiteSpace(hit.TitleAux) ? hit.TitleAux : folder),
                        Author = mItem?.Author ?? "",
                        CloneUrl = mItem?.CloneUrl ?? hit.RepoUrl,
                        IsInstalled = alreadyInstalled,
                        IsSelected = !alreadyInstalled
                    };
                    grouped[repoKey] = entry;
                }
                if (!entry.MissingNodes.Contains(nodeType))
                    entry.MissingNodes.Add(nodeType);
            }
            else if (usedLive)
            {
                unknownNodes.Add(nodeType);
            }
        }

        var result = grouped.Values
            .OrderBy(x => x.IsInstalled ? 1 : 0)
            .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (unknownNodes.Count > 0)
        {
            result.Add(new WorkflowMissingPluginItem
            {
                Title = "未在官方节点库匹配的缺失节点",
                Author = "-",
                CloneUrl = "",
                MissingNodes = unknownNodes,
                IsUnknown = true,
                IsSelected = false
            });
        }

        return (result, usedTypes.Count, usedLive);
    }

    private static HashSet<string> ExtractWorkflowNodeTypes(string json)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        void ExtractFromNodesArray(JsonElement arr)
        {
            if (arr.ValueKind != JsonValueKind.Array) return;
            foreach (var node in arr.EnumerateArray())
            {
                if (node.ValueKind == JsonValueKind.Object &&
                    node.TryGetProperty("type", out var t) &&
                    t.ValueKind == JsonValueKind.String)
                {
                    var s = t.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim());
                }
            }
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("nodes", out var nodesArr))
            {
                ExtractFromNodesArray(nodesArr);
            }
            if (root.TryGetProperty("definitions", out var defs) &&
                defs.ValueKind == JsonValueKind.Object &&
                defs.TryGetProperty("subgraphs", out var subgraphs) &&
                subgraphs.ValueKind == JsonValueKind.Array)
            {
                foreach (var sg in subgraphs.EnumerateArray())
                {
                    if (sg.ValueKind == JsonValueKind.Object && sg.TryGetProperty("nodes", out var sgNodes))
                        ExtractFromNodesArray(sgNodes);
                }
            }
            // API workflow format: { "1": { "class_type": "..." } }
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object &&
                    prop.Value.TryGetProperty("class_type", out var ctEl) &&
                    ctEl.ValueKind == JsonValueKind.String)
                {
                    var s = ctEl.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim());
                }
            }
        }
        return set;
    }

    private static Dictionary<string, List<string>> ParseNodeMapByRepo(string? nodeMapJson)
    {
        var dict = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(nodeMapJson)) return dict;
        try
        {
            using var doc = JsonDocument.Parse(nodeMapJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return dict;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var key = NormalizeRepoKey(prop.Name);
                if (string.IsNullOrEmpty(key)) continue;
                if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() > 0 && prop.Value[0].ValueKind == JsonValueKind.Array)
                {
                    var nodes = new List<string>();
                    foreach (var n in prop.Value[0].EnumerateArray())
                    {
                        var s = n.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) nodes.Add(s);
                    }
                    if (!dict.ContainsKey(key)) dict[key] = nodes;
                }
            }
        }
        catch { }
        return dict;
    }

    private static string RewriteRawGithubUrl(string url, BackendLaunchConfig cfg)
    {
        return cfg.GitMirror switch
        {
            GitMirrorMode.GhProxy => "https://gh-proxy.com/" + url,
            GitMirrorMode.GhFast => "https://ghfast.top/" + url,
            GitMirrorMode.Custom when !string.IsNullOrWhiteSpace(cfg.CustomGitMirrorPrefix) =>
                cfg.CustomGitMirrorPrefix.Trim().TrimEnd('/') + "/" + url,
            _ => url
        };
    }

    public static string NormalizeRepoKey(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var s = url.Trim().TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        var m = Regex.Match(s, @"github\.com/([^/]+/[^/]+)$", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
        return s.ToLowerInvariant();
    }

    public static string GuessFolderNameFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var s = url.Trim().TrimEnd('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var idx = s.LastIndexOf('/');
        var name = idx >= 0 ? s[(idx + 1)..] : s;
        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');
        return name.Trim();
    }

    private static bool HasGitDir(string dir) =>
        Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"));

    private static string GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";

    private static void ForceDeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        var dir = new DirectoryInfo(path) { Attributes = FileAttributes.Normal };
        foreach (var info in dir.GetFileSystemInfos("*", SearchOption.AllDirectories))
        {
            info.Attributes = FileAttributes.Normal;
        }
        dir.Delete(true);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCaptureAsync(
        string fileName,
        string arguments,
        string workDir,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = Directory.Exists(workDir) ? workDir : Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var proc = Process.Start(psi);
            if (proc == null) return (-1, "", "Process failed to start");

            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            return (proc.ExitCode, await outTask, await errTask);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    private static async Task<int> RunStreamingAsync(
        string fileName,
        string arguments,
        string workDir,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = Directory.Exists(workDir) ? workDir : Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) onLog(e.Data, false); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) onLog(e.Data, false); }; // git writes progress to stderr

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
}
