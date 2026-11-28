namespace LaboPc.JoyCon;

public static class JoyConButtons
{
    public const uint R = 0x40;
    public const uint ZR = 0x80;
    public static string Describe(uint bits, JoyConSide side)
    {
        var names = new List<string>();
        var buttons = side == JoyConSide.Right
            ? new (uint Mask, string Name)[] { (1, "Y"), (2, "X"), (4, "B"), (8, "A"),
                (0x10, "SR"), (0x20, "SL"), (R, "R"), (ZR, "ZR"),
                (0x200, "+"), (0x400, "摇杆"), (0x1000, "HOME") }
            : new (uint Mask, string Name)[] { (0x10000, "下"), (0x20000, "上"), (0x40000, "右"),
                (0x80000, "左"), (0x100000, "SR"), (0x200000, "SL"),
                (0x400000, "L"), (0x800000, "ZL"), (0x100, "-"), (0x800, "摇杆"), (0x2000, "截图") };
        foreach (var button in buttons) if ((bits & button.Mask) != 0) names.Add(button.Name);
        return names.Count == 0 ? "全部松开" : string.Join(" + ", names);
    }
}
