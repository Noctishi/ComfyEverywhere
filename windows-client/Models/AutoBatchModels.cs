using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace ComfyEverywhere.Models;

public class TriggerWordItemMeta
{
    public string Category { get; set; } = "";
    public string Code { get; set; } = "";
    public string Color { get; set; } = "";
    public string Note { get; set; } = "";
    public string PreviewUrl { get; set; } = "";
}

public class TriggerWordPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Words { get; set; } = new();
    public string PreviewUrl { get; set; } = "";
    public string Note { get; set; } = "";
}

public class TriggerWordProfile
{
    public Dictionary<string, TriggerWordItemMeta> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<TriggerWordPreset> Presets { get; set; } = new();

    public bool HasAnyClassification => Items.Count > 0;
    public bool HasAnyPresets => Presets.Count > 0;
}

public enum AutoBatchTaskStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Skipped
}

public class AutoBatchTaskItem : INotifyPropertyChanged
{
    private bool _isEnabled = true;
    private AutoBatchTaskStatus _status = AutoBatchTaskStatus.Pending;
    private string _statusDetail = "";
    private string _comboTitle = "";

    public int Index { get; set; }
    public LoraModelItem Lora { get; set; } = new();
    public string FolderDisplay => string.IsNullOrWhiteSpace(Lora.Folder) ? "根目录" : Lora.Folder;
    public string ComboTitle
    {
        get => _comboTitle;
        set
        {
            if (_comboTitle != value)
            {
                _comboTitle = value;
                OnPropertyChanged();
            }
        }
    }
    public string RuleSource { get; set; } = "";
    public List<string> ActiveTriggerWords { get; set; } = new();
    public List<string> AllTriggerWords { get; set; } = new();
    public float EffectiveStrength { get; set; } = 1.0f;
    public float? EffectiveClipStrength { get; set; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public AutoBatchTaskStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(StatusColorHex));
            }
        }
    }

    public string StatusDetail
    {
        get => _statusDetail;
        set
        {
            if (_statusDetail != value)
            {
                _statusDetail = value;
                OnPropertyChanged();
            }
        }
    }

    public string StatusLabel => Status switch
    {
        AutoBatchTaskStatus.Pending => "待执行",
        AutoBatchTaskStatus.Running => "生成中...",
        AutoBatchTaskStatus.Completed => "已完成",
        AutoBatchTaskStatus.Failed => "失败",
        AutoBatchTaskStatus.Skipped => "已跳过",
        _ => "待执行"
    };

    public string StatusColorHex => Status switch
    {
        AutoBatchTaskStatus.Pending => "#94A3B8",
        AutoBatchTaskStatus.Running => "#38BDF8",
        AutoBatchTaskStatus.Completed => "#22C55E",
        AutoBatchTaskStatus.Failed => "#EF4444",
        AutoBatchTaskStatus.Skipped => "#64748B",
        _ => "#94A3B8"
    };

    public string TriggerPreview
    {
        get
        {
            if (ActiveTriggerWords.Count == 0) return "（无触发词）";
            var joined = string.Join(" | ", ActiveTriggerWords);
            return joined.Length > 140 ? joined[..140] + "..." : joined;
        }
    }

    public string StrengthDisplay => $"×{LoraModelItem.FormatStrength(EffectiveStrength)}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class TriggerComboRuleEngine
{
    public record GeneratedCombo(string Title, string RuleSource, List<string> ActiveWords);

    private record Entry(string Word, string Category, string Code, string MainGroup, string SubGroup);

    private static (string Main, string Sub) SplitCode(string code)
    {
        var clean = (code ?? "").Trim().Replace('_', '-').Replace('.', '-');
        if (string.IsNullOrEmpty(clean)) return ("", "");
        var parts = clean.Split('-', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 ? (parts[0], parts[1]) : (parts[0], "");
    }

    private static (int HasNum, int MainNum, int HasSub, int SubNum, string Raw) CodeSortKey(string code)
    {
        var clean = (code ?? "").Trim();
        if (string.IsNullOrEmpty(clean)) return (1, int.MaxValue, 1, int.MaxValue, "");
        var (main, sub) = SplitCode(clean);
        bool mainOk = int.TryParse(Regex.Match(main, @"\d+").Value, out int mainN);
        bool subOk = int.TryParse(Regex.Match(sub, @"\d+").Value, out int subN);
        return (
            mainOk ? 0 : 1,
            mainOk ? mainN : int.MaxValue,
            string.IsNullOrEmpty(sub) ? 0 : (subOk ? 1 : 2),
            subOk ? subN : int.MaxValue,
            clean
        );
    }

    private static bool IsBaseCategory(string cat)
    {
        if (string.IsNullOrWhiteSpace(cat)) return false;
        return cat.Contains("基础", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("人物", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("角色", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("base", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("character", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOutfitCategory(string cat)
    {
        if (string.IsNullOrWhiteSpace(cat)) return false;
        return cat.Contains("服装", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("套装", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("皮肤", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("服饰", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("outfit", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("costume", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("cloth", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAccessoryCategory(string cat)
    {
        if (string.IsNullOrWhiteSpace(cat)) return false;
        return cat.Contains("配饰", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("饰品", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("道具", StringComparison.OrdinalIgnoreCase)
            || cat.Contains("accessor", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> CollectAllWords(LoraModelItem lora)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in lora.TrainedWords)
        {
            var t = (w ?? "").Trim();
            if (!string.IsNullOrEmpty(t) && seen.Add(t)) list.Add(t);
        }
        if (lora.TriggerWordProfile != null)
        {
            foreach (var w in lora.TriggerWordProfile.Items.Keys)
            {
                var t = (w ?? "").Trim();
                if (!string.IsNullOrEmpty(t) && seen.Add(t)) list.Add(t);
            }
            foreach (var p in lora.TriggerWordProfile.Presets)
            {
                foreach (var w in p.Words)
                {
                    var t = (w ?? "").Trim();
                    if (!string.IsNullOrEmpty(t) && seen.Add(t)) list.Add(t);
                }
            }
        }
        return list;
    }

    public static List<GeneratedCombo> GenerateForLora(
        LoraModelItem lora,
        AutoBatchComboMode mode,
        bool includeMatchingAccessories,
        bool includeUnclassifiedFallback)
    {
        var profile = lora.TriggerWordProfile;
        var allWords = CollectAllWords(lora);

        // 0. BaseOnly mode: emit ONLY each LoRA's 「角色基础」 groups (ideal when pairing with custom outfit prompts in workflow)
        if (mode == AutoBatchComboMode.BaseOnly)
        {
            if (profile != null && profile.HasAnyClassification)
            {
                var baseEntries = new List<Entry>();
                foreach (var word in allWords)
                {
                    if (!profile.Items.TryGetValue(word, out var meta)) continue;
                    var cat = (meta.Category ?? "").Trim();
                    if (!IsBaseCategory(cat)) continue;
                    var code = (meta.Code ?? "").Trim();
                    var (main, sub) = SplitCode(code);
                    baseEntries.Add(new Entry(word, cat, code, main, sub));
                }

                if (baseEntries.Count > 0)
                {
                    return baseEntries
                        .GroupBy(b => b.MainGroup)
                        .OrderBy(g => CodeSortKey(g.Key))
                        .Select(bg =>
                        {
                            var baseCatName = bg.First().Category;
                            var label = string.IsNullOrEmpty(bg.Key) ? baseCatName : $"{baseCatName}{bg.Key}";
                            var words = bg.Select(b => b.Word).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                            return new GeneratedCombo($"{label}（仅基础）", "仅角色基础", words);
                        })
                        .ToList();
                }
            }

            if (!includeUnclassifiedFallback)
                return new List<GeneratedCombo>();

            return new List<GeneratedCombo>
            {
                new GeneratedCombo(
                    allWords.Count > 0 ? $"默认全部触发词 ({allWords.Count})" : "无触发词（直接生图）",
                    "未分类默认",
                    allWords)
            };
        }

        // 1. Saved Presets
        if ((mode == AutoBatchComboMode.PresetsThenRules || mode == AutoBatchComboMode.PresetsOnly)
            && profile != null && profile.HasAnyPresets)
        {
            return profile.Presets
                .Where(p => p.Words.Count > 0)
                .Select(p => new GeneratedCombo(p.Name, "已保存预设", p.Words.Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
                .ToList();
        }

        if (mode == AutoBatchComboMode.PresetsOnly)
        {
            return new List<GeneratedCombo>();
        }

        // 2. Hierarchical Numbering Rule Engine: [角色基础N + 服装N / N-1 / N-2 ...] + matching 配饰
        if (profile != null && profile.HasAnyClassification)
        {
            var entries = new List<Entry>();
            foreach (var word in allWords)
            {
                if (!profile.Items.TryGetValue(word, out var meta)) continue;
                var cat = (meta.Category ?? "").Trim();
                var code = (meta.Code ?? "").Trim();
                if (string.IsNullOrEmpty(cat) && string.IsNullOrEmpty(code)) continue;
                var (main, sub) = SplitCode(code);
                entries.Add(new Entry(word, cat, code, main, sub));
            }

            if (entries.Count > 0)
            {
                var bases = entries.Where(e => IsBaseCategory(e.Category)).ToList();
                var outfits = entries.Where(e => IsOutfitCategory(e.Category)).ToList();
                var accessories = includeMatchingAccessories
                    ? entries.Where(e => IsAccessoryCategory(e.Category)).ToList()
                    : new List<Entry>();

                var combos = BuildNumberedCombos(bases, outfits, accessories);
                if (combos.Count > 0)
                    return combos;

                // Fallback when user used custom categories that aren't named 基础/服装:
                // group by MainGroup code!
                var byGroup = entries
                    .GroupBy(e => e.MainGroup)
                    .OrderBy(g => CodeSortKey(g.Key))
                    .ToList();
                var customCombos = new List<GeneratedCombo>();
                foreach (var grp in byGroup)
                {
                    var label = string.IsNullOrEmpty(grp.Key)
                        ? string.Join(" + ", grp.Select(e => e.Category).Distinct())
                        : $"分组 {grp.Key}";
                    customCombos.Add(new GeneratedCombo(
                        label,
                        "自定义分类编号",
                        grp.Select(e => e.Word).Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
                }
                if (customCombos.Count > 0) return customCombos;
            }
        }

        // 3. Unclassified fallback
        if (!includeUnclassifiedFallback)
            return new List<GeneratedCombo>();

        return new List<GeneratedCombo>
        {
            new GeneratedCombo(
                allWords.Count > 0 ? $"默认全部触发词 ({allWords.Count})" : "无触发词（直接生图）",
                "未分类默认",
                allWords)
        };
    }

    private static List<GeneratedCombo> BuildNumberedCombos(
        List<Entry> bases,
        List<Entry> outfits,
        List<Entry> accessories)
    {
        var result = new List<GeneratedCombo>();
        if (bases.Count == 0 && outfits.Count == 0) return result;

        // Group bases by their MainGroup key (e.g. "1", "2", or "")
        var baseGroups = bases
            .GroupBy(b => b.MainGroup)
            .OrderBy(g => CodeSortKey(g.Key))
            .ToList();

        // Sort outfits naturally by full code (e.g. 1, 1-1, 1-2, 1-3, 2, 2-1, 2-2)
        var sortedOutfits = outfits
            .OrderBy(o => CodeSortKey(o.Code))
            .ToList();

        // Group outfits that share the exact same full code (if user gave 2 trigger lines the same code "1-1")
        var outfitBuckets = new List<(string Code, string MainGroup, string CategoryName, List<string> Words)>();
        foreach (var o in sortedOutfits)
        {
            var existingIdx = !string.IsNullOrEmpty(o.Code)
                ? outfitBuckets.FindIndex(b => string.Equals(b.Code, o.Code, StringComparison.OrdinalIgnoreCase))
                : -1;
            if (existingIdx >= 0)
            {
                outfitBuckets[existingIdx].Words.Add(o.Word);
            }
            else
            {
                outfitBuckets.Add((o.Code, o.MainGroup, o.Category, new List<string> { o.Word }));
            }
        }

        List<string> FindMatchingAccessories(string groupKey, string outfitCode, out string accLabel)
        {
            var matched = new List<Entry>();
            foreach (var a in accessories)
            {
                if (!string.IsNullOrEmpty(outfitCode) &&
                    string.Equals(a.Code, outfitCode, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(a);
                }
                else if (string.IsNullOrEmpty(a.SubGroup) &&
                         !string.IsNullOrEmpty(groupKey) &&
                         string.Equals(a.MainGroup, groupKey, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(a);
                }
            }
            if (matched.Count == 0)
            {
                accLabel = "";
                return new List<string>();
            }
            accLabel = " + " + string.Join("+", matched.Select(m => $"{m.Category}{m.Code}").Distinct());
            return matched.Select(m => m.Word).ToList();
        }

        var usedOutfitIndices = new HashSet<int>();
        bool singleBaseCoversAll = baseGroups.Count == 1;

        for (int bgIdx = 0; bgIdx < baseGroups.Count; bgIdx++)
        {
            var bg = baseGroups[bgIdx];
            var gKey = bg.Key;
            var baseWords = bg.Select(b => b.Word).ToList();
            var baseCatName = bg.First().Category;
            var baseLabel = $"{baseCatName}{gKey}";

            var matchedOutfitIndices = new List<int>();
            for (int oi = 0; oi < outfitBuckets.Count; oi++)
            {
                if (usedOutfitIndices.Contains(oi)) continue;
                var ob = outfitBuckets[oi];
                bool matches =
                    (!string.IsNullOrEmpty(gKey) && string.Equals(ob.MainGroup, gKey, StringComparison.OrdinalIgnoreCase))
                    || (string.IsNullOrEmpty(gKey) && string.IsNullOrEmpty(ob.MainGroup))
                    || singleBaseCoversAll;
                if (matches) matchedOutfitIndices.Add(oi);
            }

            if (matchedOutfitIndices.Count == 0)
            {
                var accWords = FindMatchingAccessories(gKey, gKey, out var accLbl);
                var words = baseWords.Concat(accWords).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                result.Add(new GeneratedCombo($"{baseLabel}{accLbl}", "编号规则", words));
            }
            else
            {
                for (int k = 0; k < matchedOutfitIndices.Count; k++)
                {
                    int oi = matchedOutfitIndices[k];
                    usedOutfitIndices.Add(oi);
                    var ob = outfitBuckets[oi];
                    var outfitLabel = string.IsNullOrEmpty(ob.Code)
                        ? $"{ob.CategoryName}#{k + 1}"
                        : $"{ob.CategoryName}{ob.Code}";
                    var accWords = FindMatchingAccessories(
                        string.IsNullOrEmpty(gKey) ? ob.MainGroup : gKey,
                        ob.Code,
                        out var accLbl);
                    var words = baseWords
                        .Concat(ob.Words)
                        .Concat(accWords)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    result.Add(new GeneratedCombo($"{baseLabel} + {outfitLabel}{accLbl}", "编号规则", words));
                }
            }
        }

        // Any remaining outfits that had no matching base group
        for (int oi = 0; oi < outfitBuckets.Count; oi++)
        {
            if (usedOutfitIndices.Contains(oi)) continue;
            var ob = outfitBuckets[oi];
            var outfitLabel = string.IsNullOrEmpty(ob.Code)
                ? $"{ob.CategoryName}#{oi + 1}"
                : $"{ob.CategoryName}{ob.Code}";
            var accWords = FindMatchingAccessories(ob.MainGroup, ob.Code, out var accLbl);
            var words = ob.Words.Concat(accWords).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            result.Add(new GeneratedCombo($"{outfitLabel}{accLbl}", "编号规则", words));
        }

        return result;
    }
}
