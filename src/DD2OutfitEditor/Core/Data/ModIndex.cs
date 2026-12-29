using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 「被 MOD 影响过的样式」统计。
///
/// 影响来源有两类，按「样式|性别」去重后计数：
/// 1. MME JSON —— reframework/data/MeshModEnabler/database 下的条目
/// 2. 散文件 —— 游戏目录 natives/ 下覆盖了游戏资源的文件（改名/替换的装备贴图、网格等）
///
/// 散文件的命名规律（RE Engine 装备资源）：
///   tops_313_am_f_mskm.tex / helm_001_m_mskm.tex / facewear_000_f.tex
///   → 分类 + 编号 + 部位 + 性别
/// 所以用「分类_数字」定位样式，再用紧随其后的 _f / _m 定性别。
/// </summary>
public static class ModIndex
{
    private static readonly Regex LooseEquipment = new(
        @"(?:^|/)(tops|pants|helm|mantle|facewear|underwear|backpack)_(\d{1,4})_",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LooseGender = new(
        @"_(f|m)(?=[_.])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(15);

    private static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tops"] = "Tops", ["pants"] = "Pants", ["helm"] = "Helm", ["mantle"] = "Mantle",
        ["facewear"] = "Facewear", ["underwear"] = "Underwear", ["backpack"] = "Backpack",
    };

    /// <summary>结构文件后缀：换了它才算「改了装备本身」，要锁编辑。</summary>
    private static readonly string[] StructuralExt = [".mesh", ".mdf2"];

    /// <summary>徽标用的总数：JSON + 贴图 + 结构，按样式去重。</summary>
    public static int Count(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return 0;
        return Get(gameDir).Count;
    }

    /// <summary>详细拆分：(贴图件数, 结构件数, JSON 件数, 去重合计)。与 <see cref="Count"/> 共用同一份 15s 缓存。</summary>
    public static (int Tex, int Struct, int Json, int Total) Breakdown(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return (0, 0, 0, 0);
        return Get(gameDir).Breakdown;
    }

    private sealed record CacheEntry(DateTime At, int Count, (int Tex, int Struct, int Json, int Total) Breakdown);

    private static CacheEntry Get(string gameDir)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(gameDir, out var hit) && DateTime.UtcNow - hit.At < Ttl) return hit;
        }

        var json = MinecraftKeys(gameDir);
        var (tex, structKeys) = LooseSplit(gameDir);
        var union = new HashSet<string>(json, StringComparer.Ordinal);
        union.UnionWith(tex);
        union.UnionWith(structKeys);
        var entry = new CacheEntry(DateTime.UtcNow, union.Count, (tex.Count, structKeys.Count, json.Count, union.Count));
        lock (Gate) Cache[gameDir] = entry;
        return entry;
    }

    /// <summary>锁定用的集合：MME JSON + 结构文件替换（贴图不锁）。</summary>
    public static HashSet<string> LockKeys(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return new(StringComparer.Ordinal);
        var set = MinecraftKeys(gameDir);
        set.UnionWith(LooseSplit(gameDir).Struct);
        return set;
    }

    public static void Invalidate()
    {
        lock (Gate) Cache.Clear();
    }

    /// <summary>受影响的「样式|性别」集合（MME JSON ∪ natives 散文件）；锁定态直接用这一份。</summary>
    public static HashSet<string> AffectedKeys(string? gameDir)
        => string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)
            ? new HashSet<string>(StringComparer.Ordinal)
            : Keys(gameDir);

    private static HashSet<string> Keys(string? gameDir)
    {
        var set = MinecraftKeys(gameDir!);
        var (tex, structKeys) = LooseSplit(gameDir!);
        set.UnionWith(tex);
        set.UnionWith(structKeys);
        return set;
    }

    /// <summary>MME JSON 影响的样式：与锁定态用同一套映射，保证「锁定 = 计入」。</summary>
    private static HashSet<string> MinecraftKeys(string gameDir)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in MmeDb.Scan(gameDir))
        {
            var gender = entry.gender.ToLowerInvariant() switch
            {
                "female" or "f" => "F",
                "male" or "m" => "M",
                _ => "",
            };
            if (gender.Length == 0 || string.IsNullOrEmpty(entry.style)) continue;
            set.Add(entry.style + "|" + gender);
        }
        return set;
    }

    /// <summary>散文件按「贴图 / 结构」拆开，都按样式|性别去重。</summary>
    private static (HashSet<string> Tex, HashSet<string> Struct) LooseSplit(string gameDir)
    {
        var tex = new HashSet<string>(StringComparer.Ordinal);
        var structKeys = new HashSet<string>(StringComparer.Ordinal);
        var natives = Path.Combine(gameDir, "natives");
        if (!Directory.Exists(natives)) return (tex, structKeys);

        foreach (var file in Directory.EnumerateFiles(natives, "*", SearchOption.AllDirectories))
        {
            var p = file.Replace('\\', '/');
            var m = LooseEquipment.Match(p);
            if (!m.Success) continue;

            var cat = Categories.TryGetValue(m.Groups[1].Value, out var c) ? c : m.Groups[1].Value;
            var num = int.TryParse(m.Groups[2].Value, out var n) ? n : 0;
            var style = cat + "_" + num.ToString("D3");

            var name = Path.GetFileName(p);
            var g = LooseGender.Match(name);
            if (!g.Success) continue;
            var key = style + "|" + g.Groups[1].Value.ToUpperInvariant();

            // 真扩展名可能是 .mesh.1234 这种，取倒数第二段
            var segs = name.Split('.');
            var ext = segs.Length >= 2 ? "." + segs[^2].ToLowerInvariant() : "";
            if (StructuralExt.Contains(ext)) structKeys.Add(key);
            else tex.Add(key);
        }
        return (tex, structKeys);
    }

}
