using System.Text.Json;

namespace ComfyEverywhere.Services;

public record CacheReport(string Message, string Details = "", bool Available = false, bool Enabled = false, bool CanSync = false)
{
    public static CacheReport Parse(JsonElement message)
    {
        var state = message.GetProperty("result");
        if (state.TryGetProperty("error", out var error))
            return new(error.GetString()?.Contains("403") == true
                ? "仅支持本机单用户模式，请确认当前服务器配置。"
                : "插件未完成操作，请检查服务状态后重试。");
        if (state.GetProperty("plugin").GetString() != "CE-FastStart") return new("插件响应无效");
        bool enabled = state.GetProperty("enabled").GetBoolean();
        bool ready = state.GetProperty("ready").GetBoolean();
        var reason = state.GetProperty("reason").GetString();
        if (!state.TryGetProperty("persistent", out var persistent) || !persistent.GetBoolean())
            return new("当前后端仍在运行旧插件，请升级并重启 ComfyUI。");
        int Count(string key) => state.TryGetProperty(key, out var value) && value.TryGetInt32(out var number) ? number : 0;
        string Groups(string key) => string.Join("、", state.GetProperty(key).EnumerateArray().Take(4).Select(g => g.GetString() switch {
            "loras" => "LoRA", "input" => "输入文件", "checkpoints" => "Checkpoint",
            "code" => "插件或核心代码", "vae" => "VAE", _ => g.GetString()
        }));
        var source = state.GetProperty("source").GetString();
        var label = source switch { "disk" => "已从磁盘恢复", "incremental" => "增量同步完成", _ => "缓存就绪" };
        var bypass = state.GetProperty("bypass").GetBoolean();
        string title = !enabled ? "已暂停，将直接读取 ComfyUI" :
            bypass ? "当前请求带有 Cookie，节点缓存已绕过" :
            ready ? $"{label}  ·  {Count("nodes")} 个节点  ·  {state.GetProperty("bytes").GetInt64() / 1048576.0:F1} MiB" :
            reason switch
            {
                "changed" => $"待同步  ·  {Groups("pending")}",
                "changed_during_build" => "生成期间文件有变化，等待重新同步",
                "scan_error" => "清单暂时无法检查，原有快照已保留",
                "incomplete" => "节点清单不完整，本次未缓存",
                _ => "缓存为空，下次读取时自动生成"
            };
        var disk = state.GetProperty("disk").GetBoolean() ? "磁盘持久化" : "磁盘不可用";
        var details = $"{disk}  ·  命中 {Count("hits")} 次  ·  增量更新 {Count("patches")} 次  ·  最近处理 {Count("last_ms")} ms";
        if (ready && Groups("changes").Length > 0)
            details += $"\n上次同步 {Groups("changes")}，更新 {Count("updated")} 个节点，保留 {Count("nodes") - Count("updated")} 个。";
        if (Count("skipped") > 0)
            details += $"\n已跳过 {Count("skipped")} 个无法访问的路径，详情见后端日志。";
        return new(title, details, true, enabled, enabled && !bypass && (ready || reason is "changed" or "changed_during_build"));
    }
}
