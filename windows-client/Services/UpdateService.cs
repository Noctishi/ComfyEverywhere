using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public class UpdateCheckResult
{
    public bool Success { get; set; }
    public bool HasUpdate { get; set; }
    public string CurrentVersion { get; set; } = "1.3.0";
    public string LatestVersion { get; set; } = "";
    public string ReleaseName { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string ReleasePageUrl { get; set; } = "https://github.com/Noctishi/ComfyEverywhere/releases";
    public string AssetName { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public long AssetSizeBytes { get; set; }
    public string? ErrorMessage { get; set; }

    public string AssetSizeFormatted => AssetSizeBytes <= 0 ? "" :
        AssetSizeBytes >= 1024L * 1024L ? $"{AssetSizeBytes / (1024.0 * 1024.0):F2} MB" :
        $"{Math.Max(1, AssetSizeBytes / 1024)} KB";
}

public class UpdateService
{
    public const string RepoOwner = "Noctishi";
    public const string RepoName = "ComfyEverywhere";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(15));
    private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(10));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ComfyEverywhere-Windows", GetCurrentVersionString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static string GetCurrentVersionString()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null) return "1.3.0";
        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static bool IsNewerVersion(string candidate, string current)
    {
        if (!TryParseSemVer(candidate, out var candV) || !TryParseSemVer(current, out var curV))
            return false;
        return candV > curV;
    }

    private static bool TryParseSemVer(string raw, out Version ver)
    {
        ver = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash > 0) clean = clean[..dash];
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out var major)) return false;
        if (!int.TryParse(parts[1], out var minor)) return false;
        int patch = parts.Length >= 3 && int.TryParse(parts[2], out var p) ? p : 0;
        ver = new Version(major, minor, patch);
        return true;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var curVer = GetCurrentVersionString();
        try
        {
            using var resp = await ApiHttp.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = curVer,
                    ErrorMessage = $"GitHub API 返回 HTTP {(int)resp.StatusCode}（可能触发限流或网络不可达）"
                };
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = GetStr(root, "tag_name");
            var latestVer = tag.Trim().TrimStart('v', 'V');
            var relName = GetStr(root, "name");
            var body = GetStr(root, "body");
            var htmlUrl = GetStr(root, "html_url");

            string assetName = "";
            string downloadUrl = "";
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                // Prefer Windows Setup .exe installer
                foreach (var a in assets.EnumerateArray())
                {
                    var name = GetStr(a, "name");
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) || name.Contains("Windows", StringComparison.OrdinalIgnoreCase)))
                    {
                        assetName = name;
                        downloadUrl = GetStr(a, "browser_download_url");
                        if (a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l)) assetSize = l;
                        break;
                    }
                }
                // Fallback: any .exe asset
                if (string.IsNullOrEmpty(downloadUrl))
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        var name = GetStr(a, "name");
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            assetName = name;
                            downloadUrl = GetStr(a, "browser_download_url");
                            if (a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l)) assetSize = l;
                            break;
                        }
                    }
                }
            }

            bool hasUpdate = IsNewerVersion(latestVer, curVer);
            return new UpdateCheckResult
            {
                Success = true,
                HasUpdate = hasUpdate,
                CurrentVersion = curVer,
                LatestVersion = string.IsNullOrEmpty(latestVer) ? curVer : latestVer,
                ReleaseName = string.IsNullOrEmpty(relName) ? $"ComfyEverywhere v{latestVer}" : relName,
                ReleaseNotes = string.IsNullOrWhiteSpace(body) ? "包含性能优化与新特性更新。" : body.Trim(),
                ReleasePageUrl = string.IsNullOrEmpty(htmlUrl) ? $"https://github.com/{RepoOwner}/{RepoName}/releases" : htmlUrl,
                AssetName = assetName,
                DownloadUrl = downloadUrl,
                AssetSizeBytes = assetSize
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = curVer,
                ErrorMessage = $"检测更新失败：{ex.Message}"
            };
        }
    }

    public async Task<string> DownloadInstallerAsync(
        UpdateCheckResult info,
        BackendLaunchConfig mirrorCfg,
        IProgress<(long Downloaded, long Total, double BytesPerSec)>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            throw new InvalidOperationException("该 Release 未包含 Windows 安装程序 (.exe)，请点击前往 GitHub 页面手动下载。");

        var tempDir = Path.Combine(Path.GetTempPath(), "ComfyEverywhere-Update");
        Directory.CreateDirectory(tempDir);
        var fileName = string.IsNullOrWhiteSpace(info.AssetName) ? $"ComfyEverywhere-Setup-v{info.LatestVersion}.exe" : info.AssetName;
        var outPath = Path.Combine(tempDir, fileName);

        var candidates = new System.Collections.Generic.List<string>();
        var mirrored = mirrorCfg.RewriteGitUrl(info.DownloadUrl);
        if (!string.Equals(mirrored, info.DownloadUrl, StringComparison.OrdinalIgnoreCase))
            candidates.Add(mirrored);
        candidates.Add(info.DownloadUrl);

        Exception? lastError = null;
        foreach (var url in candidates)
        {
            try
            {
                using var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? info.AssetSizeBytes;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buf = new byte[81920];
                long downloaded = 0;
                var sw = Stopwatch.StartNew();
                int read;
                while ((read = await netStream.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read), ct);
                    downloaded += read;
                    var sec = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                    progress?.Report((downloaded, total, downloaded / sec));
                }
                return outPath;
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException($"下载安装包失败：{lastError?.Message}", lastError);
    }

    public static void LaunchInstallerForOta(string installerExePath)
    {
        if (!File.Exists(installerExePath))
            throw new FileNotFoundException("找不到已下载的安装程序", installerExePath);

        // Inno Setup silent in-place upgrade flags: automatically preserves install dir, closes running app, and relaunches!
        var psi = new ProcessStartInfo
        {
            FileName = installerExePath,
            Arguments = "/SILENT /SP- /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /NORESTART",
            UseShellExecute = true
        };
        Process.Start(psi);
    }

    private static string GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
}
