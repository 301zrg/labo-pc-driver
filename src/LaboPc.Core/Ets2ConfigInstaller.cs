using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LaboPc.Core;

public sealed record Ets2ProfileWriteResult(
    string ProfileDirectory,
    string ControlsBackupPath,
    string? ConfigLocalBackupPath,
    int BoundButtonsCount,
    bool BrakeAxisBound,
    Ets2TransmissionOption Transmission);

/// <summary>
/// Safely backs up and updates Euro Truck Simulator 2 controls.sii and config_local.cfg
/// so vJoy axes + all 32 buttons + Real Automatic / Sequential transmission work out-of-the-box,
/// raw Bluetooth Joy-Con / Steam Input interference is isolated, and manual in-game rebinding remains supported.
/// </summary>
public static partial class Ets2ConfigInstaller
{
    private const string VJoyProductGuid = "BEAD1234-0000-0000-0000-504944564944";
    private const string FallbackVJoyDi8 = "di8.'{00000000-0000-0000-0000-000000000000}|{BEAD1234-0000-0000-0000-504944564944}'";

    private sealed record Ets2MixTarget(string MixName, string? DefaultPrimary);

    private static readonly Dictionary<string, Ets2MixTarget> ActionToMix = new(StringComparer.Ordinal)
    {
        // Primary Car cardboard + core buttons (1..14)
        ["wheel.key.R"] = new("horn", "keyboard.h?0"),
        ["car.leftPaddle"] = new("lblinker", "keyboard.lbracket?0"),
        ["car.rightPaddle"] = new("rblinker", "keyboard.rbracket?0"),
        ["car.sideLever"] = new("parkingbrake", "keyboard.space?0"),
        ["pedal.key.Minus"] = new("beacon", "keyboard.o?0"),
        ["car.leftKnob.cw"] = new("wipers", "keyboard.p?0"),
        ["car.rightKnob.cw"] = new("light", "keyboard.l?0"),
        ["aux.shift.up"] = new("gearup", "keyboard.lshift?0"),
        ["aux.shift.down"] = new("geardown", "keyboard.lctrl?0"),
        ["car.leftKnob.ccw"] = new("wipersback", null),
        ["car.rightKnob.ccw"] = new("hblight", "keyboard.k?0"),
        ["car.pull"] = new("engine", "keyboard.e?0"),
        ["wheel.key.ZR"] = new("lookpos1", "keyboard.num5?0"),
        ["aux.key.R"] = new("cruiectrl", "keyboard.c?0"),
        ["pedal.key.ZL"] = new("navmap", "keyboard.m?0"),

        // Plane trigger ("射击键") + Plane exposed key cabin console (15..27)
        ["aux.plane.trigger"] = new("liftaxle", "keyboard.u?0"),
        ["aux.key.B"] = new("parkingbrake", "keyboard.space?0"),
        ["aux.key.A"] = new("activate", "keyboard.enter?0"),
        ["aux.key.X"] = new("attach", "keyboard.t?0"),
        ["aux.key.Y"] = new("flasher4way", "keyboard.f?0"),
        ["aux.key.ZR"] = new("motorbrake", "keyboard.b?0"),
        ["aux.key.Plus"] = new("advzoomout", "keyboard.f5?0"),
        ["aux.key.Home"] = new("diflock", "keyboard.v?0"),
        ["aux.stick.left"] = new("lookleft", "keyboard.numslash?0"),
        ["aux.stick.right"] = new("lookright", "keyboard.nummultiply?0"),
        ["aux.key.Stick"] = new("lookpos1", "keyboard.num5?0"),
        ["aux.stick.up"] = new("cruiectrlinc", null),
        ["aux.stick.down"] = new("cruiectrldec", null),

        // Exposed Car Wheel Key face buttons (28..32)
        ["wheel.key.X"] = new("airhorn", "keyboard.n?0"),
        ["wheel.key.Y"] = new("lighthorn", "keyboard.j?0"),
        ["wheel.key.A"] = new("display", "keyboard.i?0"),
        ["wheel.key.B"] = new("camcycle", "keyboard.key9?0"),
        ["wheel.key.Plus"] = new("menu", "keyboard.esc?0")
    };

    [GeneratedRegex(@"^(\s*config_lines\[\d+\]:\s*"")(.*)(""\s*)$")]
    private static partial Regex ConfigLineRegex();

    public static string GetDefaultEts2DocumentsRoot() => GetDefaultDocumentsRoot(GameIntegrationKind.Ets2);

    public static string GetDefaultDocumentsRoot(GameIntegrationKind game) => game switch
    {
        GameIntegrationKind.Ats => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "American Truck Simulator"),
        _ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Euro Truck Simulator 2")
    };

    public static string GetProcessName(GameIntegrationKind game) => game switch
    {
        GameIntegrationKind.Ats => "amtrucks",
        _ => "eurotrucks2"
    };

    public static IReadOnlyList<string> DiscoverProfileDirectories(string? ets2DocumentsRoot = null) =>
        DiscoverProfileDirectories(GameIntegrationKind.Ets2, ets2DocumentsRoot);

    public static IReadOnlyList<string> DiscoverProfileDirectories(GameIntegrationKind game, string? documentsRoot = null)
    {
        var root = documentsRoot ?? GetDefaultDocumentsRoot(game);
        if (!Directory.Exists(root)) return [];
        var found = new List<string>();
        foreach (var sub in new[] { "steam_profiles", "profiles" })
        {
            var dir = Path.Combine(root, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var profileDir in Directory.EnumerateDirectories(dir))
                if (File.Exists(Path.Combine(profileDir, "controls.sii")))
                    found.Add(profileDir);
        }
        return found
            .OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, "controls.sii")))
            .ToArray();
    }

    public static IReadOnlyList<Ets2ProfileWriteResult> BackupAndApplyAll(
        ControllerMappingProfile profile,
        bool enableSteeringCamera = true,
        string? ets2DocumentsRoot = null)
    {
        var game = profile.GameIntegration == GameIntegrationKind.Ats
            ? GameIntegrationKind.Ats
            : GameIntegrationKind.Ets2;
        return BackupAndApplyAll(profile, game, enableSteeringCamera, ets2DocumentsRoot);
    }

    public static IReadOnlyList<Ets2ProfileWriteResult> BackupAndApplyAll(
        ControllerMappingProfile profile,
        GameIntegrationKind game,
        bool enableSteeringCamera = true,
        string? documentsRoot = null)
    {
        var dirs = DiscoverProfileDirectories(game, documentsRoot);
        if (dirs.Count == 0)
        {
            var folderName = game == GameIntegrationKind.Ats ? "American Truck Simulator" : "Euro Truck Simulator 2";
            var gameLabel = game == GameIntegrationKind.Ats ? "美卡 (ATS)" : "欧卡2 (ETS2)";
            throw new DirectoryNotFoundException($"未找到{gameLabel}存档目录（Documents\\{folderName}\\steam_profiles 或 profiles）。请先运行一次游戏创建角色存档。");
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var results = new List<Ets2ProfileWriteResult>(dirs.Count);
        foreach (var dir in dirs)
        {
            var controlsPath = Path.Combine(dir, "controls.sii");
            var originalControls = File.ReadAllText(controlsPath, Encoding.UTF8);
            if (!originalControls.Contains("input_config", StringComparison.Ordinal))
                throw new InvalidDataException($"存档 {Path.GetFileName(dir)} 的 controls.sii 不是明文 SiiNunit 格式。");

            var controlsBackup = $"{controlsPath}.labo-backup-{stamp}.bak";
            File.Copy(controlsPath, controlsBackup, overwrite: true);

            var (patchedControls, boundCount, brakeBound) = PatchControlsSii(originalControls, profile);
            WriteAtomicUtf8(controlsPath, patchedControls);

            string? configBackup = null;
            var configLocalPath = Path.Combine(dir, "config_local.cfg");
            if (File.Exists(configLocalPath))
            {
                var origLocal = File.ReadAllText(configLocalPath, Encoding.UTF8);
                configBackup = $"{configLocalPath}.labo-backup-{stamp}.bak";
                File.Copy(configLocalPath, configBackup, overwrite: true);
                var patchedLocal = PatchConfigLocal(origLocal, enableSteeringCamera, profile.Transmission);
                WriteAtomicUtf8(configLocalPath, patchedLocal);
            }

            results.Add(new(dir, controlsBackup, configBackup, boundCount, brakeBound, profile.Transmission));
        }

        return results;
    }

    public static (string PatchedContent, int BoundButtonsCount, bool BrakeAxisBound) PatchControlsSii(
        string content, ControllerMappingProfile profile)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(profile);

        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = content.Replace("\r\n", "\n").Split('\n');

        var bindBrakeAxis = profile.TwoControllerBrake != TwoControllerBrakeMode.KeyboardOrButton;

        // Build desired mix -> (List<vJoyButton>, defaultPrimary) so multiple physical buttons (e.g. ZR + R3 -> lookpos1) bind cleanly
        var desiredMixButtons = new Dictionary<string, (List<int> Buttons, string? DefaultPrimary)>(StringComparer.Ordinal);
        foreach (var bind in profile.Bindings)
        {
            if (bind.VJoyButton is < 1 or > 32) continue;
            if (!ActionToMix.TryGetValue(bind.ActionId, out var target)) continue;
            if (!desiredMixButtons.TryGetValue(target.MixName, out var existing))
            {
                desiredMixButtons[target.MixName] = ([bind.VJoyButton], target.DefaultPrimary);
            }
            else if (!existing.Buttons.Contains(bind.VJoyButton))
            {
                existing.Buttons.Add(bind.VJoyButton);
            }
        }

        var appliedButtonSlots = new HashSet<int>();
        var resolvedVJoyDi8 = ResolveVJoyDi8DeviceString(lines);

        for (var i = 0; i < lines.Length; i++)
        {
            var m = ConfigLineRegex().Match(lines[i]);
            if (!m.Success) continue;
            var prefix = m.Groups[1].Value;
            var inner = m.Groups[2].Value;
            var suffix = m.Groups[3].Value;

            var updated = TransformInnerDirective(inner, resolvedVJoyDi8, bindBrakeAxis, desiredMixButtons, appliedButtonSlots);
            if (!string.Equals(updated, inner, StringComparison.Ordinal))
                lines[i] = prefix + updated + suffix;
        }

        return (string.Join(newline, lines), appliedButtonSlots.Count, bindBrakeAxis);
    }

    private static string ResolveVJoyDi8DeviceString(string[] lines)
    {
        // 1. Prefer any vJoy DirectInput instance GUID already discovered by ETS2 in any joy* slot of this profile
        foreach (var line in lines)
        {
            if (!line.Contains(VJoyProductGuid, StringComparison.OrdinalIgnoreCase)) continue;
            var m = ConfigLineRegex().Match(line);
            if (!m.Success) continue;
            var inner = m.Groups[2].Value;
            var tick1 = inner.IndexOf('`');
            var tick2 = inner.LastIndexOf('`');
            if (tick1 > 0 && tick2 > tick1)
                return inner[(tick1 + 1)..tick2];
        }

        // 2. Discover local PC's vJoy DirectInput instance GUID from HKCU MediaProperties (no admin privileges needed)
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var calRoot = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\DirectInput\VID_1234&PID_BEAD\Calibration");
                if (calRoot is not null)
                {
                    foreach (var sub in calRoot.GetSubKeyNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        using var subKey = calRoot.OpenSubKey(sub);
                        if (subKey?.GetValue("GUID") is byte[] guidBytes && guidBytes.Length == 16)
                        {
                            var inst = new Guid(guidBytes).ToString("B").ToUpperInvariant();
                            return $"di8.'{inst}|{{{VJoyProductGuid}}}'";
                        }
                    }
                }
            }
            catch { }
        }

        return FallbackVJoyDi8;
    }

    public static string PatchConfigLocal(
        string content,
        bool enableSteeringCamera,
        Ets2TransmissionOption transmission = Ets2TransmissionOption.RealAutomatic)
    {
        ArgumentNullException.ThrowIfNull(content);
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = content.Replace("\r\n", "\n").Split('\n').ToList();

        void SetVar(string name, string value)
        {
            var prefix = $"uset {name} ";
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].TrimStart().StartsWith(prefix, StringComparison.Ordinal))
                {
                    lines[i] = $"uset {name} \"{value}\"";
                    return;
                }
            }
            lines.Add($"uset {name} \"{value}\"");
        }

        SetVar("g_cam_steering", enableSteeringCamera ? "1" : "0");
        if (enableSteeringCamera)
            SetVar("g_cam_steering_value", "0.65");
        SetVar("g_steer_anim_range", "900");
        SetVar("g_trans", ((int)transmission).ToString(CultureInfo.InvariantCulture));
        SetVar("g_input_configured", "1");

        return string.Join(newline, lines);
    }

    private static string TransformInnerDirective(
        string inner,
        string resolvedVJoyDi8,
        bool bindBrakeAxis,
        Dictionary<string, (List<int> Buttons, string? DefaultPrimary)> desiredMixButtons,
        HashSet<int> appliedButtonSlots)
    {
        // 1. Device slots: keep vJoy in `joy`, clear secondary gamepad slots so raw Joy-Cons never conflict
        if (inner.StartsWith("device joy ", StringComparison.Ordinal))
        {
            return inner.Contains(VJoyProductGuid, StringComparison.OrdinalIgnoreCase)
                ? inner
                : $"device joy `{resolvedVJoyDi8}`";
        }
        if (inner.StartsWith("device joy2 ", StringComparison.Ordinal)
            || inner.StartsWith("device joy3 ", StringComparison.Ordinal)
            || inner.StartsWith("device joy4 ", StringComparison.Ordinal)
            || inner.StartsWith("device joy5 ", StringComparison.Ordinal)
            || inner.StartsWith("device joy6 ", StringComparison.Ordinal)
            || inner.StartsWith("device ui_joy ", StringComparison.Ordinal))
        {
            var spaceIdx = inner.IndexOf(' ', 7);
            return spaceIdx > 0 ? inner[..spaceIdx] + " ``" : inner;
        }

        // 2. Analog input axes
        if (inner.StartsWith("input j_steer ", StringComparison.Ordinal)) return "input j_steer `joy.x`";
        if (inner.StartsWith("input j_throttle ", StringComparison.Ordinal)) return "input j_throttle `joy.y`";
        if (inner.StartsWith("input j_brake ", StringComparison.Ordinal)) return bindBrakeAxis ? "input j_brake `joy.rz`" : "input j_brake ``";
        if (inner.StartsWith("input j_clutch ", StringComparison.Ordinal)) return "input j_clutch ``";
        if (inner.StartsWith("input j_look_ud ", StringComparison.Ordinal)) return "input j_look_ud ``";
        if (inner.StartsWith("input j_look_lr ", StringComparison.Ordinal)) return "input j_look_lr ``";

        // 3. Axis mode & deadzone constants (vJoy outputs full [min..max] range -> centered mode 0.0)
        if (inner.StartsWith("constant c_steer_func ", StringComparison.Ordinal)) return "constant c_steer_func 0.000000";
        if (inner.StartsWith("constant c_steer_dz ", StringComparison.Ordinal)) return "constant c_steer_dz 0.000000";
        if (inner.StartsWith("constant c_throt_dz ", StringComparison.Ordinal)) return "constant c_throt_dz 0.020000";
        if (inner.StartsWith("constant c_brake_dz ", StringComparison.Ordinal)) return "constant c_brake_dz 0.020000";
        if (inner.StartsWith("constant c_jzthrottle ", StringComparison.Ordinal)) return "constant c_jzthrottle 0.000000";
        if (inner.StartsWith("constant c_jithrottle ", StringComparison.Ordinal)) return "constant c_jithrottle 0.000000";
        if (inner.StartsWith("constant c_jzbrake ", StringComparison.Ordinal)) return "constant c_jzbrake 0.000000";
        if (inner.StartsWith("constant c_jibrake ", StringComparison.Ordinal)) return "constant c_jibrake 0.000000";
        if (inner.StartsWith("constant c_jisteer ", StringComparison.Ordinal)) return "constant c_jisteer 0.000000";
        if (inner.StartsWith("constant c_ff_enabled ", StringComparison.Ordinal)) return "constant c_ff_enabled 0.000000";
        if (inner.StartsWith("constant c_mousesteer ", StringComparison.Ordinal)) return "constant c_mousesteer 0.000000";
        if (inner.StartsWith("constant c_mousepedal ", StringComparison.Ordinal)) return "constant c_mousepedal 0.000000";

        // 4. Mix expressions
        if (!inner.StartsWith("mix ", StringComparison.Ordinal)) return inner;
        var tickStart = inner.IndexOf('`');
        var tickEnd = inner.LastIndexOf('`');
        if (tickStart < 5 || tickEnd <= tickStart) return inner;

        var mixName = inner[4..tickStart].Trim();
        var expr = inner[(tickStart + 1)..tickEnd];

        // 4a. Isolate player camera & truck axes from Steam Input's raw Bluetooth Joy-Con gyro/stick
        if (mixName == "camlr") return "mix camlr `-mouse.rel_position.x?0 * c_msens`";
        if (mixName == "camud") return "mix camud `-mouse.rel_position.y?0 * sel(c_minvert, -c_msens, c_msens)`";
        if (mixName is "j_cam_lk_lr" or "j_cam_lk_ud" or "j_cam_mv_lr" or "j_cam_mv_ud"
            or "scroll_j_x" or "scroll_j_y" or "camwalk_lr" or "camwalk_ud")
            return $"mix {mixName} `0`";
        if (mixName == "steering") return $"mix steering `{expr.Replace(" - semantical.steering?0", "", StringComparison.Ordinal)}`";
        if (mixName == "aforward") return $"mix aforward `{expr.Replace(" + semantical.aforward?0", "", StringComparison.Ordinal)}`";
        if (mixName == "abackward") return $"mix abackward `{expr.Replace(" + semantical.abackward?0", "", StringComparison.Ordinal)}`";
        if (mixName == "clutch") return $"mix clutch `{expr.Replace(" + semantical.clutch?0", "", StringComparison.Ordinal)}`";

        // 4b. Clear old gamepad modifier latch on joy.lb (vJoy Button 5!)
        if (mixName == "cstm_mod_1") return "mix cstm_mod_1 ``";

        // 4c. Apply desired Labo vJoy button binding(s) while preserving keyboard primary + DirectInput UI editability,
        // and completely stripping Steam Input `semantical.*` so raw Bluetooth Joy-Cons never phantom-trigger truck actions!
        if (desiredMixButtons.TryGetValue(mixName, out var target))
        {
            foreach (var btn in target.Buttons) appliedButtonSlots.Add(btn);
            var primary = ExtractKeyboardOrMouseClause(expr) ?? target.DefaultPrimary;
            var joyClauses = string.Join(" | ", target.Buttons.Select(b => $"joy.b{b}?0"));
            var newExpr = primary is not null
                ? $"{primary} | {joyClauses}"
                : joyClauses;
            return $"mix {mixName} `{newExpr}`";
        }

        // 4d. Strip stale `joy.*` and Steam Input `semantical.*` bindings from all other actions
        if (expr.Contains("joy.", StringComparison.Ordinal) || expr.Contains("semantical.", StringComparison.Ordinal))
        {
            var cleaned = ExtractKeyboardOrMouseClause(expr) ?? "";
            return $"mix {mixName} `{cleaned}`";
        }

        return inner;
    }

    private static string? ExtractKeyboardOrMouseClause(string expr)
    {
        var clauses = SplitTopLevelOr(expr);
        var kept = clauses
            .Select(c => c.Trim())
            .Where(c => (c.Contains("keyboard.", StringComparison.Ordinal) || c.Contains("mouse.", StringComparison.Ordinal))
                && !c.Contains("joy.", StringComparison.Ordinal)
                && !c.Contains("semantical.", StringComparison.Ordinal)
                && !c.Contains("ui_joy.", StringComparison.Ordinal))
            .ToArray();
        return kept.Length > 0 ? string.Join(" | ", kept) : null;
    }

    private static List<string> SplitTopLevelOr(string expr)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < expr.Length; i++)
        {
            var ch = expr[i];
            if (ch == '(') depth++;
            else if (ch == ')' && depth > 0) depth--;
            else if (depth == 0 && ch == '|')
            {
                parts.Add(expr[start..i]);
                if (i + 1 < expr.Length && expr[i + 1] == '|') i++;
                start = i + 1;
            }
        }
        parts.Add(expr[start..]);
        return parts;
    }

    private static void WriteAtomicUtf8(string path, string content)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
