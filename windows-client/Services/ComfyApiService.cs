using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public class ComfyApiService
{
    public HttpClient CreateHttpClient(ServerProfile? profile, int timeoutSeconds = 18)
    {
        var handler = new HttpClientHandler();
        if (profile?.TrustSelfSignedSsl == true)
        {
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        }
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };
        if (profile != null)
        {
            foreach (var kv in profile.BuildAuthHeaders())
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation(kv.Key, kv.Value);
            }
        }
        return client;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(ServerProfile profile, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        if (string.IsNullOrWhiteSpace(baseUrl))
            return new ConnectionTestResult { Success = false, ErrorMessage = "请输入 ComfyUI 服务器地址" };

        using var client = CreateHttpClient(profile, 8);
        var sw = Stopwatch.StartNew();
        try
        {
            using var resp = await client.GetAsync($"{baseUrl}/system_stats", ct);
            sw.Stop();
            var latency = Math.Max(1, sw.ElapsedMilliseconds);
            if (!resp.IsSuccessStatusCode)
            {
                var code = (int)resp.StatusCode;
                return new ConnectionTestResult
                {
                    Success = false,
                    LatencyMs = latency,
                    ErrorMessage = code is 401 or 403
                        ? $"认证失败 (HTTP {code})，请检查账号密码或请求头"
                        : code == 404
                            ? "目标地址响应 404，请确认填写的是 ComfyUI 根地址"
                            : $"服务器返回异常状态码 HTTP {code}"
                };
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            string? gpuName = null;
            double? vramGb = null;
            string? comfyVersion = null;

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("system", out var sys) && sys.ValueKind == JsonValueKind.Object)
                {
                    comfyVersion = GetString(sys, "comfyui_version");
                }
                if (root.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array && devices.GetArrayLength() > 0)
                {
                    var d0 = devices[0];
                    var rawName = GetString(d0, "name");
                    if (!string.IsNullOrEmpty(rawName))
                    {
                        var colonIdx = rawName.IndexOf(':');
                        gpuName = colonIdx >= 0 ? rawName[(colonIdx + 1)..].Trim() : rawName.Trim();
                    }
                    var vram = GetLong(d0, "vram_total");
                    if (vram > 0) vramGb = vram / (1024.0 * 1024.0 * 1024.0);
                }
            }
            catch { }

            bool loraOk = false;
            try
            {
                using var loraResp = await client.GetAsync($"{baseUrl}/loras", ct);
                loraOk = loraResp.IsSuccessStatusCode;
            }
            catch { }

            return new ConnectionTestResult
            {
                Success = true,
                LatencyMs = latency,
                GpuName = gpuName,
                VramTotalGb = vramGb,
                ComfyVersion = comfyVersion,
                LoraManagerAvailable = loraOk
            };
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult
            {
                Success = false,
                ErrorMessage = FriendlyError(ex)
            };
        }
    }

    public async Task<List<WorkflowEntry>> FetchWorkflowsAsync(ServerProfile profile, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = CreateHttpClient(profile, 12);
        var urls = new[]
        {
            $"{baseUrl}/api/userdata?dir=workflows&recurse=true&full_info=true",
            $"{baseUrl}/api/userdata?dir=workflows&recurse=true",
            $"{baseUrl}/userdata?dir=workflows&recurse=true"
        };

        Exception? lastErr = null;
        foreach (var url in urls)
        {
            try
            {
                using var resp = await client.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    lastErr = new InvalidOperationException($"HTTP {(int)resp.StatusCode}");
                    continue;
                }
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                return ParseWorkflowEntries(doc.RootElement);
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }
        throw lastErr ?? new InvalidOperationException("无法获取工作流列表");
    }

    public async Task<string> FetchWorkflowJsonAsync(ServerProfile profile, string workflowPath, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = CreateHttpClient(profile, 15);
        var normalized = workflowPath.StartsWith("workflows/", StringComparison.OrdinalIgnoreCase)
            ? workflowPath
            : $"workflows/{workflowPath}";
        var encoded = Uri.EscapeDataString(normalized);

        foreach (var url in new[] { $"{baseUrl}/api/userdata/{encoded}", $"{baseUrl}/userdata/{encoded}" })
        {
            try
            {
                using var resp = await client.GetAsync(url, ct);
                if (resp.IsSuccessStatusCode)
                {
                    var content = await resp.Content.ReadAsStringAsync(ct);
                    if (!string.IsNullOrWhiteSpace(content)) return content;
                }
            }
            catch { }
        }
        throw new InvalidOperationException("加载工作流内容失败");
    }

    public async Task<List<GalleryItem>> FetchHistoryAsync(ServerProfile profile, int maxItems = 80, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = CreateHttpClient(profile, 15);
        using var resp = await client.GetAsync($"{baseUrl}/history?max_items={maxItems}", ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"获取历史记录失败 (HTTP {(int)resp.StatusCode})");

        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var items = new List<GalleryItem>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return items;

        var entries = doc.RootElement.EnumerateObject().Reverse().ToList();
        foreach (var prop in entries)
        {
            var promptId = prop.Name;
            var entryObj = prop.Value;
            if (entryObj.ValueKind != JsonValueKind.Object) continue;
            if (!entryObj.TryGetProperty("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Object) continue;

            entryObj.TryGetProperty("prompt", out var promptEl);
            var meta = ExtractPromptMetadata(promptEl);

            foreach (var nodeOutProp in outputs.EnumerateObject())
            {
                var nodeId = nodeOutProp.Name;
                var nodeOut = nodeOutProp.Value;
                if (nodeOut.ValueKind != JsonValueKind.Object) continue;

                foreach (var listKey in new[] { "images", "gifs" })
                {
                    if (!nodeOut.TryGetProperty(listKey, out var mediaArr) || mediaArr.ValueKind != JsonValueKind.Array)
                        continue;

                    int idx = 0;
                    foreach (var imgEl in mediaArr.EnumerateArray())
                    {
                        idx++;
                        if (imgEl.ValueKind != JsonValueKind.Object) continue;
                        var filename = GetString(imgEl, "filename");
                        if (string.IsNullOrEmpty(filename)) continue;
                        var subfolder = GetString(imgEl, "subfolder") ?? "";
                        var type = GetString(imgEl, "type") ?? "output";
                        if (string.Equals(type, "temp", StringComparison.OrdinalIgnoreCase)) continue;

                        var url = $"{baseUrl}/view?filename={Uri.EscapeDataString(filename)}&subfolder={Uri.EscapeDataString(subfolder)}&type={Uri.EscapeDataString(type)}";
                        items.Add(new GalleryItem
                        {
                            Id = $"{promptId}_{nodeId}_{idx}_{filename}",
                            PromptId = promptId,
                            Filename = filename,
                            Subfolder = subfolder,
                            Type = type,
                            ImageUrl = url,
                            SourceType = GallerySourceType.ComfyHistory,
                            PositivePrompt = meta.Positive,
                            NegativePrompt = meta.Negative,
                            ModelName = meta.Model,
                            LorasUsed = meta.Loras,
                            Steps = meta.Steps,
                            Cfg = meta.Cfg,
                            Sampler = meta.Sampler,
                            Seed = meta.Seed,
                            NodeCount = meta.NodeCount
                        });
                    }
                }
            }
        }
        return items;
    }

    public async Task<byte[]> DownloadBytesAsync(ServerProfile profile, string url, CancellationToken ct = default)
    {
        using var client = CreateHttpClient(profile, 25);
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<bool> InterruptAsync(ServerProfile profile)
    {
        try
        {
            var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
            using var client = CreateHttpClient(profile, 8);
            using var resp = await client.PostAsync($"{baseUrl}/interrupt", new StringContent("{}", Encoding.UTF8, "application/json"));
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<(int Running, int Pending)> GetQueueCountsAsync(ServerProfile profile, CancellationToken ct = default)
    {
        try
        {
            var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
            using var client = CreateHttpClient(profile, 6);
            using var resp = await client.GetAsync($"{baseUrl}/queue", ct);
            if (!resp.IsSuccessStatusCode) return (-1, -1);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            int running = doc.RootElement.TryGetProperty("queue_running", out var r) && r.ValueKind == JsonValueKind.Array ? r.GetArrayLength() : 0;
            int pending = doc.RootElement.TryGetProperty("queue_pending", out var p) && p.ValueKind == JsonValueKind.Array ? p.GetArrayLength() : 0;
            return (running, pending);
        }
        catch
        {
            return (-1, -1);
        }
    }

    public async Task<HashSet<string>> FetchRecentHistoryPromptIdsAsync(ServerProfile profile, int maxItems = 10, CancellationToken ct = default)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
            using var client = CreateHttpClient(profile, 8);
            using var resp = await client.GetAsync($"{baseUrl}/history?max_items={maxItems}", ct);
            if (!resp.IsSuccessStatusCode) return ids;
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                    ids.Add(prop.Name);
            }
        }
        catch { }
        return ids;
    }

    public async Task<List<(string Filename, string Subfolder, string Type)>> FetchPromptOutputImagesAsync(
        ServerProfile profile,
        string? promptId,
        HashSet<string>? ignorePromptIds = null,
        CancellationToken ct = default)
    {
        var images = new List<(string Filename, string Subfolder, string Type)>();
        try
        {
            var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
            using var client = CreateHttpClient(profile, 10);
            var url = !string.IsNullOrWhiteSpace(promptId)
                ? $"{baseUrl}/history/{Uri.EscapeDataString(promptId)}"
                : $"{baseUrl}/history?max_items=6";

            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return images;
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return images;

            var entries = doc.RootElement.EnumerateObject().ToList();
            if (entries.Count == 0) return images;

            // Pick matching promptId or newest entry not in ignorePromptIds
            JsonProperty? chosen = null;
            if (!string.IsNullOrWhiteSpace(promptId))
            {
                foreach (var e in entries)
                {
                    if (string.Equals(e.Name, promptId, StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = e;
                        break;
                    }
                }
            }
            if (chosen == null)
            {
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    if (ignorePromptIds == null || !ignorePromptIds.Contains(entries[i].Name))
                    {
                        chosen = entries[i];
                        break;
                    }
                }
            }
            if (chosen == null) return images;

            var entryObj = chosen.Value.Value;
            if (entryObj.ValueKind != JsonValueKind.Object ||
                !entryObj.TryGetProperty("outputs", out var outputs) ||
                outputs.ValueKind != JsonValueKind.Object)
                return images;

            foreach (var nodeOutProp in outputs.EnumerateObject())
            {
                var nodeOut = nodeOutProp.Value;
                if (nodeOut.ValueKind != JsonValueKind.Object) continue;
                foreach (var listKey in new[] { "images", "gifs" })
                {
                    if (!nodeOut.TryGetProperty(listKey, out var mediaArr) || mediaArr.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var imgEl in mediaArr.EnumerateArray())
                    {
                        if (imgEl.ValueKind != JsonValueKind.Object) continue;
                        var fn = GetString(imgEl, "filename");
                        if (string.IsNullOrWhiteSpace(fn)) continue;
                        images.Add((fn, GetString(imgEl, "subfolder") ?? "", GetString(imgEl, "type") ?? "output"));
                    }
                }
            }
        }
        catch { }
        return images;
    }

    public string BuildViewImageUrl(ServerProfile profile, string filename, string subfolder, string type)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        return $"{baseUrl}/view?filename={Uri.EscapeDataString(filename)}&subfolder={Uri.EscapeDataString(subfolder ?? "")}&type={Uri.EscapeDataString(string.IsNullOrWhiteSpace(type) ? "output" : type)}";
    }

    private static List<WorkflowEntry> ParseWorkflowEntries(JsonElement element)
    {
        var list = new List<WorkflowEntry>();
        if (element.ValueKind != JsonValueKind.Array) return list;

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var p = item.GetString() ?? "";
                if (p.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    list.Add(BuildWorkflowEntry(p));
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                var p = GetString(item, "path") ?? GetString(item, "name") ?? "";
                if (p.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(BuildWorkflowEntry(p, GetLong(item, "size"), GetLong(item, "modified")));
                }
            }
        }
        return list
            .OrderByDescending(w => w.IsNativeApp)
            .ThenByDescending(w => w.ModifiedAt)
            .ThenBy(w => w.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static WorkflowEntry BuildWorkflowEntry(string path, long size = 0, long modified = 0)
    {
        var clean = path.Replace('\\', '/');
        if (clean.StartsWith("workflows/", StringComparison.OrdinalIgnoreCase))
            clean = clean["workflows/".Length..];
        clean = clean.TrimStart('/');

        var isApp = clean.EndsWith(".app.json", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("/apps/", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("apps/", StringComparison.OrdinalIgnoreCase);

        var lastSlash = clean.LastIndexOf('/');
        var folder = lastSlash >= 0 ? clean[..lastSlash] : "";
        var fileName = lastSlash >= 0 ? clean[(lastSlash + 1)..] : clean;
        var display = fileName;
        if (display.EndsWith(".app.json", StringComparison.OrdinalIgnoreCase))
            display = display[..^".app.json".Length];
        else if (display.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            display = display[..^".json".Length];

        return new WorkflowEntry
        {
            Path = clean,
            DisplayName = display,
            Folder = folder,
            IsNativeApp = isApp,
            SizeBytes = size,
            ModifiedAt = modified
        };
    }

    private record ExtractedMeta(
        string Positive,
        string Negative,
        string Model,
        List<string> Loras,
        string Steps,
        string Cfg,
        string Sampler,
        string Seed,
        int NodeCount);

    private static ExtractedMeta ExtractPromptMetadata(JsonElement promptEl)
    {
        if (promptEl.ValueKind != JsonValueKind.Array || promptEl.GetArrayLength() < 3)
            return new("", "", "", new(), "", "", "", "", 0);

        var graph = promptEl[2];
        if (graph.ValueKind != JsonValueKind.Object)
            return new("", "", "", new(), "", "", "", "", 0);

        var prompts = new List<string>();
        var loras = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string model = "", steps = "", cfg = "", sampler = "", seed = "";
        int count = 0;

        foreach (var nodeProp in graph.EnumerateObject())
        {
            count++;
            var node = nodeProp.Value;
            if (node.ValueKind != JsonValueKind.Object) continue;
            var classType = GetString(node, "class_type") ?? "";
            if (!node.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Object) continue;

            if (string.IsNullOrEmpty(model))
            {
                var ckpt = GetPrimitiveAsString(inputs, "ckpt_name")
                    ?? GetPrimitiveAsString(inputs, "unet_name")
                    ?? GetPrimitiveAsString(inputs, "model_name");
                if (!string.IsNullOrWhiteSpace(ckpt))
                    model = ckpt.Split('/', '\\').Last();
            }

            if (classType.Contains("CLIPTextEncode", StringComparison.OrdinalIgnoreCase)
                || classType.Contains("Prompt", StringComparison.OrdinalIgnoreCase)
                || classType.Contains("Text", StringComparison.OrdinalIgnoreCase))
            {
                var txt = GetPrimitiveAsString(inputs, "text")
                    ?? GetPrimitiveAsString(inputs, "prompt")
                    ?? GetPrimitiveAsString(inputs, "string");
                if (!string.IsNullOrWhiteSpace(txt) && txt.Length > 2)
                    prompts.Add(txt.Trim());
            }

            if (classType.Contains("Lora", StringComparison.OrdinalIgnoreCase))
            {
                var single = GetPrimitiveAsString(inputs, "lora_name");
                if (!string.IsNullOrWhiteSpace(single) && single != "None")
                    loras.Add(single.Split('/', '\\').Last());

                var loraTxt = GetPrimitiveAsString(inputs, "text");
                if (!string.IsNullOrWhiteSpace(loraTxt))
                {
                    foreach (Match m in Regex.Matches(loraTxt, @"<lora:([^:>]+)"))
                        loras.Add(m.Groups[1].Value);
                }

                if (inputs.TryGetProperty("loras", out var lorasField))
                {
                    JsonElement? arr = null;
                    if (lorasField.ValueKind == JsonValueKind.Object && lorasField.TryGetProperty("__value__", out var inner) && inner.ValueKind == JsonValueKind.Array)
                        arr = inner;
                    else if (lorasField.ValueKind == JsonValueKind.Array)
                        arr = lorasField;

                    if (arr.HasValue)
                    {
                        foreach (var item in arr.Value.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            var active = GetPrimitiveAsString(item, "active") != "false";
                            var name = GetPrimitiveAsString(item, "name");
                            if (active && !string.IsNullOrWhiteSpace(name)) loras.Add(name);
                        }
                    }
                }
            }

            if (classType.Contains("Sampler", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(steps)) steps = GetPrimitiveAsString(inputs, "steps") ?? "";
                if (string.IsNullOrEmpty(cfg)) cfg = GetPrimitiveAsString(inputs, "cfg") ?? "";
                if (string.IsNullOrEmpty(sampler)) sampler = GetPrimitiveAsString(inputs, "sampler_name") ?? "";
                if (string.IsNullOrEmpty(seed)) seed = GetPrimitiveAsString(inputs, "seed") ?? GetPrimitiveAsString(inputs, "noise_seed") ?? "";
            }
        }

        return new ExtractedMeta(
            prompts.ElementAtOrDefault(0) ?? "",
            prompts.ElementAtOrDefault(1) ?? "",
            model,
            loras.ToList(),
            steps, cfg, sampler, seed, count);
    }

    public static string? GetString(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var val)) return null;
        return val.ValueKind == JsonValueKind.String ? val.GetString() : null;
    }

    public static string? GetPrimitiveAsString(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var val)) return null;
        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString(),
            JsonValueKind.Number => val.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    public static long GetLong(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var val)) return 0;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out var n)) return n;
        if (val.ValueKind == JsonValueKind.String && long.TryParse(val.GetString(), out var s)) return s;
        return 0;
    }

    public static string FriendlyError(Exception ex)
    {
        var msg = ex.InnerException?.Message ?? ex.Message;
        if (msg.Contains("actively refused", StringComparison.OrdinalIgnoreCase) || msg.Contains("Connection refused", StringComparison.OrdinalIgnoreCase))
            return "连接被拒绝：请确认 ComfyUI 已启动，且监听地址正确";
        if (ex is TaskCanceledException || msg.Contains("timeout", StringComparison.OrdinalIgnoreCase))
            return "连接超时：请检查网络连通性、端口或防火墙设置";
        if (msg.Contains("SSL", StringComparison.OrdinalIgnoreCase) || msg.Contains("certificate", StringComparison.OrdinalIgnoreCase))
            return "HTTPS 证书校验失败：如使用自签名证书，请勾选「信任自签名证书」";
        return $"连接失败：{msg}";
    }
}
