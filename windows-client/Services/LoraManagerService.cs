using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public class LoraManagerService
{
    private readonly ComfyApiService _comfyApi;

    public LoraManagerService(ComfyApiService comfyApi)
    {
        _comfyApi = comfyApi;
    }

    public async Task<LoraPageResult> FetchModelsPageAsync(
        ServerProfile profile,
        LoraCategory category,
        int page = 1,
        int pageSize = 48,
        LoraSortOption sortBy = LoraSortOption.DateDesc,
        string? folder = null,
        string search = "",
        string? baseModel = null,
        bool favoritesOnly = false,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 18);

        var qs = new List<string>
        {
            $"page={page}",
            $"page_size={pageSize}"
        };

        string url;
        if (category == LoraCategory.Recipes)
        {
            var recipeSort = sortBy switch
            {
                LoraSortOption.NameAsc => "name:asc",
                LoraSortOption.NameDesc => "name:desc",
                _ => "date"
            };
            qs.Add($"sort_by={Uri.EscapeDataString(recipeSort)}");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                qs.Add($"folder={Uri.EscapeDataString(folder)}");
                qs.Add("recursive=true");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                qs.Add($"search={Uri.EscapeDataString(search.Trim())}");
                qs.Add("search_title=true");
                qs.Add("search_tags=true");
                qs.Add("search_lora_name=true");
                qs.Add("search_prompt=true");
            }
            if (!string.IsNullOrWhiteSpace(baseModel))
            {
                qs.Add($"base_models={Uri.EscapeDataString(baseModel)}");
            }
            if (favoritesOnly)
            {
                qs.Add("favorite=true");
            }
            url = $"{baseUrl}/api/lm/recipes?{string.Join("&", qs)}";
        }
        else
        {
            qs.Add($"sort_by={Uri.EscapeDataString(sortBy.ApiValue())}");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                qs.Add($"folder={Uri.EscapeDataString(folder)}");
                qs.Add("recursive=true");
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                qs.Add($"search={Uri.EscapeDataString(search.Trim())}");
                qs.Add("search_filename=true");
                qs.Add("search_modelname=true");
                qs.Add("search_tags=true");
                qs.Add("search_trigger_words=true");
            }
            if (!string.IsNullOrWhiteSpace(baseModel))
            {
                qs.Add($"base_model={Uri.EscapeDataString(baseModel)}");
            }
            if (favoritesOnly)
            {
                qs.Add("favorites_only=true");
            }
            url = $"{baseUrl}/api/lm/{category.ApiPrefix()}/list?{string.Join("&", qs)}";
        }

        using var resp = await client.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            throw new InvalidOperationException(code == 404
                ? "未找到 ComfyUI-Lora-Manager API，请确认服务端已安装最新插件"
                : $"加载列表失败 (HTTP {code})");
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var items = new List<LoraModelItem>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            int idx = 0;
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Object)
                {
                    items.Add(category == LoraCategory.Recipes
                        ? ParseRecipeItem(baseUrl, el, idx++)
                        : ParseModelItem(baseUrl, category, el, idx++));
                }
            }
        }

        var total = (int)ComfyApiService.GetLong(root, "total");
        if (total == 0) total = items.Count;
        var curPage = (int)ComfyApiService.GetLong(root, "page");
        if (curPage == 0) curPage = page;
        var totalPages = (int)ComfyApiService.GetLong(root, "total_pages");
        if (totalPages == 0) totalPages = 1;

        return new LoraPageResult
        {
            Items = items,
            Total = total,
            Page = curPage,
            TotalPages = totalPages,
            HasMore = curPage < totalPages
        };
    }

    public async Task<List<LoraModelItem>> FetchAllLorasByRawSortAsync(
        ServerProfile profile,
        string? folder,
        bool recursive,
        string sortByApiValue,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 25);
        var all = new List<LoraModelItem>();
        int page = 1;
        const int pageSize = 100;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var qs = new List<string>
            {
                $"page={page}",
                $"page_size={pageSize}",
                $"sort_by={Uri.EscapeDataString(string.IsNullOrWhiteSpace(sortByApiValue) ? "name:asc" : sortByApiValue)}"
            };
            if (!string.IsNullOrWhiteSpace(folder))
            {
                qs.Add($"folder={Uri.EscapeDataString(folder)}");
                qs.Add($"recursive={(recursive ? "true" : "false")}");
            }
            else if (!recursive)
            {
                // Root folder only (empty folder path)
                qs.Add("folder=");
                qs.Add("recursive=false");
            }

            var url = $"{baseUrl}/api/lm/loras/list?{string.Join("&", qs)}";
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"读取 LoRA 列表失败 (HTTP {(int)resp.StatusCode})");
            }

            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            int countThisPage = 0;
            if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Object)
                    {
                        all.Add(ParseModelItem(baseUrl, LoraCategory.Loras, el, all.Count));
                        countThisPage++;
                    }
                }
            }

            var totalPages = (int)ComfyApiService.GetLong(root, "total_pages");
            if (totalPages <= 0) totalPages = 1;
            if (page >= totalPages || countThisPage == 0) break;
            page++;
        }

        return all;
    }

    public async Task<List<LoraModelItem>> FetchLorasForAutoBatchAsync(
        ServerProfile profile,
        string? selectedFolder,
        AutoBatchTraversalMode traversalMode,
        AutoBatchSortOption sortBy,
        List<FolderTreeNode> folderRoots,
        CancellationToken ct = default)
    {
        var sortApi = sortBy.ApiValue();
        var cleanFolder = (selectedFolder ?? "").Replace('\\', '/').Trim('/');

        if (traversalMode == AutoBatchTraversalMode.CurrentFolderOnly)
        {
            return await FetchAllLorasByRawSortAsync(profile, cleanFolder, recursive: false, sortApi, ct);
        }

        if (traversalMode == AutoBatchTraversalMode.FlatRecursive)
        {
            return await FetchAllLorasByRawSortAsync(profile, string.IsNullOrEmpty(cleanFolder) ? null : cleanFolder, recursive: true, sortApi, ct);
        }

        // HierarchicalByFolder: strictly follow LoRA Manager's folder tree DFS order,
        // and inside each folder strictly apply LoRA Manager's server-side sort_by!
        var orderedFolders = new List<string>();
        if (string.IsNullOrEmpty(cleanFolder))
        {
            // Root uncategorized files first, then DFS every folder node in tree order
            orderedFolders.Add("");
            void WalkAll(FolderTreeNode node)
            {
                orderedFolders.Add(node.FullPath);
                foreach (var child in node.Children) WalkAll(child);
            }
            foreach (var r in folderRoots) WalkAll(r);
        }
        else
        {
            FolderTreeNode? FindNode(List<FolderTreeNode> nodes)
            {
                foreach (var n in nodes)
                {
                    if (string.Equals(n.FullPath, cleanFolder, StringComparison.OrdinalIgnoreCase))
                        return n;
                    var sub = FindNode(n.Children);
                    if (sub != null) return sub;
                }
                return null;
            }

            var startNode = FindNode(folderRoots);
            if (startNode != null)
            {
                void WalkSub(FolderTreeNode node)
                {
                    orderedFolders.Add(node.FullPath);
                    foreach (var child in node.Children) WalkSub(child);
                }
                WalkSub(startNode);
            }
            else
            {
                orderedFolders.Add(cleanFolder);
            }
        }

        var result = new List<LoraModelItem>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folderPath in orderedFolders)
        {
            ct.ThrowIfCancellationRequested();
            var items = await FetchAllLorasByRawSortAsync(profile, folderPath, recursive: false, sortApi, ct);
            foreach (var item in items)
            {
                var key = !string.IsNullOrWhiteSpace(item.FilePath) ? item.FilePath : item.Id;
                if (seenIds.Add(key))
                    result.Add(item);
            }
        }
        return result;
    }

    public async Task<List<string>> FetchFoldersAsync(ServerProfile profile, LoraCategory category, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);
        using var resp = await client.GetAsync($"{baseUrl}/api/lm/{category.ApiPrefix()}/folders?include_empty=true", ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var result = new List<string>();
        if (doc.RootElement.TryGetProperty("folders", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String)
                {
                    var s = el.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) result.Add(s);
                }
            }
        }
        return result.Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<BaseModelFilterOption>> FetchBaseModelsAsync(ServerProfile profile, LoraCategory category, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);
        using var resp = await client.GetAsync($"{baseUrl}/api/lm/{category.ApiPrefix()}/base-models?limit=40", ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var result = new List<BaseModelFilterOption>();
        if (doc.RootElement.TryGetProperty("base_models", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String)
                {
                    var name = el.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) result.Add(new BaseModelFilterOption { Name = name });
                }
                else if (el.ValueKind == JsonValueKind.Object)
                {
                    var name = ComfyApiService.GetString(el, "name") ?? ComfyApiService.GetString(el, "base_model");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        result.Add(new BaseModelFilterOption
                        {
                            Name = name,
                            Count = (int)ComfyApiService.GetLong(el, "count")
                        });
                    }
                }
            }
        }
        return result;
    }

    public async Task TriggerScanAsync(ServerProfile profile, LoraCategory category, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 30);
        using var resp = await client.GetAsync($"{baseUrl}/api/lm/{category.ApiPrefix()}/scan", ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"刷新扫描失败 HTTP {(int)resp.StatusCode}");
    }

    public async Task<string> UploadTriggerWordPreviewBytesAsync(
        ServerProfile profile,
        byte[] imageBytes,
        string filename,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 30);
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(imageBytes);
        var safeName = string.IsNullOrWhiteSpace(filename) ? "preview.png" : filename;
        content.Add(fileContent, "file", safeName);

        using var resp = await client.PostAsync($"{baseUrl}/api/lm/loras/trigger-word-preview", content, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"上传预览图失败 (HTTP {(int)resp.StatusCode})");

        using var doc = JsonDocument.Parse(body);
        var ok = doc.RootElement.TryGetProperty("success", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        var previewUrl = ComfyApiService.GetString(doc.RootElement, "preview_url") ?? "";
        if (!ok || string.IsNullOrWhiteSpace(previewUrl))
            throw new InvalidOperationException(ComfyApiService.GetString(doc.RootElement, "error") ?? "上传预览图失败");

        return previewUrl;
    }

    public async Task<(TriggerWordProfile Profile, List<string> GlobalCategories)> FetchTriggerWordProfileAsync(
        ServerProfile profile,
        string filePath,
        string fileName = "",
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 15);
        var url = $"{baseUrl}/api/lm/loras/trigger-word-profile?file_path={Uri.EscapeDataString(filePath ?? "")}&file_name={Uri.EscapeDataString(fileName ?? "")}";
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var twProfile = root.TryGetProperty("profile", out var pEl) && pEl.ValueKind == JsonValueKind.Object
            ? ParseTriggerWordProfile(pEl)
            : new TriggerWordProfile();

        var cats = new List<string>();
        if (root.TryGetProperty("global_categories", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cArr.EnumerateArray())
            {
                if (c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))
                    cats.Add(c.GetString()!);
            }
        }
        return (twProfile, cats);
    }

    public async Task<TriggerWordProfile> SaveTriggerWordProfileAsync(
        ServerProfile profile,
        string filePath,
        TriggerWordProfile twProfile,
        List<string>? globalCategories = null,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 15);

        var itemsDict = new Dictionary<string, object>();
        foreach (var kv in twProfile.Items)
        {
            var d = new Dictionary<string, object>
            {
                ["category"] = kv.Value.Category ?? "",
                ["code"] = kv.Value.Code ?? "",
                ["color"] = kv.Value.Color ?? ""
            };
            if (!string.IsNullOrWhiteSpace(kv.Value.Note)) d["note"] = kv.Value.Note;
            if (!string.IsNullOrWhiteSpace(kv.Value.PreviewUrl)) d["preview_url"] = kv.Value.PreviewUrl;
            itemsDict[kv.Key] = d;
        }

        var presetsList = twProfile.Presets.Select(p =>
        {
            var d = new Dictionary<string, object>
            {
                ["id"] = string.IsNullOrWhiteSpace(p.Id) ? $"preset_{Guid.NewGuid():N}"[..16] : p.Id,
                ["name"] = p.Name,
                ["words"] = p.Words
            };
            if (!string.IsNullOrWhiteSpace(p.PreviewUrl)) d["preview_url"] = p.PreviewUrl;
            if (!string.IsNullOrWhiteSpace(p.Note)) d["note"] = p.Note;
            return d;
        }).ToList();

        var payloadObj = new Dictionary<string, object>
        {
            ["file_path"] = filePath,
            ["items"] = itemsDict,
            ["presets"] = presetsList
        };
        if (globalCategories != null && globalCategories.Count > 0)
            payloadObj["global_categories"] = globalCategories;

        var payload = JsonSerializer.Serialize(payloadObj);
        using var resp = await client.PostAsync(
            $"{baseUrl}/api/lm/loras/trigger-word-profile",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"保存触发词预设失败 (HTTP {(int)resp.StatusCode})");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("profile", out var pEl) && pEl.ValueKind == JsonValueKind.Object)
            return ParseTriggerWordProfile(pEl);
        return twProfile;
    }

    public async Task ToggleFavoriteAsync(ServerProfile profile, LoraModelItem item, bool newFavorite, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);
        if (item.Category == LoraCategory.Recipes)
        {
            var payload = JsonSerializer.Serialize(new { favorite = newFavorite });
            using var resp = await client.PutAsync(
                $"{baseUrl}/api/lm/recipe/{Uri.EscapeDataString(item.Id)}/update",
                new StringContent(payload, Encoding.UTF8, "application/json"), ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"更新配方收藏失败 HTTP {(int)resp.StatusCode}");
            return;
        }
        var modelPayload = JsonSerializer.Serialize(new { file_path = item.FilePath, favorite = newFavorite });
        using var modelResp = await client.PostAsync(
            $"{baseUrl}/api/lm/{item.Category.ApiPrefix()}/save-metadata",
            new StringContent(modelPayload, Encoding.UTF8, "application/json"), ct);
        if (!modelResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"更新收藏失败 HTTP {(int)modelResp.StatusCode}");
    }

    public async Task<string> FetchRecipeSyntaxAsync(ServerProfile profile, LoraModelItem recipe, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);
        try
        {
            using var resp = await client.GetAsync($"{baseUrl}/api/lm/recipe/{Uri.EscapeDataString(recipe.Id)}/syntax", ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var syn = ComfyApiService.GetString(doc.RootElement, "syntax");
                if (!string.IsNullOrWhiteSpace(syn)) return syn.Trim();
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(recipe.RecipeSyntax))
            return recipe.RecipeSyntax.Trim();
        throw new InvalidOperationException("该配方未包含可发送的 LoRA 语法");
    }

    public async Task<List<WorkflowTargetNode>> FetchWorkflowRegistryAsync(ServerProfile profile, CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 10);
        using var resp = await client.GetAsync($"{baseUrl}/api/lm/get-registry", ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"无法获取工作流节点注册表 (HTTP {(int)resp.StatusCode})");

        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var ok = root.TryGetProperty("success", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        if (!ok)
        {
            var err = ComfyApiService.GetString(root, "error") ?? "";
            var friendly = err switch
            {
                "Empty Registry" => "当前工作流未检测到支持接收的节点（请先在工作台打开包含 Lora Loader / Lora Stacker 等节点的工作流）",
                "Standalone Mode Active" => "ComfyUI 正处于独立模式，无法直接通信",
                _ => string.IsNullOrWhiteSpace(err) ? "工作流尚未就绪" : err
            };
            throw new InvalidOperationException(friendly);
        }

        var targets = new List<WorkflowTargetNode>();
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("nodes", out var nodesObj) && nodesObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var kv in nodesObj.EnumerateObject())
            {
                var node = kv.Value;
                if (node.ValueKind != JsonValueKind.Object) continue;
                var excluded = node.TryGetProperty("exclude_send", out var exEl) && exEl.ValueKind == JsonValueKind.True;
                var mode = (int)ComfyApiService.GetLong(node, "mode");
                if (excluded || mode != 0) continue;

                bool supportsLora = false;
                bool hasTextWidget = false;
                var widgetNames = new List<string>();

                if (node.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object)
                {
                    supportsLora = caps.TryGetProperty("supports_lora", out var sl) && sl.ValueKind == JsonValueKind.True;
                    hasTextWidget = caps.TryGetProperty("has_text_widget", out var ht) && ht.ValueKind == JsonValueKind.True;
                    if (caps.TryGetProperty("widget_names", out var wn) && wn.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var w in wn.EnumerateArray())
                            if (w.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(w.GetString()))
                                widgetNames.Add(w.GetString()!);
                    }
                }
                if (!supportsLora && ComfyApiService.GetLong(node, "type") > 0) supportsLora = true;
                if (widgetNames.Count == 0 && node.TryGetProperty("widget_names", out var wn2) && wn2.ValueKind == JsonValueKind.Array)
                {
                    foreach (var w in wn2.EnumerateArray())
                        if (w.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(w.GetString()))
                            widgetNames.Add(w.GetString()!);
                }

                var nodeIdRaw = ComfyApiService.GetPrimitiveAsString(node, "id")
                    ?? ComfyApiService.GetPrimitiveAsString(node, "node_id")
                    ?? (kv.Name.Contains(':') ? kv.Name[(kv.Name.IndexOf(':') + 1)..] : kv.Name);
                long? nodeIdNum = long.TryParse(nodeIdRaw, out var parsedNum) ? parsedNum : null;
                var graphId = ComfyApiService.GetString(node, "graph_id");
                var comfyClass = ComfyApiService.GetString(node, "comfy_class")
                    ?? ComfyApiService.GetString(node, "type_name") ?? "";
                var title = ComfyApiService.GetString(node, "title")
                    ?? (string.IsNullOrWhiteSpace(comfyClass) ? $"节点 #{nodeIdRaw}" : comfyClass);

                targets.Add(new WorkflowTargetNode
                {
                    RegistryKey = kv.Name,
                    NodeIdRaw = nodeIdRaw,
                    NodeIdNumeric = nodeIdNum,
                    GraphId = graphId,
                    Title = title,
                    ComfyClass = comfyClass,
                    SupportsLora = supportsLora,
                    HasTextWidget = hasTextWidget,
                    WidgetNames = widgetNames
                });
            }
        }
        return targets;
    }

    public async Task SendLoraToWorkflowAsync(
        ServerProfile profile,
        string loraSyntax,
        bool replaceMode,
        List<WorkflowTargetNode> targetNodes,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);

        var bodyDict = new Dictionary<string, object>
        {
            ["lora_code"] = loraSyntax,
            ["mode"] = replaceMode ? "replace" : "append"
        };
        if (targetNodes.Count > 0)
            bodyDict["node_ids"] = BuildNodeRefs(targetNodes);

        var payload = JsonSerializer.Serialize(bodyDict);
        using var resp = await client.PostAsync(
            $"{baseUrl}/api/lm/update-lora-code",
            new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        var respBody = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"发送失败 HTTP {(int)resp.StatusCode}");

        if (!IsSuccessJson(respBody))
            throw new InvalidOperationException("工作流未接收该 LoRA，请先在工作台打开工作流");
    }

    public async Task SendTextToWorkflowAsync(
        ServerProfile profile,
        string text,
        List<WorkflowTargetNode> targetNodes,
        bool replaceMode = false,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);
        var payload = JsonSerializer.Serialize(new
        {
            action = "inject_text",
            value = text,
            mode = replaceMode ? "replace" : "append",
            node_ids = BuildNodeRefs(targetNodes)
        });
        using var resp = await client.PostAsync(
            $"{baseUrl}/api/lm/update-node-widget",
            new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        var respBody = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"发送失败 HTTP {(int)resp.StatusCode}");
        if (!IsSuccessJson(respBody))
            throw new InvalidOperationException("写入提示词节点失败");
    }

    public async Task SendCheckpointToWorkflowAsync(
        ServerProfile profile,
        LoraModelItem item,
        List<WorkflowTargetNode> targetNodes,
        string widgetName,
        CancellationToken ct = default)
    {
        var baseUrl = ConfigStore.NormalizeUrl(profile.BaseUrl);
        using var client = _comfyApi.CreateHttpClient(profile, 12);
        var relPath = await ResolveRelativePathAsync(client, baseUrl, item, ct);
        var payload = JsonSerializer.Serialize(new
        {
            widget_name = widgetName,
            value = relPath,
            node_ids = BuildNodeRefs(targetNodes)
        });
        using var resp = await client.PostAsync(
            $"{baseUrl}/api/lm/update-node-widget",
            new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        var respBody = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"发送失败 HTTP {(int)resp.StatusCode}");
        if (!IsSuccessJson(respBody))
            throw new InvalidOperationException("切换模型节点失败");
    }

    private static async Task<string> ResolveRelativePathAsync(HttpClient client, string baseUrl, LoraModelItem item, CancellationToken ct)
    {
        var leaf = item.FilePath.Split('/', '\\').LastOrDefault() ?? item.FileName;
        var searchTerm = Regex.Replace(leaf, @"\.(safetensors|ckpt|pt|bin)$", "", RegexOptions.IgnoreCase);
        try
        {
            var url = $"{baseUrl}/api/lm/{item.Category.ApiPrefix()}/relative-paths?search={Uri.EscapeDataString(searchTerm)}&limit=10";
            using var resp = await client.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("relative_paths", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var list = arr.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => e.GetString()!)
                        .ToList();
                    var exact = list.FirstOrDefault(s => s.EndsWith(leaf, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrEmpty(exact)) return exact;
                    if (list.Count > 0) return list[0];
                }
            }
        }
        catch { }
        return !string.IsNullOrWhiteSpace(item.Folder) ? $"{item.Folder}/{leaf}" : leaf;
    }

    private static List<Dictionary<string, object>> BuildNodeRefs(List<WorkflowTargetNode> nodes)
    {
        return nodes.Select(n =>
        {
            var d = new Dictionary<string, object>
            {
                ["node_id"] = n.NodeIdNumeric.HasValue ? (object)n.NodeIdNumeric.Value : n.NodeIdRaw
            };
            if (!string.IsNullOrWhiteSpace(n.GraphId)) d["graph_id"] = n.GraphId!;
            return d;
        }).ToList();
    }

    private static bool IsSuccessJson(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("success", out var s))
                return s.ValueKind != JsonValueKind.False;
        }
        catch { }
        return true;
    }

    private static LoraModelItem ParseRecipeItem(string baseUrl, JsonElement obj, int idx)
    {
        var id = ComfyApiService.GetString(obj, "id") ?? $"recipe_{idx}";
        var title = ComfyApiService.GetString(obj, "title");
        if (string.IsNullOrWhiteSpace(title)) title = $"Recipe #{idx + 1}";
        var filePath = ComfyApiService.GetString(obj, "file_path") ?? "";
        var folder = ComfyApiService.GetString(obj, "folder") ?? "";
        var baseModel = ComfyApiService.GetString(obj, "base_model") ?? "";
        var lorasStack = ComfyApiService.GetString(obj, "loras_stack") ?? "";

        var rawPreview = ComfyApiService.GetString(obj, "file_url") ?? ComfyApiService.GetString(obj, "preview_url") ?? "";
        string previewUrl = "";
        if (!string.IsNullOrWhiteSpace(rawPreview))
        {
            if (rawPreview.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawPreview.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                previewUrl = rawPreview;
            else if (rawPreview.StartsWith('/'))
                previewUrl = baseUrl + rawPreview;
            else
                previewUrl = $"{baseUrl}/{rawPreview}";
        }

        var tags = new List<string>();
        if (obj.TryGetProperty("tags", out var tagsArr) && tagsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tagsArr.EnumerateArray())
                if (t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()))
                    tags.Add(t.GetString()!);
        }

        var loraLines = new List<string>();
        int loraCount = 0;
        if (obj.TryGetProperty("loras", out var lorasArr) && lorasArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in lorasArr.EnumerateArray())
            {
                if (l.ValueKind != JsonValueKind.Object) continue;
                loraCount++;
                var ln = ComfyApiService.GetString(l, "modelName");
                if (string.IsNullOrWhiteSpace(ln)) ln = ComfyApiService.GetString(l, "file_name") ?? "LoRA";
                var strVal = l.TryGetProperty("strength", out var sEl) && sEl.TryGetDouble(out var d) ? d : 1.0;
                loraLines.Add($"• {ln} (×{strVal:0.##})");
            }
        }

        var prompts = new List<string>();
        var noteParts = new List<string>();
        if (obj.TryGetProperty("checkpoint", out var ckptEl) && ckptEl.ValueKind == JsonValueKind.Object)
        {
            var ckptName = ComfyApiService.GetString(ckptEl, "name") ?? ComfyApiService.GetString(ckptEl, "file_name");
            if (!string.IsNullOrWhiteSpace(ckptName)) noteParts.Add($"基础模型：{ckptName}");
        }
        if (obj.TryGetProperty("gen_params", out var gpEl) && gpEl.ValueKind == JsonValueKind.Object)
        {
            var prompt = ComfyApiService.GetString(gpEl, "prompt");
            if (!string.IsNullOrWhiteSpace(prompt)) prompts.Add(prompt.Trim());

            var paramSummary = new List<string>();
            var sampler = ComfyApiService.GetString(gpEl, "sampler");
            var steps = ComfyApiService.GetPrimitiveAsString(gpEl, "steps");
            var cfg = ComfyApiService.GetPrimitiveAsString(gpEl, "cfg_scale");
            var size = ComfyApiService.GetString(gpEl, "size");
            var seed = ComfyApiService.GetPrimitiveAsString(gpEl, "seed");
            if (!string.IsNullOrWhiteSpace(sampler)) paramSummary.Add($"采样器: {sampler}");
            if (!string.IsNullOrWhiteSpace(steps)) paramSummary.Add($"步数: {steps}");
            if (!string.IsNullOrWhiteSpace(cfg)) paramSummary.Add($"CFG: {cfg}");
            if (!string.IsNullOrWhiteSpace(size)) paramSummary.Add($"尺寸: {size}");
            if (!string.IsNullOrWhiteSpace(seed)) paramSummary.Add($"种子: {seed}");
            if (paramSummary.Count > 0) noteParts.Add(string.Join("  |  ", paramSummary));

            var neg = ComfyApiService.GetString(gpEl, "negative_prompt");
            if (!string.IsNullOrWhiteSpace(neg)) noteParts.Add($"反向提示词：{neg.Trim()}");
        }
        if (loraLines.Count > 0)
            noteParts.Add("包含 LoRA：\n" + string.Join("\n", loraLines));

        bool fav = obj.TryGetProperty("favorite", out var favEl) && favEl.ValueKind == JsonValueKind.True;

        return new LoraModelItem
        {
            Id = id,
            ModelName = title,
            FileName = title,
            FilePath = filePath,
            Folder = folder,
            PreviewUrl = previewUrl,
            BaseModel = baseModel,
            SubType = loraCount > 0 ? $"{loraCount} LoRAs" : "Recipe",
            Favorite = fav,
            TrainedWords = prompts,
            Tags = tags,
            Notes = string.Join("\n\n", noteParts),
            RecipeSyntax = lorasStack,
            RecipeLoraCount = loraCount,
            Category = LoraCategory.Recipes
        };
    }

    private static LoraModelItem ParseModelItem(string baseUrl, LoraCategory category, JsonElement obj, int idx)
    {
        var fileName = ComfyApiService.GetString(obj, "file_name") ?? "";
        var modelName = ComfyApiService.GetString(obj, "model_name");
        if (string.IsNullOrWhiteSpace(modelName)) modelName = fileName;
        var filePath = ComfyApiService.GetString(obj, "file_path") ?? "";
        var folder = ComfyApiService.GetString(obj, "folder") ?? "";
        var rawPreview = ComfyApiService.GetString(obj, "preview_url") ?? "";
        string previewUrl = "";
        if (!string.IsNullOrWhiteSpace(rawPreview))
        {
            if (rawPreview.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawPreview.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                previewUrl = rawPreview;
            else if (rawPreview.StartsWith('/'))
                previewUrl = baseUrl + rawPreview;
            else
                previewUrl = $"{baseUrl}/{rawPreview}";
        }

        var tags = new List<string>();
        if (obj.TryGetProperty("tags", out var tagsArr) && tagsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tagsArr.EnumerateArray())
                if (t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()))
                    tags.Add(t.GetString()!);
        }

        float defaultStrength = 1.0f;
        float? defaultClipStrength = null;
        var usageTipsRaw = ComfyApiService.GetString(obj, "usage_tips") ?? "";
        if (usageTipsRaw.StartsWith('{'))
        {
            try
            {
                using var tipsDoc = JsonDocument.Parse(usageTipsRaw);
                var tips = tipsDoc.RootElement;
                var sStr = ComfyApiService.GetPrimitiveAsString(tips, "strength");
                if (float.TryParse(sStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var sv))
                    defaultStrength = sv;
                var cStr = ComfyApiService.GetPrimitiveAsString(tips, "clip_strength")
                    ?? ComfyApiService.GetPrimitiveAsString(tips, "clipStrength");
                if (float.TryParse(cStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var cv))
                    defaultClipStrength = cv;
            }
            catch { }
        }

        var trainedWords = new List<string>();
        if (obj.TryGetProperty("civitai", out var civ) && civ.ValueKind == JsonValueKind.Object &&
            civ.TryGetProperty("trainedWords", out var tw) && tw.ValueKind == JsonValueKind.Array)
        {
            foreach (var w in tw.EnumerateArray())
            {
                var raw = w.ValueKind == JsonValueKind.String ? w.GetString()?.Trim() : null;
                if (!string.IsNullOrWhiteSpace(raw) && !trainedWords.Contains(raw))
                    trainedWords.Add(raw);
            }
        }

        TriggerWordProfile? twProfile = null;
        if (obj.TryGetProperty("trigger_word_profile", out var twpEl) && twpEl.ValueKind == JsonValueKind.Object)
        {
            twProfile = ParseTriggerWordProfile(twpEl);
        }

        return new LoraModelItem
        {
            Id = !string.IsNullOrWhiteSpace(filePath) ? filePath : $"{category.ApiPrefix()}_{fileName}_{idx}",
            ModelName = modelName,
            FileName = fileName,
            FilePath = filePath,
            Folder = folder,
            PreviewUrl = previewUrl,
            BaseModel = ComfyApiService.GetString(obj, "base_model") ?? "",
            SubType = ComfyApiService.GetString(obj, "sub_type") ?? "",
            Favorite = obj.TryGetProperty("favorite", out var fav) && fav.ValueKind == JsonValueKind.True,
            UsageCount = (int)ComfyApiService.GetLong(obj, "usage_count"),
            FileSizeBytes = ComfyApiService.GetLong(obj, "file_size"),
            DefaultStrength = defaultStrength,
            DefaultClipStrength = defaultClipStrength,
            TrainedWords = trainedWords,
            Tags = tags,
            Notes = ComfyApiService.GetString(obj, "notes") ?? "",
            Category = category,
            TriggerWordProfile = twProfile
        };
    }

    private static TriggerWordProfile ParseTriggerWordProfile(JsonElement el)
    {
        var profile = new TriggerWordProfile();
        if (el.TryGetProperty("items", out var itemsObj) && itemsObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in itemsObj.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var cat = ComfyApiService.GetString(prop.Value, "category") ?? "";
                var code = ComfyApiService.GetString(prop.Value, "code") ?? "";
                var color = ComfyApiService.GetString(prop.Value, "color") ?? "";
                var note = ComfyApiService.GetString(prop.Value, "note") ?? "";
                var previewUrl = ComfyApiService.GetString(prop.Value, "preview_url") ?? "";
                if (!string.IsNullOrWhiteSpace(cat) || !string.IsNullOrWhiteSpace(code) ||
                    !string.IsNullOrWhiteSpace(note) || !string.IsNullOrWhiteSpace(previewUrl))
                {
                    profile.Items[prop.Name] = new TriggerWordItemMeta
                    {
                        Category = cat.Trim(),
                        Code = code.Trim(),
                        Color = color.Trim(),
                        Note = note.Trim(),
                        PreviewUrl = previewUrl.Trim()
                    };
                }
            }
        }
        if (el.TryGetProperty("presets", out var presetsArr) && presetsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in presetsArr.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                var id = ComfyApiService.GetString(p, "id") ?? Guid.NewGuid().ToString("N")[..8];
                var name = ComfyApiService.GetString(p, "name") ?? "";
                var previewUrl = ComfyApiService.GetString(p, "preview_url") ?? "";
                var note = ComfyApiService.GetString(p, "note") ?? "";
                var words = new List<string>();
                if (p.TryGetProperty("words", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var w in wArr.EnumerateArray())
                    {
                        if (w.ValueKind == JsonValueKind.String)
                        {
                            var ws = w.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(ws)) words.Add(ws);
                        }
                    }
                }
                if (words.Count > 0)
                {
                    profile.Presets.Add(new TriggerWordPreset
                    {
                        Id = id,
                        Name = string.IsNullOrWhiteSpace(name) ? $"预设 {profile.Presets.Count + 1}" : name,
                        Words = words,
                        PreviewUrl = previewUrl.Trim(),
                        Note = note.Trim()
                    });
                }
            }
        }
        return profile;
    }
}
