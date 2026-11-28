using System.Globalization;

namespace LaboPc.Desktop;

public enum UiLang
{
    Zh = 0,
    En = 1
}

public static class UiLocalizer
{
    public static UiLang DetectDefaultLanguage()
    {
        var iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.Equals(iso, "zh", StringComparison.OrdinalIgnoreCase) ? UiLang.Zh : UiLang.En;
    }

    public static UiLang ParseLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return DetectDefaultLanguage();
        var norm = code.Trim();
        if (norm.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return UiLang.En;
        if (norm.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return UiLang.Zh;
        return DetectDefaultLanguage();
    }

    public static string ToCode(UiLang lang) => lang == UiLang.En ? "en" : "zh";

    public static string? TranslateColor(string? colorName, bool english)
    {
        if (string.IsNullOrWhiteSpace(colorName) || !english) return colorName;
        return colorName switch
        {
            "白色" => "White",
            "深灰" => "Dark Gray",
            "灰色" => "Gray",
            "霓虹红" => "Neon Red",
            "电光橙" => "Neon Orange",
            "电光黄" => "Neon Yellow",
            "霓虹绿" => "Neon Green",
            "电光蓝" => "Neon Blue",
            "电光紫" => "Neon Purple",
            "霓虹粉" => "Neon Pink",
            _ => colorName
        };
    }

    public static string TranslateSide(string side, bool english)
    {
        if (english) return side;
        return side switch
        {
            "Left" => "左手柄 (L)",
            "Right" => "右手柄 (R)",
            _ => side
        };
    }
}
