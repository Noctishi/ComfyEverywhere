using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComfyEverywhere.Models;

namespace ComfyEverywhere.Services;

public class ConfigStore
{
    private readonly string _configPath;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public PersistedConfig Data { get; private set; }

    public ConfigStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ComfyEverywhere");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "config.json");
        Data = Load();
    }

    public ServerProfile? ActiveProfile =>
        Data.Profiles.FirstOrDefault(p => p.Id == Data.ActiveProfileId) ?? Data.Profiles.FirstOrDefault();

    public PersistedConfig Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var raw = File.ReadAllText(_configPath);
                var parsed = JsonSerializer.Deserialize<PersistedConfig>(raw, JsonOpts);
                if (parsed != null)
                {
                    parsed.Profiles ??= new();
                    parsed.Settings ??= new();
                    parsed.Settings.GalleryConfig ??= new();
                    parsed.Settings.BackendConfig ??= new();
                    parsed.Settings.BackendConfig.EnsureDefaults();
                    return parsed;
                }
            }
        }
        catch
        {
            // Fallback to default config
        }
        var fresh = new PersistedConfig();
        fresh.Settings.BackendConfig.EnsureDefaults();
        return fresh;
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(Data, JsonOpts);
            File.WriteAllText(_configPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }

    public void UpsertProfile(ServerProfile profile, bool makeActive = true)
    {
        profile.BaseUrl = NormalizeUrl(profile.BaseUrl);
        profile.LastUsedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var idx = Data.Profiles.FindIndex(p => p.Id == profile.Id);
        if (idx >= 0) Data.Profiles[idx] = profile;
        else Data.Profiles.Add(profile);

        if (makeActive || string.IsNullOrEmpty(Data.ActiveProfileId))
        {
            Data.ActiveProfileId = profile.Id;
        }
        Save();
    }

    public void DeleteProfile(string id)
    {
        Data.Profiles.RemoveAll(p => p.Id == id);
        if (Data.ActiveProfileId == id)
        {
            Data.ActiveProfileId = Data.Profiles.FirstOrDefault()?.Id;
        }
        Save();
    }

    public void SetActiveProfile(string id)
    {
        var p = Data.Profiles.FirstOrDefault(x => x.Id == id);
        if (p != null)
        {
            p.LastUsedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Data.ActiveProfileId = p.Id;
            Save();
        }
    }

    public static string NormalizeUrl(string raw)
    {
        var s = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            s = "http://" + s;
        }
        return s.TrimEnd('/');
    }
}
