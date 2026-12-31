using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>读取 exe 外 Language/*.json 的界面文案；语言切换通过事件通知组件即时重绘。</summary>
public sealed class Localizer
{
    /// <summary>游戏官方支持的 14 种语言（Steam 商店页）。哪些能选只看 Language/&lt;code&gt;.json 在不在（没有 _enabled 开关）。</summary>
    public static readonly string[] AllLanguages =
    [
        "zh-CN", "en", "ja", "zh-TW", "ko", "fr", "it", "de",
        "es-ES", "es-419", "pt-BR", "ru", "pl", "ar",
    ];

    private static readonly object LoadLock = new();
    private static readonly Regex PlaceholderPattern = new(@"{([A-Za-z_][A-Za-z0-9_]*)}", RegexOptions.Compiled);

    private readonly AppHost _host;
    private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _fallback = new(StringComparer.Ordinal);   // en（缺键回落）
    private readonly Dictionary<string, string> _formats = new(StringComparer.Ordinal);
    private string _lang;
    private (DateTime mtime, long len) _stampLang;
    private (DateTime mtime, long len) _stampCanon;
    private long _lastCheckTicks;

    public Localizer(AppHost host)
    {
        _host = host;
        _lang = NormalizeLanguage(host.Settings.Lang);
        Reload(_lang);
    }

    public event Action? Changed;

    public string CurrentLanguage => _lang;

    /// <summary>语言在界面上的显示名（原生写法，不翻译）。</summary>
    public static string LangName(string code) => code switch
    {
        "zh-CN" => "简体中文",
        "zh-TW" => "繁體中文",
        "en" => "English",
        "ja" => "日本語",
        "ko" => "한국어",
        "fr" => "Français",
        "it" => "Italiano",
        "de" => "Deutsch",
        "es-ES" => "Español",
        "es-419" => "Español (LatAm)",
        "pt-BR" => "Português (BR)",
        "ru" => "Русский",
        "pl" => "Polski",
        "ar" => "العربية",
        _ => code,
    };

    /// <summary>这个语言能不能选：只看 Language/&lt;code&gt;.json 在不在。</summary>
    public static bool IsAvailable(string code) => File.Exists(Path.Combine(AppPaths.LangDir, code + ".json"));

    public string this[string key] => T(key);

    public string T(string key)
    {
        MaybeReload();
        lock (LoadLock)
        {
            if (_text.TryGetValue(key, out var value) && value.Length > 0) return value;
            if (_fallback.TryGetValue(key, out var fallback) && fallback.Length > 0) return fallback;
            return key;
        }
    }

    public string T(string key, params object?[] args)
    {
        if (args.Length == 0) return T(key);
        MaybeReload();

        string text;
        string format;
        lock (LoadLock)
        {
            if (!_text.TryGetValue(key, out var raw))
            {
                if (!_fallback.TryGetValue(key, out raw)) return key;
            }
            text = raw;
            format = _formats.TryGetValue(key, out var mapped) ? mapped : raw;
        }

        try
        {
            return string.Format(CultureInfo.InvariantCulture, format, args);
        }
        catch (FormatException)
        {
            return text;
        }
    }

    public bool Has(string key)
    {
        lock (LoadLock)
        {
            return _text.ContainsKey(key);
        }
    }

    public void SetLanguage(string? lang)
    {
        var next = NormalizeLanguage(lang);
        if (string.Equals(next, _lang, StringComparison.Ordinal)) return;

        Reload(next);
        _lang = next;
        _host.UpdateSettings(s => s.Lang = next);
        Changed?.Invoke();
    }

    /// <summary>把 JS 返回的短错误码翻译成当前语言；未知错误保留原文。</summary>
    public string ErrorText(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return T("viewer.previewFailed");
        return code switch
        {
            "mesh_not_found" => T("viewer.meshMissing"),
            "no_visible_parts" => T("viewer.noVisible"),
            "canvas_missing" => T("viewer.notLoaded"),
            _ => T("viewer.previewFailedDetail", code),
        };
    }

    /// <summary>Core 返回的短错误码（<c>err.&lt;code&gt;</c> / <c>pack.err.&lt;code&gt;</c> 等）→ 当前语言；没有键（已是可读文本 / 系统异常）原样返回。</summary>
    public string ErrorKey(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "";
        return Has("err." + code) ? T("err." + code) : code;
    }

    /// <summary>异常 → 界面可显示的文案：<see cref="UserError"/> 查 <c>err.&lt;code&gt;</c>（带 Detail 参数），其余原样 Message（IO 等系统消息本来就随系统语言）。</summary>
    public string ExceptionText(Exception? e)
    {
        if (e == null) return T("common.unknownError");
        if (e is UserError u)
        {
            var key = "err." + u.Code;
            if (!Has(key)) return u.Message;
            return u.Args.Length == 0 ? T(key) : T(key, u.Args);
        }
        return e.Message;
    }

    private static string NormalizeLanguage(string? lang)
    {
        if (!string.IsNullOrWhiteSpace(lang))
        {
            var hit = AllLanguages.FirstOrDefault(x => string.Equals(x, lang, StringComparison.OrdinalIgnoreCase));
            if (hit != null && IsAvailable(hit)) return hit;
        }
        if (IsAvailable("en")) return "en";
        return IsAvailable("zh-CN") ? "zh-CN" : "en";
    }

    private void Reload(string lang)
    {
        var values = LoadLanguage(lang);
        var canonical = string.Equals(lang, "zh-CN", StringComparison.Ordinal)
            ? values
            : (IsAvailable("zh-CN") ? LoadLanguage("zh-CN") : LoadLanguage("en"));
        var fallback = string.Equals(lang, "en", StringComparison.Ordinal)
            ? values
            : LoadLanguage("en");
        var formats = BuildFormats(values, canonical);

        lock (LoadLock)
        {
            _text.Clear();
            foreach (var (key, value) in values) _text[key] = value;
            _fallback.Clear();
            foreach (var (key, value) in fallback) _fallback[key] = value;
            _formats.Clear();
            foreach (var (key, value) in formats) _formats[key] = value;
        }

        _stampLang = Stamp(lang + ".json");
        _stampCanon = Stamp("zh-CN.json");
    }

    /// <summary>语言包热重载：最多每秒查一次文件时间戳，改了就重读（下次渲染即生效）。</summary>
    private void MaybeReload()
    {
        var now = Environment.TickCount64;
        if (now - _lastCheckTicks < 1000) return;
        _lastCheckTicks = now;

        var lang = _lang;
        if (Stamp(lang + ".json") == _stampLang && Stamp("zh-CN.json") == _stampCanon) return;

        try
        {
            Reload(lang);
            AppPaths.Log("Language pack hot-reloaded: " + lang);
        }
        catch (Exception e)
        {
            AppPaths.Log("Language pack hot-reload failed: " + e.Message);
        }
    }

    private static (DateTime mtime, long len) Stamp(string file)
    {
        try
        {
            var info = new FileInfo(Path.Combine(AppPaths.LangDir, file));
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (DateTime.MinValue, -1);
        }
        catch
        {
            return (DateTime.MinValue, -1);
        }
    }

    private static Dictionary<string, string> LoadLanguage(string lang)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var path = Path.Combine(AppPaths.LangDir, lang + ".json");
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                Flatten(document.RootElement, "", values, skipMeta: true);
            }
            else
            {
                AppPaths.Log("Language pack missing: " + path);
            }
        }
        catch (Exception e)
        {
            AppPaths.Log("Reading language pack failed: " + lang + " / " + e.Message);
        }

        return values;
    }

    /// <summary>Map {name} placeholders to {0}/{1} in zh-CN order so reordered translations stay aligned.</summary>
    private static Dictionary<string, string> BuildFormats(
        Dictionary<string, string> values,
        Dictionary<string, string> canonical)
    {
        var formats = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, raw) in values)
        {
            if (!raw.Contains('{')) continue;

            var source = canonical.TryGetValue(key, out var template) ? template : raw;
            var names = new List<string>();
            foreach (Match match in PlaceholderPattern.Matches(source))
            {
                var name = match.Groups[1].Value;
                if (!names.Contains(name)) names.Add(name);
            }
            if (names.Count == 0) continue;

            var rewritten = PlaceholderPattern.Replace(raw, match =>
            {
                var index = names.IndexOf(match.Groups[1].Value);
                return index >= 0
                    ? "{" + index.ToString(CultureInfo.InvariantCulture) + "}"
                    : match.Value;
            });
            if (!string.Equals(rewritten, raw, StringComparison.Ordinal))
                formats[key] = rewritten;
        }

        return formats;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> target, bool skipMeta = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    // "_enabled" 这类下划线开头的是元数据，不当作界面文案
                    if (skipMeta && prefix.Length == 0 && property.Name.StartsWith('_')) continue;
                    var key = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
                    Flatten(property.Value, key, target, skipMeta);
                }
                break;
            case JsonValueKind.String:
                target[prefix] = element.GetString() ?? "";
                break;
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                target[prefix] = element.GetRawText();
                break;
        }
    }
}
