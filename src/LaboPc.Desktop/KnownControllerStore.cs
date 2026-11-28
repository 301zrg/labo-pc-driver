using System.IO;
using System.Text;
using System.Text.Json;
using LaboPc.JoyCon;

namespace LaboPc.Desktop;

public sealed record KnownControllerEntry(
    string Mac,
    string HardwareTag,
    JoyConSide Side,
    string LastRole,
    string? BodyColorName = null,
    string? BodyColorHex = null);

public sealed class KnownControllerStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public List<KnownControllerEntry> Entries { get; set; } = [];

    public static KnownControllerStore LoadOrDefault(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<KnownControllerStore>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
                if (loaded is not null) return loaded;
            }
        }
        catch { }
        return new KnownControllerStore();
    }

    public void Save(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
        }
        catch { }
    }

    public KnownControllerEntry? Match(JoyConDevice dev)
    {
        if (!string.IsNullOrEmpty(dev.SerialOrMac))
        {
            var byMac = Entries.FirstOrDefault(e => string.Equals(e.Mac, dev.SerialOrMac, StringComparison.OrdinalIgnoreCase));
            if (byMac is not null) return byMac;
        }
        if (!string.IsNullOrEmpty(dev.HardwareTag))
        {
            var byTag = Entries.FirstOrDefault(e => e.Side == dev.Side
                && !string.IsNullOrEmpty(e.HardwareTag)
                && string.Equals(e.HardwareTag, dev.HardwareTag, StringComparison.OrdinalIgnoreCase));
            if (byTag is not null) return byTag;
        }
        return null;
    }

    public void Remember(JoyConDevice dev, string? mac, string role, string? colorName, string? colorHex)
    {
        var normMac = (mac ?? dev.SerialOrMac ?? "").Replace(":", "").Trim().ToUpperInvariant();
        var hwTag = (dev.HardwareTag ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(normMac) && string.IsNullOrEmpty(hwTag)) return;

        var existingIdx = Entries.FindIndex(e =>
            (!string.IsNullOrEmpty(normMac) && string.Equals(e.Mac, normMac, StringComparison.OrdinalIgnoreCase))
            || (e.Side == dev.Side && !string.IsNullOrEmpty(hwTag) && string.Equals(e.HardwareTag, hwTag, StringComparison.OrdinalIgnoreCase)));

        var prev = existingIdx >= 0 ? Entries[existingIdx] : null;
        var updated = new KnownControllerEntry(
            !string.IsNullOrEmpty(normMac) ? normMac : (prev?.Mac ?? ""),
            !string.IsNullOrEmpty(hwTag) ? hwTag : (prev?.HardwareTag ?? ""),
            dev.Side,
            role,
            colorName ?? prev?.BodyColorName,
            colorHex ?? prev?.BodyColorHex);

        if (existingIdx >= 0) Entries[existingIdx] = updated;
        else Entries.Add(updated);
    }

    public static string RoleBadge(string role, bool english = false) => role switch
    {
        "wheel" => english ? "wheel Car Wheel" : "wheel 汽车方向盘",
        "pedal" => english ? "pedal Foot Pedal" : "pedal 脚踏板",
        "aux" => english ? "aux Plane Console" : "aux 飞机摇杆",
        _ => role
    };

    public static byte LedMaskForRole(string role) => role switch
    {
        "wheel" => 0x01, // 1号灯 ●○○○
        "pedal" => 0x02, // 2号灯 ○●○○
        "aux" => 0x04,   // 3号灯 ○○●○
        _ => 0x08        // 4号灯 ○○○●
    };

    public static string LedTextForRole(string role, bool english = false) => role switch
    {
        "wheel" => english ? "LED1 ●○○○" : "1号灯 ●○○○",
        "pedal" => english ? "LED2 ○●○○" : "2号灯 ○●○○",
        "aux" => english ? "LED3 ○○●○" : "3号灯 ○○●○",
        _ => english ? "LED4 ○○○●" : "4号灯 ○○○●"
    };
}
