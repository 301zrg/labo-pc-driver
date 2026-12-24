using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace LaboPc.Core;

public static class Fh6WheelProfileInstaller
{
    private const string ProfileType = "RawGameControllerInputMappingProfile";
    private const string NamePrefix = "IDS_CustomWheelProfile_";
    private const string VJoyVidPid = "305446573"; // FH6 saves 0x1234BEAD as a decimal integer.
    private sealed record Receipt(string SlotId, byte[] OriginalFile, string Before, string After, string? CanonicalAfter = null);

    public static bool IsGameRunning()
    {
        var processes = Process.GetProcessesByName("forzahorizon6");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    public static string[] FindProfiles(string gameData)
    {
        if (!Directory.Exists(gameData)) return [];
        var paths = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(gameData, "SaveFolderMetadata_*"))
        {
            var pointer = Path.Combine(dir, "LastSaveFolderLocation");
            if (!File.Exists(pointer)) continue;
            var root = File.ReadAllText(pointer).Trim();
            if (!Path.IsPathFullyQualified(root)) continue;
            var account = Path.GetFileName(dir)["SaveFolderMetadata_".Length..];
            var path = Path.Combine(root, "InputTranslationManager_" + account, "Profiles");
            if (File.Exists(path)) paths.Add(Path.GetFullPath(path));
        }
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string PathKey(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) fullPath = fullPath.ToUpperInvariant();
        return Hash(Encoding.UTF8.GetBytes(fullPath));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string LegacySlotHash(XElement slot)
    {
        var normalized = XElement.Parse(slot.ToString(SaveOptions.DisableFormatting));
        foreach (var node in normalized.DescendantsAndSelf())
            node.ReplaceAttributes(node.Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ToArray());
        return Hash(Encoding.UTF8.GetBytes(normalized.ToString(SaveOptions.DisableFormatting)));
    }

    private static string SlotHash(XElement slot)
    {
        // FH6 reindents XML, reorders attributes, and reorders <Context> and <Value> elements on save.
        static XElement Canonicalize(XElement el)
        {
            var sortedAttrs = el.Attributes()
                .OrderBy(a => a.Name.ToString(), StringComparer.Ordinal)
                .Select(a => new XAttribute(a));
            var sortedChildren = el.Elements()
                .Select(Canonicalize)
                .OrderBy(c => c.Name.ToString(), StringComparer.Ordinal)
                .ThenBy(c => (string?)c.Attribute("Context") ?? (string?)c.Attribute("Key") ?? "", StringComparer.Ordinal)
                .ThenBy(c => c.ToString(SaveOptions.DisableFormatting), StringComparer.Ordinal);
            return new XElement(el.Name, sortedAttrs, sortedChildren);
        }

        var normalized = Canonicalize(XElement.Parse(slot.ToString(SaveOptions.DisableFormatting)));
        return Hash(Encoding.UTF8.GetBytes(normalized.ToString(SaveOptions.DisableFormatting)));
    }

    private static bool IsUneditedManagedSlot(XElement slot, XElement empty, Receipt receipt)
    {
        var canonical = SlotHash(slot);
        if (canonical == SlotHash(empty) || IsEmptySlot(slot)) return true;
        if (receipt.CanonicalAfter is not null)
            return canonical == receipt.CanonicalAfter;

        var legacy = LegacySlotHash(slot);
        if (legacy == receipt.After || legacy == receipt.Before || canonical == receipt.After)
            return true;

        // Upgrade legacy receipt after FH6 re-saved and reordered <Context>/<Value> elements without user edits:
        // FH6's in-game editor resets GAS/BRAKE InnerDeadzone to 0.000000, whereas untouched Labo-written slots keep 0.050000.
        var inputs = slot.Descendants("InputCmdLow").ToList();
        var gas = slot.Descendants("Value")
            .FirstOrDefault(v => (string?)v.Attribute("Key") == "INPUTCMD_GAS")
            ?.Element("InputCmdLow");
        return inputs.Count > 0
            && inputs.All(i => (string?)i.Attribute("VidPid") == VJoyVidPid && (string?)i.Attribute("IsPrimary") == "1")
            && (string?)gas?.Attribute("InnerDeadzone") == "0.050000"
            && (string?)gas?.Attribute("Index") == "1";
    }

    private static XDocument Parse(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var doc = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        if (doc.Root?.Name != "Profiles") throw new InvalidDataException("Expected an FH6 Profiles file.");
        return doc;
    }

    private static int SlotNumber(XElement slot)
    {
        var name = (string?)slot.Attribute("UserFacingName");
        return name is not null && name.StartsWith(NamePrefix, StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(NamePrefix.Length), out var n) && n is >= 1 and <= 5 ? n : 0;
    }

    private static bool IsEmptySlot(XElement slot) =>
        SlotNumber(slot) > 0 && Guid.TryParse((string?)slot.Attribute("Id"), out _)
        && (string?)slot.Attribute("Version") == "3" && (string?)slot.Attribute("IsDefaultProfile") == "0"
        && (string?)slot.Attribute("PrimaryDeviceVidPid") == "1" && (string?)slot.Attribute("FFBDeviceVidPid") == "1"
        && slot.Elements().Count() == 1 && slot.Element("Layout") is { HasAttributes: false, HasElements: false } layout
        && string.IsNullOrWhiteSpace(layout.Value);

    private static XElement FindSlot(XDocument doc, string id) =>
        doc.Root!.Elements(ProfileType).SingleOrDefault(e => (string?)e.Attribute("Id") == id && SlotNumber(e) > 0)
        ?? throw new InvalidDataException("The saved custom wheel slot is missing.");

    private static Receipt? ReadReceipt(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("Invalid FH6 backup.")
        : null;

    public static int? InstalledSlot(string path, string backupDir)
    {
        var receipt = ReadReceipt(Path.Combine(backupDir, PathKey(path) + ".json"));
        if (receipt is null) return null;
        var slot = FindSlot(Parse(File.ReadAllBytes(path)), receipt.SlotId);
        var empty = FindSlot(Parse(receipt.OriginalFile), receipt.SlotId);
        if (SlotHash(slot) == SlotHash(empty) || IsEmptySlot(slot)) return null;
        if (IsUneditedManagedSlot(slot, empty, receipt)) return SlotNumber(slot);
        throw new InvalidOperationException("The managed wheel slot has been edited in the game.");
    }

    public static int Install(string path, string backupDir, ControllerMappingProfile profile) =>
        Update(path, backupDir, profile);

    public static int Restore(string path, string backupDir) => Update(path, backupDir, null);

    public static bool HasBackup(string path, string backupDir) =>
        File.Exists(Path.Combine(backupDir, PathKey(path) + ".json"));

    private static int Update(string path, string backupDir, ControllerMappingProfile? profile)
    {
        if (IsGameRunning()) throw new InvalidOperationException("Close Forza Horizon 6 first.");
        var key = PathKey(path);
        using var mutex = new Mutex(false, "LaboPc.FH6." + key);
        try { if (!mutex.WaitOne(0)) throw new IOException("Another FH6 profile operation is in progress."); }
        catch (AbandonedMutexException) { /* The receipt also covers interrupted writes. */ }
        try
        {
            var bytes = File.ReadAllBytes(path);
            var doc = Parse(bytes);
            var statePath = Path.Combine(backupDir, key + ".json");
            var receipt = ReadReceipt(statePath);
            XElement slot;
            if (receipt is null)
            {
                if (profile is null) throw new IOException("No Labo wheel slot backup found.");
                slot = doc.Root!.Elements(ProfileType).Where(IsEmptySlot).OrderBy(SlotNumber).FirstOrDefault()
                    ?? throw new InvalidOperationException("No empty custom wheel slot is available.");
            }
            else slot = FindSlot(doc, receipt.SlotId);

            var id = (string)slot.Attribute("Id")!;
            var number = SlotNumber(slot);
            var originalBytes = receipt?.OriginalFile ?? bytes;
            var original = Parse(originalBytes);
            var empty = FindSlot(original, id);
            if (!IsEmptySlot(empty)) throw new InvalidDataException("Backup does not contain an empty wheel slot.");
            var before = SlotHash(slot);
            if (receipt is not null && !IsUneditedManagedSlot(slot, empty, receipt))
                throw new InvalidOperationException("The managed slot was edited. Its bindings have been preserved.");

            var replacement = profile is null ? new XElement(empty) : BuildSlot(empty, profile);
            var after = SlotHash(replacement);
            if (profile is not null && receipt?.CanonicalAfter == after && before == after) return number;
            if (profile is not null)
            {
                Directory.CreateDirectory(backupDir);
                // Before always records the untouched empty slot, even when re-applying a changed preset.
                var next = new Receipt(id, originalBytes, SlotHash(empty), after, after);
                WriteAtomic(statePath, JsonSerializer.SerializeToUtf8Bytes(next));
            }
            if (before != after)
            {
                slot.ReplaceWith(replacement);
                // Restore the exact original bytes if the rest of the document is still identical.
                var output = profile is null && XNode.DeepEquals(doc, original) ? originalBytes : Serialize(doc, bytes);
                if (IsGameRunning() || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                    throw new IOException("FH6 or its save changed during the operation. Please retry.");
                WriteAtomic(path, output);
            }
            if (profile is null) File.Delete(statePath);
            return number;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static byte[] Serialize(XDocument doc, byte[] source)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(source.AsSpan().StartsWith(Encoding.UTF8.Preamble)),
            OmitXmlDeclaration = doc.Declaration is null,
            NewLineChars = source.AsSpan().IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n"
        };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings)) doc.Save(writer);
        return output.ToArray();
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private enum Ctx { Racing, RacingUi, Ui, CameraOnly, HideSeek }

    // (context, command, Xbox semantic) — FH6 command names from the game's own factory wheel profiles.
    private static readonly (Ctx Ctx, string Cmd, XboxControlTarget Target)[] ButtonCommands =
    [
        (Ctx.Racing, "INPUTCMD_HANDBRAKE", XboxControlTarget.A),
        (Ctx.Racing, "INPUTCMD_SHIFTUP", XboxControlTarget.B),
        (Ctx.Racing, "INPUTCMD_SHIFTDOWN", XboxControlTarget.X),
        (Ctx.Racing, "INPUTCMD_MULLIGAN", XboxControlTarget.Y),
        (Ctx.Racing, "INPUTCMD_SWITCH_CAMERA", XboxControlTarget.RightShoulder),
        (Ctx.Racing, "INPUTCMD_HORN", XboxControlTarget.LeftThumb),
        (Ctx.Racing, "INPUTCMD_PAUSE_GAME", XboxControlTarget.Start),
        (Ctx.Racing, "INPUTCMD_ACTIVATE", XboxControlTarget.Back),
        (Ctx.Racing, "INPUTCMD_ANNA_ACTIVATE", XboxControlTarget.DPadUp),
        (Ctx.Racing, "INPUTCMD_TELEMETRY_TOGGLE", XboxControlTarget.RightThumb),
        (Ctx.RacingUi, "INPUTCMD_ANNA_ACTIVATE", XboxControlTarget.DPadUp),
        (Ctx.RacingUi, "INPUTCMD_PHOTO_MODE_TOGGLE", XboxControlTarget.DPadDown),
        (Ctx.RacingUi, "INPUTCMD_QUICKCHAT_ACTIVATE", XboxControlTarget.DPadLeft),
        (Ctx.RacingUi, "INPUTCMD_RADIO_RIGHT", XboxControlTarget.DPadRight),
        (Ctx.CameraOnly, "INPUTCMD_PAUSE_GAME", XboxControlTarget.Start),
        (Ctx.CameraOnly, "INPUTCMD_SWITCH_CAMERA", XboxControlTarget.RightShoulder),
        (Ctx.CameraOnly, "INPUTCMD_HORN", XboxControlTarget.LeftThumb),
        (Ctx.CameraOnly, "INPUTCMD_ACTIVATE", XboxControlTarget.Back),
        (Ctx.HideSeek, "INPUTCMD_HIDESEEK_PING_OR_CHASEBREAK", XboxControlTarget.RightShoulder),
        (Ctx.Ui, "INPUTCMD_PAUSE_GAME", XboxControlTarget.Start),
        (Ctx.Ui, "INPUTCMD_MULLIGAN", XboxControlTarget.Y),
        (Ctx.Ui, "INPUTCMD_PREV_CATEGORY", XboxControlTarget.LeftShoulder),
        (Ctx.Ui, "INPUTCMD_NEXT_CATEGORY", XboxControlTarget.RightShoulder),
    ];

    // UI commands that come in PRESS / RELEASE / REPEAT (/ WHILEDOWN) families.
    private static readonly (string Stem, XboxControlTarget Target, bool WhileDown)[] UiFamilies =
    [
        ("INPUTCMD_UI_OK", XboxControlTarget.A, true),
        ("INPUTCMD_UI_CANCEL", XboxControlTarget.B, true),
        ("INPUTCMD_UI_X", XboxControlTarget.X, false),
        ("INPUTCMD_UI_Y", XboxControlTarget.Y, false),
        ("INPUTCMD_UI_START", XboxControlTarget.Start, false),
        ("INPUTCMD_UI_BACK", XboxControlTarget.Back, false),
        ("INPUTCMD_UI_LBUMPER", XboxControlTarget.LeftShoulder, false),
        ("INPUTCMD_UI_RBUMPER", XboxControlTarget.RightShoulder, false),
        ("INPUTCMD_UI_UP", XboxControlTarget.DPadUp, false),
        ("INPUTCMD_UI_DOWN", XboxControlTarget.DPadDown, false),
        ("INPUTCMD_UI_LEFT", XboxControlTarget.DPadLeft, false),
        ("INPUTCMD_UI_RIGHT", XboxControlTarget.DPadRight, false),
    ];

    private static readonly (string Cmd, XboxControlTarget Target)[] UiDpadPress =
    [
        ("INPUTCMD_UI_DPAD_UP_PRESS", XboxControlTarget.DPadUp),
        ("INPUTCMD_UI_DPAD_DOWN_PRESS", XboxControlTarget.DPadDown),
        ("INPUTCMD_UI_DPAD_LEFT_PRESS", XboxControlTarget.DPadLeft),
        ("INPUTCMD_UI_DPAD_RIGHT_PRESS", XboxControlTarget.DPadRight),
    ];

    public static bool IsBindingActive(ControllerMappingProfile profile, LogicalBinding binding)
    {
        if (binding.VJoyButton is < 1 or > 32) return false;
        if (profile.SetupMode == ControllerSetupMode.TwoController
            && binding.ActionId.StartsWith("aux.", StringComparison.Ordinal))
            return false;
        if (profile.TwoControllerBrake == TwoControllerBrakeMode.CarPullAnalog
            && string.Equals(binding.ActionId, "car.pull", StringComparison.Ordinal))
            return false;
        var sideLeverIsBrake = profile.TwoControllerBrake == TwoControllerBrakeMode.CarSideLeverHold
            || (profile.TwoControllerBrake == TwoControllerBrakeMode.AuxPlaneAnalog
                && profile.SetupMode == ControllerSetupMode.TwoController);
        if (sideLeverIsBrake && string.Equals(binding.ActionId, "car.sideLever", StringComparison.Ordinal))
            return false;
        if (profile.RightKnobSinglePulseFallback
            && string.Equals(binding.ActionId, "car.rightKnob.ccw", StringComparison.Ordinal))
            return false;
        if (profile.LeftKnobSinglePulseFallback
            && string.Equals(binding.ActionId, "car.leftKnob.ccw", StringComparison.Ordinal))
            return false;
        return true;
    }

    private static int ResolveActiveTargetButton(ControllerMappingProfile profile, XboxControlTarget target, bool menu)
    {
        // Prefer crisp physical buttons & discrete paddles/levers over optical rotary knobs (especially Right Knob F),
        // preventing sticker merge jitter during steering from triggering camera switches in-game.
        string[] order = profile.SetupMode == ControllerSetupMode.TwoController
            ? (menu
                ? ["car.leftPaddle", "car.rightPaddle", "car.pull", "car.sideLever", "car.leftKnob.", "pedal.", "wheel."]
                : ["car.pull", "car.sideLever", "car.leftPaddle", "car.rightPaddle", "wheel.", "pedal."])
            : (menu
                ? ["aux.key.", "aux.", "car.leftPaddle", "car.rightPaddle", "car.pull", "car.sideLever", "pedal.", "wheel.", "car.leftKnob."]
                : ["car.pull", "car.sideLever", "car.leftPaddle", "car.rightPaddle", "aux.key.", "aux.", "wheel.", "pedal.", "car.leftKnob."]);
        var candidates = profile.Bindings
            .Where(b => IsBindingActive(profile, b) && b.XboxTarget == target)
            .ToList();
        foreach (var prefix in order)
        {
            var hit = candidates.FirstOrDefault(b => b.ActionId.StartsWith(prefix, StringComparison.Ordinal));
            if (hit is not null) return hit.VJoyButton;
        }
        return candidates.FirstOrDefault(b => !b.ActionId.StartsWith("car.rightKnob.", StringComparison.Ordinal))?.VJoyButton ?? 0;
    }

    /// <summary>
    /// Picks an active vJoy button carrying an Xbox semantic. Driving context prefers the car's own controls;
    /// menus in 3-controller mode prefer exposed Plane keys, while 2-controller mode maps onto reachable wheel &amp; pedal controls.
    /// Returns a 1-based vJoy button or 0 when no active binding in the profile maps to that semantic.
    /// </summary>
    public static int ResolveVJoyButton(ControllerMappingProfile profile, XboxControlTarget target, bool menu)
    {
        if (profile.SetupMode == ControllerSetupMode.TwoController)
        {
            var twoMap = BuildTwoControllerMap(profile);
            if (twoMap.TryGetValue((menu ? Ctx.Ui : Ctx.Racing, target), out var mapped))
                return mapped;
        }
        return ResolveActiveTargetButton(profile, target, menu);
    }

    private static int PickTwoControllerButton(
        ControllerMappingProfile profile,
        HashSet<int> usedButtons,
        XboxControlTarget fallbackTarget,
        bool menu,
        params string[] preferredActionIds)
    {
        foreach (var actionId in preferredActionIds)
        {
            var match = profile.Bindings.FirstOrDefault(b =>
                IsBindingActive(profile, b) && string.Equals(b.ActionId, actionId, StringComparison.Ordinal));
            if (match is not null && !usedButtons.Contains(match.VJoyButton))
            {
                usedButtons.Add(match.VJoyButton);
                return match.VJoyButton;
            }
        }

        if (fallbackTarget == XboxControlTarget.None)
            return 0;

        var fallback = ResolveActiveTargetButton(profile, fallbackTarget, menu);
        if (fallback > 0 && !usedButtons.Contains(fallback))
        {
            usedButtons.Add(fallback);
            return fallback;
        }

        return 0;
    }

    private static Dictionary<(Ctx Ctx, XboxControlTarget Target), int> BuildTwoControllerMap(ControllerMappingProfile profile)
    {
        var map = new Dictionary<(Ctx, XboxControlTarget), int>();

        // Racing + RacingUi are active simultaneously while driving, so they share one collision-free set.
        // Never bind optical rotary knobs (especially F right knob with sticker fallback) to SWITCH_CAMERA or TELEMETRY
        // in driving contexts — matching the user-validated Slot 1 layout so steering never triggers random camera changes.
        var driveUsed = new HashSet<int>();
        var driveStart = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.Start, false, "wheel.key.R", "wheel.key.Plus");
        var driveHandbrake = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.A, false, "car.pull", "car.sideLever", "wheel.key.A");
        var driveRewind = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.Y, false, "car.leftPaddle", "wheel.key.Y");
        var driveActivate = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.Back, false, "car.rightPaddle", "wheel.key.ZR");
        var driveAnna = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.DPadUp, false, "pedal.key.ZL", "wheel.key.Home");
        var driveHorn = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.LeftThumb, false, "pedal.key.Minus");
        var driveShiftUp = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.B, false, "wheel.key.B");
        var driveShiftDown = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.X, false, "wheel.key.X");
        var driveQuickChat = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.DPadLeft, false, "wheel.key.Y");
        var driveRadio = PickTwoControllerButton(profile, driveUsed, XboxControlTarget.DPadRight, false, "wheel.key.ZR", "wheel.key.A");

        map[(Ctx.Racing, XboxControlTarget.A)] = driveHandbrake;
        map[(Ctx.Racing, XboxControlTarget.B)] = driveShiftUp;
        map[(Ctx.Racing, XboxControlTarget.X)] = driveShiftDown;
        map[(Ctx.Racing, XboxControlTarget.Y)] = driveRewind;
        map[(Ctx.Racing, XboxControlTarget.RightShoulder)] = 0; // Unbound in 2-JC driving (use keyboard C; prevents knob jitter switching camera)
        map[(Ctx.Racing, XboxControlTarget.LeftThumb)] = driveHorn;
        map[(Ctx.Racing, XboxControlTarget.Start)] = driveStart;
        map[(Ctx.Racing, XboxControlTarget.Back)] = driveActivate;
        map[(Ctx.Racing, XboxControlTarget.DPadUp)] = driveAnna;
        map[(Ctx.Racing, XboxControlTarget.RightThumb)] = 0; // Unbound in 2-JC driving (prevents accidental telemetry popup)

        map[(Ctx.RacingUi, XboxControlTarget.DPadUp)] = driveAnna;
        map[(Ctx.RacingUi, XboxControlTarget.DPadDown)] = 0;
        map[(Ctx.RacingUi, XboxControlTarget.DPadLeft)] = driveQuickChat;
        map[(Ctx.RacingUi, XboxControlTarget.DPadRight)] = driveRadio;

        var camUsed = new HashSet<int>();
        map[(Ctx.CameraOnly, XboxControlTarget.Start)] = PickTwoControllerButton(profile, camUsed, XboxControlTarget.Start, false, "wheel.key.R", "wheel.key.Plus");
        map[(Ctx.CameraOnly, XboxControlTarget.Back)] = PickTwoControllerButton(profile, camUsed, XboxControlTarget.Back, false, "car.rightPaddle", "wheel.key.ZR");
        map[(Ctx.CameraOnly, XboxControlTarget.RightShoulder)] = 0;
        map[(Ctx.CameraOnly, XboxControlTarget.LeftThumb)] = PickTwoControllerButton(profile, camUsed, XboxControlTarget.LeftThumb, false, "pedal.key.Minus");

        var hideUsed = new HashSet<int>();
        map[(Ctx.HideSeek, XboxControlTarget.RightShoulder)] = PickTwoControllerButton(profile, hideUsed, XboxControlTarget.None, false, "car.rightKnob.cw", "car.leftKnob.cw", "car.rightPaddle");

        // Menu context: paddles & left knob map to OK / Cancel / LB / RB; F right knob is kept out of menus too.
        var uiUsed = new HashSet<int>();
        map[(Ctx.Ui, XboxControlTarget.Start)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.Start, true, "wheel.key.R", "wheel.key.Plus");
        map[(Ctx.Ui, XboxControlTarget.LeftShoulder)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.LeftShoulder, true, "car.leftKnob.ccw", "pedal.key.ZL", "wheel.key.ZR");
        map[(Ctx.Ui, XboxControlTarget.RightShoulder)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.RightShoulder, true, "car.leftKnob.cw");
        map[(Ctx.Ui, XboxControlTarget.A)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.A, true, "car.rightPaddle", "wheel.key.A");
        map[(Ctx.Ui, XboxControlTarget.B)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.B, true, "car.leftPaddle", "wheel.key.B");
        map[(Ctx.Ui, XboxControlTarget.X)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.X, true, "car.pull", "car.sideLever", "wheel.key.X");
        map[(Ctx.Ui, XboxControlTarget.Y)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.Y, true, "wheel.key.Y");
        map[(Ctx.Ui, XboxControlTarget.Back)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.Back, true, "wheel.key.ZR", "wheel.key.Home");
        map[(Ctx.Ui, XboxControlTarget.DPadUp)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.DPadUp, true, "pedal.key.ZL", "wheel.key.Plus");
        map[(Ctx.Ui, XboxControlTarget.DPadDown)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.DPadDown, true, "pedal.key.Minus");
        map[(Ctx.Ui, XboxControlTarget.DPadLeft)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.DPadLeft, true, "wheel.key.X");
        map[(Ctx.Ui, XboxControlTarget.DPadRight)] = PickTwoControllerButton(profile, uiUsed, XboxControlTarget.DPadRight, true, "wheel.key.A", "wheel.key.B");

        return map;
    }

    private static XElement BuildSlot(XElement empty, ControllerMappingProfile profile)
    {
        var slot = new XElement(empty);
        slot.SetAttributeValue("PrimaryDeviceVidPid", VJoyVidPid);
        slot.SetAttributeValue("FFBDeviceVidPid", VJoyVidPid);
        var twoControllerMap = profile.SetupMode == ControllerSetupMode.TwoController
            ? BuildTwoControllerMap(profile)
            : null;

        int ResolveForContext(Ctx kind, XboxControlTarget target, bool menu) =>
            twoControllerMap is not null && twoControllerMap.TryGetValue((kind, target), out var mapped)
                ? mapped
                : ResolveVJoyButton(profile, target, menu);

        XElement Context(string name, Ctx kind, bool menu = false)
        {
            var context = new XElement("Context", new XAttribute("Version", 3), new XAttribute("Context", name));
            foreach (var (_, cmd, target) in ButtonCommands.Where(x => x.Ctx == kind))
                Button(context, cmd, ResolveForContext(kind, target, menu));
            slot.Add(context);
            return context;
        }

        static XElement Input(string cmd, string type, int index) =>
            new("Value", new XAttribute("Key", cmd), new XElement("InputCmdLow",
                new XAttribute("VidPid", VJoyVidPid), new XAttribute("InputType", type),
                new XAttribute("Index", index), new XAttribute("IsPrimary", 1)));

        static void Button(XElement context, string cmd, int number)
        {
            if (number > 0) context.Add(Input(cmd, "Button", number - 1));
        }

        static void Axis(XElement context, string cmd, int index, bool centered)
        {
            var value = Input(cmd, "Axis", index);
            var innerDeadzone = centered ? "0.000000" : "0.050000";
            var outerDeadzone = centered ? "1.000000" : "0.950000";
            value.Element("InputCmdLow")!.Add(new XAttribute("InvertAxis", 0),
                new XAttribute("DeadzonesAroundCenter", centered ? 1 : 0),
                new XAttribute("InnerDeadzone", innerDeadzone), new XAttribute("OuterDeadzone", outerDeadzone));
            context.Add(value);
        }

        var race = Context("INPUTCONTEXT_RACING", Ctx.Racing);
        Axis(race, "INPUTCMD_STEERING", 0, true);
        Axis(race, "INPUTCMD_GAS", 1, false);
        Axis(race, "INPUTCMD_BRAKE", 5, false);
        Context("INPUTCONTEXT_RACING_UI", Ctx.RacingUi);
        Context("INPUTCONTEXT_RACING_CAMERA_ONLY", Ctx.CameraOnly);
        Context("INPUTCONTEXT_HIDE_SEEK", Ctx.HideSeek);
        var ui = Context("INPUTCONTEXT_UI", Ctx.Ui, menu: true);
        foreach (var (cmd, target) in UiDpadPress)
            Button(ui, cmd, ResolveForContext(Ctx.Ui, target, menu: true));
        foreach (var (stem, target, whileDown) in UiFamilies)
        {
            var button = ResolveForContext(Ctx.Ui, target, menu: true);
            Button(ui, stem + "_PRESS", button);
            Button(ui, stem + "_RELEASE", button);
            Button(ui, stem + "_REPEAT", button);
            if (whileDown) Button(ui, stem + "_WHILEDOWN", button);
        }
        return slot;
    }
}
