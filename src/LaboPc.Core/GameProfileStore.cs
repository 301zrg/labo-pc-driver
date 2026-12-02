using System.Text;
using System.Text.Json;

namespace LaboPc.Core;

public sealed record AppProfileSettings(string ActiveProfileId, string? UiLanguage);

public sealed record ProfileCatalogEntry(
    string Id,
    string DisplayName,
    bool IsBuiltIn,
    OutputBackendKind OutputBackend,
    GameIntegrationKind GameIntegration);

/// <summary>
/// Manages built-in game presets and user-customized profiles under profiles/,
/// with automatic zero-loss migration from legacy profiles/ets2-mapping.json (Version 1).
/// </summary>
public sealed class GameProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string profilesRoot;
    private readonly string userDir;
    private readonly string presetsDir;
    private readonly string settingsPath;
    private readonly string legacyEts2Path;

    public GameProfileStore(string profilesRoot)
    {
        this.profilesRoot = Path.GetFullPath(profilesRoot);
        userDir = Path.Combine(this.profilesRoot, "user");
        presetsDir = Path.Combine(this.profilesRoot, "presets");
        settingsPath = Path.Combine(this.profilesRoot, "app-settings.json");
        legacyEts2Path = Path.Combine(this.profilesRoot, "ets2-mapping.json");
    }

    public string UserProfilePath(string profileId) => Path.Combine(userDir, SanitizeId(profileId) + ".json");
    public string PresetFilePath(string profileId) => Path.Combine(presetsDir, SanitizeId(profileId) + ".json");

    public AppProfileSettings LoadAppSettings()
    {
        TryMigrateLegacyEts2();
        if (File.Exists(settingsPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<AppProfileSettings>(File.ReadAllText(settingsPath, Encoding.UTF8), JsonOptions);
                if (loaded is not null && !string.IsNullOrWhiteSpace(loaded.ActiveProfileId))
                    return loaded;
            }
            catch { }
        }
        string? legacyLang = null;
        if (File.Exists(UserProfilePath("ets2")))
        {
            try { legacyLang = ControllerMappingProfile.LoadOrDefault(UserProfilePath("ets2"), "ets2").UiLanguage; }
            catch { }
        }
        return new("ets2", legacyLang);
    }

    public void SaveAppSettings(AppProfileSettings settings)
    {
        Directory.CreateDirectory(profilesRoot);
        var tmp = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, settingsPath, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public IReadOnlyList<ProfileCatalogEntry> ListProfiles(bool english = false)
    {
        TryMigrateLegacyEts2();
        var list = new List<ProfileCatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var preset in ControllerMappingProfile.BuiltInPresets)
        {
            seen.Add(preset.Id);
            var effective = LoadProfile(preset.Id);
            list.Add(new(
                preset.Id,
                ControllerMappingProfile.GetLocalizedPresetName(preset.Id, effective.ProfileName, english),
                IsBuiltIn: true,
                effective.OutputBackend,
                effective.GameIntegration));
        }

        if (Directory.Exists(userDir))
        {
            foreach (var file in Directory.EnumerateFiles(userDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (seen.Contains(id)) continue;
                try
                {
                    var p = ControllerMappingProfile.LoadOrDefault(file, "generic-sim");
                    var effectiveId = string.IsNullOrWhiteSpace(p.ProfileId) ? id : p.ProfileId;
                    if (!seen.Add(effectiveId)) continue;
                    list.Add(new(
                        effectiveId,
                        string.IsNullOrWhiteSpace(p.ProfileName) ? effectiveId : p.ProfileName,
                        IsBuiltIn: false,
                        p.OutputBackend,
                        p.GameIntegration));
                }
                catch { }
            }
        }

        return list;
    }

    public ControllerMappingProfile LoadProfile(string profileId)
    {
        TryMigrateLegacyEts2();
        var id = SanitizeId(profileId);
        var userPath = UserProfilePath(id);
        if (File.Exists(userPath))
            return ControllerMappingProfile.LoadOrDefault(userPath, id);

        var presetPath = PresetFilePath(id);
        if (File.Exists(presetPath))
            return ControllerMappingProfile.LoadOrDefault(presetPath, id);

        if (string.Equals(id, "ets2", StringComparison.OrdinalIgnoreCase) && File.Exists(legacyEts2Path))
            return ControllerMappingProfile.LoadOrDefault(legacyEts2Path, "ets2");

        return ControllerMappingProfile.CreatePreset(id);
    }

    public string SaveProfile(ControllerMappingProfile profile)
    {
        var id = SanitizeId(profile.ProfileId);
        profile.ProfileId = id;
        var path = UserProfilePath(id);
        profile.Save(path);
        return path;
    }

    public ControllerMappingProfile ResetProfileToBuiltInDefault(string profileId, string? uiLanguage = null)
    {
        var id = SanitizeId(profileId);
        var def = ControllerMappingProfile.CreatePreset(id);
        def.UiLanguage = uiLanguage;
        var userPath = UserProfilePath(id);
        if (File.Exists(userPath)) File.Delete(userPath);
        return def;
    }

    public bool DeleteCustomProfile(string profileId)
    {
        var id = SanitizeId(profileId);
        if (ControllerMappingProfile.IsBuiltInPreset(id)) return false;
        var path = UserProfilePath(id);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private void TryMigrateLegacyEts2()
    {
        var migratedPath = UserProfilePath("ets2");
        if (File.Exists(migratedPath) || !File.Exists(legacyEts2Path)) return;
        try
        {
            var migrated = ControllerMappingProfile.LoadOrDefault(legacyEts2Path, "ets2");
            migrated.Save(migratedPath);
        }
        catch { }
    }

    public static string SanitizeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ets2";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(char.ToLowerInvariant(ch));
            else if (ch == ' ')
                sb.Append('-');
        }
        return sb.Length > 0 ? sb.ToString() : "custom";
    }
}
