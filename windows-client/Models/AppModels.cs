using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;

namespace ComfyEverywhere.Models;

public enum AuthType
{
    None,
    Basic,
    Bearer
}

public enum ThemeMode
{
    Dark,
    Light,
    System
}

public enum PerformanceMode
{
    Quality,
    Balanced,
    Turbo
}

public enum ExternalBrowserMode
{
    BuiltIn,
    SystemDefault,
    Edge,
    Chrome,
    Firefox,
    Brave,
    Custom
}

public enum GallerySourceType
{
    ComfyHistory,
    LocalFolder,
    Smb,
    Ftp,
    WebDav
}

public enum AppTab
{
    Backend,
    Workspace,
    LoraManager,
    AutoBatch,
    Plugins,
    Gallery,
    Settings
}

public enum LoraCategory
{
    Loras,
    Checkpoints,
    Embeddings,
    Recipes
}

public enum LoraSortOption
{
    DateDesc,
    NameAsc,
    NameDesc,
    UsageDesc
}

public enum AutoBatchSortOption
{
    NameAsc,
    NameDesc,
    DateDesc,
    DateAsc,
    PublishedDesc,
    PublishedAsc,
    SizeDesc,
    SizeAsc,
    UsageDesc,
    UsageAsc,
    VersionsCountDesc,
    VersionsCountAsc,
    Random
}

public enum AutoBatchTraversalMode
{
    HierarchicalByFolder,
    FlatRecursive,
    CurrentFolderOnly
}

public enum AutoBatchComboMode
{
    PresetsThenRules,
    BaseOnly,
    PresetsOnly,
    RulesOnly
}

public static class EnumLabels
{
    public static string ApiPrefix(this LoraCategory cat) => cat switch
    {
        LoraCategory.Loras => "loras",
        LoraCategory.Checkpoints => "checkpoints",
        LoraCategory.Embeddings => "embeddings",
        LoraCategory.Recipes => "recipes",
        _ => "loras"
    };

    public static string DisplayLabel(this LoraCategory cat) => cat switch
    {
        LoraCategory.Loras => "LoRAs",
        LoraCategory.Checkpoints => "模型",
        LoraCategory.Embeddings => "词嵌入",
        LoraCategory.Recipes => "Recipes",
        _ => "LoRAs"
    };

    public static string ApiValue(this LoraSortOption sort) => sort switch
    {
        LoraSortOption.DateDesc => "date:desc",
        LoraSortOption.NameAsc => "name:asc",
        LoraSortOption.NameDesc => "name:desc",
        LoraSortOption.UsageDesc => "usage:desc",
        _ => "date:desc"
    };

    public static string DisplayLabel(this LoraSortOption sort) => sort switch
    {
        LoraSortOption.DateDesc => "最新添加",
        LoraSortOption.NameAsc => "名称 A-Z",
        LoraSortOption.NameDesc => "名称 Z-A",
        LoraSortOption.UsageDesc => "最常使用",
        _ => "最新添加"
    };

    public static string DisplayLabel(this PerformanceMode mode) => mode switch
    {
        PerformanceMode.Quality => "画质优先",
        PerformanceMode.Balanced => "流畅平衡",
        PerformanceMode.Turbo => "极速模式",
        _ => "流畅平衡"
    };

    public static string DisplayLabel(this ExternalBrowserMode mode) => mode switch
    {
        ExternalBrowserMode.BuiltIn => "内置浏览器（ComfyEverywhere 窗口）",
        ExternalBrowserMode.SystemDefault => "系统默认浏览器",
        ExternalBrowserMode.Edge => "Microsoft Edge",
        ExternalBrowserMode.Chrome => "Google Chrome",
        ExternalBrowserMode.Firefox => "Mozilla Firefox",
        ExternalBrowserMode.Brave => "Brave 浏览器",
        ExternalBrowserMode.Custom => "自定义浏览器 (.exe)",
        _ => "内置浏览器（ComfyEverywhere 窗口）"
    };

    public static string ApiValue(this AutoBatchSortOption sort) => sort switch
    {
        AutoBatchSortOption.NameAsc => "name:asc",
        AutoBatchSortOption.NameDesc => "name:desc",
        AutoBatchSortOption.DateDesc => "date:desc",
        AutoBatchSortOption.DateAsc => "date:asc",
        AutoBatchSortOption.PublishedDesc => "published:desc",
        AutoBatchSortOption.PublishedAsc => "published:asc",
        AutoBatchSortOption.SizeDesc => "size:desc",
        AutoBatchSortOption.SizeAsc => "size:asc",
        AutoBatchSortOption.UsageDesc => "usage:desc",
        AutoBatchSortOption.UsageAsc => "usage:asc",
        AutoBatchSortOption.VersionsCountDesc => "versions_count:desc",
        AutoBatchSortOption.VersionsCountAsc => "versions_count:asc",
        AutoBatchSortOption.Random => "random",
        _ => "name:asc"
    };

    public static string DisplayLabel(this AutoBatchSortOption sort) => sort switch
    {
        AutoBatchSortOption.NameAsc => "名称 (A-Z)",
        AutoBatchSortOption.NameDesc => "名称 (Z-A)",
        AutoBatchSortOption.DateDesc => "添加日期 (最新)",
        AutoBatchSortOption.DateAsc => "添加日期 (最旧)",
        AutoBatchSortOption.PublishedDesc => "发布日期 (最新)",
        AutoBatchSortOption.PublishedAsc => "发布日期 (最旧)",
        AutoBatchSortOption.SizeDesc => "文件大小 (最大)",
        AutoBatchSortOption.SizeAsc => "文件大小 (最小)",
        AutoBatchSortOption.UsageDesc => "使用次数 (最多)",
        AutoBatchSortOption.UsageAsc => "使用次数 (最少)",
        AutoBatchSortOption.VersionsCountDesc => "本地版本数 (从多到少)",
        AutoBatchSortOption.VersionsCountAsc => "本地版本数 (从少到多)",
        AutoBatchSortOption.Random => "随机排序",
        _ => "名称 (A-Z)"
    };
}

public class HeaderPair
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "主力电脑 ComfyUI";
    public string BaseUrl { get; set; } = "http://127.0.0.1:8188";
    public AuthType AuthType { get; set; } = AuthType.None;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string BearerToken { get; set; } = "";
    public List<HeaderPair> CustomHeaders { get; set; } = new();
    public bool TrustSelfSignedSsl { get; set; } = false;
    public long? LastLatencyMs { get; set; }
    public string? GpuName { get; set; }
    public bool LoraManagerDetected { get; set; }
    public long LastUsedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public Dictionary<string, string> BuildAuthHeaders()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (AuthType == AuthType.Basic && (!string.IsNullOrWhiteSpace(Username) || !string.IsNullOrWhiteSpace(Password)))
        {
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}"));
            map["Authorization"] = $"Basic {encoded}";
        }
        else if (AuthType == AuthType.Bearer && !string.IsNullOrWhiteSpace(BearerToken))
        {
            map["Authorization"] = $"Bearer {BearerToken.Trim()}";
        }

        foreach (var pair in CustomHeaders)
        {
            var k = (pair.Key ?? "").Trim();
            if (!string.IsNullOrEmpty(k))
            {
                map[k] = (pair.Value ?? "").Trim();
            }
        }
        return map;
    }

    public string LorasUrl(string section = "loras")
    {
        var clean = (BaseUrl ?? "").TrimEnd('/');
        var cleanSection = (section ?? "loras").Trim().TrimStart('/');
        if (string.Equals(cleanSection, "recipes", StringComparison.OrdinalIgnoreCase))
            cleanSection = "loras/recipes";
        return $"{clean}/{cleanSection}";
    }

    public ServerProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        BaseUrl = BaseUrl,
        AuthType = AuthType,
        Username = Username,
        Password = Password,
        BearerToken = BearerToken,
        CustomHeaders = CustomHeaders.Select(h => new HeaderPair { Key = h.Key, Value = h.Value }).ToList(),
        TrustSelfSignedSsl = TrustSelfSignedSsl,
        LastLatencyMs = LastLatencyMs,
        GpuName = GpuName,
        LoraManagerDetected = LoraManagerDetected,
        LastUsedAt = LastUsedAt
    };
}

public class GallerySourceConfig
{
    public GallerySourceType SourceType { get; set; } = GallerySourceType.ComfyHistory;
    public bool EnableComfyHistory { get; set; } = true;
    public bool EnableLocalFolder { get; set; } = false;
    public bool EnableSmb { get; set; } = false;
    public bool EnableFtp { get; set; } = false;
    public bool EnableWebDav { get; set; } = false;
    public string LocalFolderPath { get; set; } = "";
    public List<string> LocalFolders { get; set; } = new();
    public string SmbHost { get; set; } = "";
    public int SmbPort { get; set; } = 445;
    public string SmbShare { get; set; } = "";
    public string SmbPath { get; set; } = "";
    public string SmbUsername { get; set; } = "";
    public string SmbPassword { get; set; } = "";
    public string SmbDomain { get; set; } = "";
    public string FtpHost { get; set; } = "";
    public int FtpPort { get; set; } = 21;
    public string FtpPath { get; set; } = "/";
    public string FtpUsername { get; set; } = "anonymous";
    public string FtpPassword { get; set; } = "";
    public bool FtpPassiveMode { get; set; } = true;
    public string WebDavUrl { get; set; } = "";
    public string WebDavPath { get; set; } = "";
    public string WebDavUsername { get; set; } = "";
    public string WebDavPassword { get; set; } = "";
    public bool WebDavTrustSelfSignedSsl { get; set; } = false;

    public bool IsSourceEnabled(GallerySourceType type) => type switch
    {
        GallerySourceType.ComfyHistory => EnableComfyHistory,
        GallerySourceType.LocalFolder => EnableLocalFolder,
        GallerySourceType.Smb => EnableSmb,
        GallerySourceType.Ftp => EnableFtp,
        GallerySourceType.WebDav => EnableWebDav,
        _ => false
    };

    public List<GallerySourceType> EnabledSources()
    {
        var list = new List<GallerySourceType>();
        if (EnableComfyHistory) list.Add(GallerySourceType.ComfyHistory);
        if (EnableLocalFolder) list.Add(GallerySourceType.LocalFolder);
        if (EnableSmb) list.Add(GallerySourceType.Smb);
        if (EnableFtp) list.Add(GallerySourceType.Ftp);
        if (EnableWebDav) list.Add(GallerySourceType.WebDav);
        return list;
    }

    public GallerySourceType? ResolvedActiveSource()
    {
        if (IsSourceEnabled(SourceType)) return SourceType;
        var enabled = EnabledSources();
        return enabled.Count > 0 ? enabled[0] : null;
    }
}

public class AppSettings
{
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Dark;
    public PerformanceMode PerformanceMode { get; set; } = PerformanceMode.Balanced;
    public bool ShowFpsHud { get; set; } = false;
    public bool HideDomWidgetsOnPan { get; set; } = true;
    public bool AutoSwitchAfterLoraSend { get; set; } = false;
    public bool AppModeAutoSwitchOutput { get; set; } = true;
    public bool PreferAppModeOnLoad { get; set; } = true;
    public ExternalBrowserMode BrowserMode { get; set; } = ExternalBrowserMode.BuiltIn;
    public string CustomBrowserPath { get; set; } = "";
    public bool AutoCheckUpdates { get; set; } = true;
    public string SkippedUpdateVersion { get; set; } = "";
    public LoraSortOption LoraSortBy { get; set; } = LoraSortOption.DateDesc;
    public GallerySourceConfig GalleryConfig { get; set; } = new();
    public BackendLaunchConfig BackendConfig { get; set; } = new();
}

public class PersistedConfig
{
    public List<ServerProfile> Profiles { get; set; } = new();
    public string? ActiveProfileId { get; set; }
    public AppSettings Settings { get; set; } = new();
}

public class ConnectionTestResult
{
    public bool Success { get; set; }
    public long LatencyMs { get; set; }
    public string? GpuName { get; set; }
    public double? VramTotalGb { get; set; }
    public string? ComfyVersion { get; set; }
    public bool LoraManagerAvailable { get; set; }
    public string? ErrorMessage { get; set; }
}

public class WorkflowEntry
{
    public string Path { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Folder { get; set; } = "";
    public bool IsNativeApp { get; set; }
    public long SizeBytes { get; set; }
    public long ModifiedAt { get; set; }

    public string BadgeText => IsNativeApp ? "原生应用" : "工作流";
    public string Subtitle => string.IsNullOrWhiteSpace(Folder) ? Path : Folder;
}

public class GalleryItem
{
    public string Id { get; set; } = "";
    public string PromptId { get; set; } = "";
    public string Filename { get; set; } = "";
    public string Subfolder { get; set; } = "";
    public string Type { get; set; } = "output";
    public string ImageUrl { get; set; } = "";
    public GallerySourceType SourceType { get; set; } = GallerySourceType.ComfyHistory;
    public string RemotePath { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public long ModifiedAt { get; set; }
    public string PositivePrompt { get; set; } = "";
    public string NegativePrompt { get; set; } = "";
    public string ModelName { get; set; } = "";
    public List<string> LorasUsed { get; set; } = new();
    public string Steps { get; set; } = "";
    public string Cfg { get; set; } = "";
    public string Sampler { get; set; } = "";
    public string Seed { get; set; } = "";
    public int NodeCount { get; set; }

    public string SizeFormatted => FileSizeBytes <= 0 ? "" :
        FileSizeBytes >= 1024 * 1024 ? $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB" :
        $"{Math.Max(1, FileSizeBytes / 1024)} KB";
}

public class RemoteDirectoryEntry
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
}

public class RemoteGalleryListing
{
    public string CurrentPath { get; set; } = "";
    public List<RemoteDirectoryEntry> Folders { get; set; } = new();
    public List<GalleryItem> Images { get; set; } = new();
}

public class BaseModelFilterOption
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public string DisplayText => string.IsNullOrEmpty(Name)
        ? "全部基础模型"
        : (Count > 0 ? $"{Name} ({Count})" : Name);
}

public class LoraModelItem : INotifyPropertyChanged
{
    private bool _favorite;

    public string Id { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Folder { get; set; } = "";
    public string PreviewUrl { get; set; } = "";
    public string BaseModel { get; set; } = "";
    public string SubType { get; set; } = "";
    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (_favorite != value)
            {
                _favorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FavoriteGlyph));
            }
        }
    }
    public int UsageCount { get; set; }
    public long FileSizeBytes { get; set; }
    public float DefaultStrength { get; set; } = 1.0f;
    public float? DefaultClipStrength { get; set; }
    public List<string> TrainedWords { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string Notes { get; set; } = "";
    public string RecipeSyntax { get; set; } = "";
    public int RecipeLoraCount { get; set; }
    public LoraCategory Category { get; set; } = LoraCategory.Loras;
    public TriggerWordProfile? TriggerWordProfile { get; set; }

    [JsonIgnore]
    public string FavoriteGlyph => Favorite ? "★" : "☆";

    [JsonIgnore]
    public string StrengthBadge => Category switch
    {
        LoraCategory.Loras => $"×{FormatStrength(DefaultStrength)}",
        LoraCategory.Recipes when RecipeLoraCount > 0 => $"{RecipeLoraCount} LoRAs",
        _ => ""
    };

    [JsonIgnore]
    public string FileSizeLabel => FileSizeBytes <= 0 ? "" :
        FileSizeBytes >= 1024L * 1024L * 1024L ? $"{FileSizeBytes / (1024.0 * 1024.0 * 1024.0):F2} GB" :
        $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB";

    public string BuildLoraSyntax(float strength, float? clipStrength = null)
    {
        var cleanName = !string.IsNullOrWhiteSpace(Folder) ? $"{Folder}/{FileName}" : FileName;
        var sStr = FormatStrength(strength);
        return clipStrength.HasValue
            ? $"<lora:{cleanName}:{sStr}:{FormatStrength(clipStrength.Value)}>"
            : $"<lora:{cleanName}:{sStr}>";
    }

    public string BuildEmbeddingSyntax() => $"embedding:{FileName}";

    public static string FormatStrength(float value)
    {
        var rounded = (float)(Math.Round(value * 100.0) / 100.0);
        if (Math.Abs(rounded % 1f) < 0.0001f)
            return ((int)rounded).ToString(CultureInfo.InvariantCulture);
        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class WorkflowTargetNode
{
    public string RegistryKey { get; set; } = "";
    public string NodeIdRaw { get; set; } = "";
    public long? NodeIdNumeric { get; set; }
    public string? GraphId { get; set; }
    public string Title { get; set; } = "";
    public string ComfyClass { get; set; } = "";
    public bool SupportsLora { get; set; }
    public bool HasTextWidget { get; set; }
    public List<string> WidgetNames { get; set; } = new();

    public string DisplayLabel => $"{Title} (#{NodeIdRaw})";
}

public class LoraPageResult
{
    public List<LoraModelItem> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int TotalPages { get; set; }
    public bool HasMore { get; set; }
}

public class FolderTreeNode
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public int Depth { get; set; }
    public List<FolderTreeNode> Children { get; set; } = new();
    public bool HasChildren => Children.Count > 0;
}

public class VisibleFolderRow
{
    public FolderTreeNode Node { get; set; } = new();
    public bool IsExpanded { get; set; }
    public bool IsSelected { get; set; }
    public System.Windows.Thickness IndentMargin => new(Node.Depth * 16, 0, 0, 0);
    public string ChevronGlyph => !Node.HasChildren ? " " : (IsExpanded ? "▾" : "▸");
}

public static class FolderTreeBuilder
{
    private class MutableNode
    {
        public string Name { get; }
        public string FullPath { get; }
        public int Depth { get; }
        public Dictionary<string, MutableNode> Children { get; } = new();

        public MutableNode(string name, string fullPath, int depth)
        {
            Name = name;
            FullPath = fullPath;
            Depth = depth;
        }

        public FolderTreeNode Freeze() => new()
        {
            Name = Name,
            FullPath = FullPath,
            Depth = Depth,
            Children = Children.Values
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => c.Freeze())
                .ToList()
        };
    }

    public static List<FolderTreeNode> BuildTree(IEnumerable<string> rawPaths)
    {
        var roots = new Dictionary<string, MutableNode>();
        foreach (var raw in rawPaths)
        {
            var normalized = (raw ?? "").Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(normalized)) continue;
            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) continue;

            var currentMap = roots;
            var pathAcc = new StringBuilder();
            for (int i = 0; i < segments.Length; i++)
            {
                var seg = segments[i];
                if (i > 0) pathAcc.Append('/');
                pathAcc.Append(seg);
                var fullPath = pathAcc.ToString();
                if (!currentMap.TryGetValue(seg, out var node))
                {
                    node = new MutableNode(seg, fullPath, i);
                    currentMap[seg] = node;
                }
                currentMap = node.Children;
            }
        }
        return roots.Values
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Freeze())
            .ToList();
    }

    public static HashSet<string> CollectAllParentPaths(List<FolderTreeNode> roots)
    {
        var result = new HashSet<string>();
        void Walk(FolderTreeNode node)
        {
            if (node.HasChildren)
            {
                result.Add(node.FullPath);
                foreach (var child in node.Children) Walk(child);
            }
        }
        foreach (var r in roots) Walk(r);
        return result;
    }

    public static List<VisibleFolderRow> FlattenVisible(
        List<FolderTreeNode> roots,
        HashSet<string> expandedPaths,
        string? selectedPath,
        string searchQuery)
    {
        var query = (searchQuery ?? "").Trim();
        var outList = new List<VisibleFolderRow>();

        if (string.IsNullOrEmpty(query))
        {
            void Walk(FolderTreeNode node)
            {
                var expanded = node.HasChildren && expandedPaths.Contains(node.FullPath);
                outList.Add(new VisibleFolderRow
                {
                    Node = node,
                    IsExpanded = expanded,
                    IsSelected = string.Equals(selectedPath, node.FullPath, StringComparison.OrdinalIgnoreCase)
                });
                if (expanded)
                {
                    foreach (var c in node.Children) Walk(c);
                }
            }
            foreach (var r in roots) Walk(r);
            return outList;
        }

        bool MatchesOrHasMatch(FolderTreeNode node)
        {
            if (node.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                node.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
            return node.Children.Any(MatchesOrHasMatch);
        }

        void WalkFiltered(FolderTreeNode node)
        {
            if (!MatchesOrHasMatch(node)) return;
            var hasMatchingChild = node.Children.Any(MatchesOrHasMatch);
            outList.Add(new VisibleFolderRow
            {
                Node = node,
                IsExpanded = hasMatchingChild,
                IsSelected = string.Equals(selectedPath, node.FullPath, StringComparison.OrdinalIgnoreCase)
            });
            if (hasMatchingChild)
            {
                foreach (var c in node.Children) WalkFiltered(c);
            }
        }
        foreach (var r in roots) WalkFiltered(r);
        return outList;
    }
}
