using System.Globalization;
using Microsoft.Win32;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 自动选界面语言。
///
/// 顺序：Steam 界面语言 → Windows 显示语言 → 英文。
/// 只挑「有语言包文件」的那种，没有就回落英文（英文永远在）。
///
/// 龙之信条 2 官方支持 14 种语言（Steam 商店页）：
/// English / French / Italian / German / Spanish-Spain / Arabic / Spanish-LatAm /
/// Portuguese-Brazil / Russian / Simplified Chinese / Traditional Chinese / Japanese /
/// Korean / Polish。
/// 我们目前只带 简体中文 / English / 日本語 三个语言包（Language/ 下有哪个 json 就能选哪个，没有的回落英文）；
/// 以后给某个语言补了 Language/xx.json，自动生效，不用改这里。
/// </summary>
public static class LanguageDetect
{
    /// <summary>Steam 的 language 值 → 我们的语言包代码。</summary>
    private static readonly Dictionary<string, string> SteamMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["schinese"] = "zh-CN",
        ["tchinese"] = "zh-TW",   // 繁体没带语言包 → EnsurePack 落回英文
        ["japanese"] = "ja",
        ["english"] = "en",
        // 下面是游戏支持、但我们还没做语言包的：显式写出来，落到英文
        ["koreana"] = "en",
        ["french"] = "en",
        ["italian"] = "en",
        ["german"] = "en",
        ["spanish"] = "en",
        ["latam"] = "en",
        ["brazilian"] = "en",
        ["russian"] = "en",
        ["arabic"] = "en",
        ["polish"] = "en",
    };

    /// <summary>返回要用的语言代码（一定是磁盘上存在语言包的那种），并说明依据。</summary>
    public static (string Lang, string Why) Pick()
    {
        var steam = SteamLanguage();
        if (!string.IsNullOrEmpty(steam))
        {
            var mapped = SteamMap.TryGetValue(steam, out var m) ? m : "en";
            var ok = EnsurePack(mapped);
            return (ok, $"Steam 语言 {steam} → {ok}");
        }

        var culture = CultureInfo.CurrentUICulture;
        var byCulture = MapCulture(culture);
        var final = EnsurePack(byCulture);
        return (final, $"系统语言 {culture.Name} → {final}");
    }

    private static string MapCulture(CultureInfo c)
    {
        var name = c.Name.ToLowerInvariant();
        var two = c.TwoLetterISOLanguageName.ToLowerInvariant();
        if (two == "zh")
            return name.Contains("tw") || name.Contains("hk") || name.Contains("hant") ? "zh-TW" : "zh-CN";
        if (two == "ja") return "ja";
        if (two == "en") return "en";
        return name switch
        {
            "ko" or "ko-kr" => "en",
            _ => "en",
        };
    }

    /// <summary>语言包不在就回落英文；英文也不在就把传入值原样返回（调用方拿不到文件时会显示键名）。</summary>
    private static string EnsurePack(string lang)
    {
        // 路径口径只在 Localizer.IsAvailable 一处（AppPaths.LangDir），别在这里再拼一次 "Language"
        if (Localizer.IsAvailable(lang)) return lang;
        if (Localizer.IsAvailable("en")) return "en";
        return lang;
    }

    private static string? SteamLanguage()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("language") as string;
        }
        catch { return null; }
    }
}
