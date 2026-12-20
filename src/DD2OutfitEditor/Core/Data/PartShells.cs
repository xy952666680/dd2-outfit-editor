using System.Text;
using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 皮肤壳（Parts/&lt;cat&gt;/skin/&lt;name&gt;.pfb）里的明文路径解析。
///
/// 为什么需要它：同一个材质表名在包里可能有两份 mdf2（`Character/_kit/_equipment/...` 与
/// `Character/ch/ch28_000/_equipment/...`），按名字索引时后写覆盖前写，胜者取决于 pak 条目顺序。
/// 游戏自己不会错——它按皮肤壳里写死的路径去取。壳里那条路径是明文 UTF-16LE，直接读字符串即可，
/// 不需要 REE-Lib 的类型库（RszParser / PfbFile 那 49 MB）。
/// </summary>
public static class PartShells
{
    /// <summary>壳里的 mdf2 引用：只认路径字符集，取第一条。</summary>
    private static readonly Regex MdfRef = new(@"[A-Za-z0-9_/\.\-]{6,}\.mdf2", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>`.../Parts/&lt;cat&gt;/skin/&lt;name&gt;.pfb.&lt;ver&gt;`</summary>
    private static readonly Regex SkinShell = new(
        @"(?:^|/)Parts/(?<cat>[^/]+)/skin/(?<name>[^/]+)\.pfb\.\d+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 分类白名单。壳名在多个分类目录重复的有 0 个，但有 36 个壳的名字前缀 ≠ 所在分类
    /// （`eq20_000_00_hl_0` 在 Parts/helm/skin/ 下），所以分类只能从路径取，绝不能按名字前缀猜。
    /// </summary>
    private static readonly HashSet<string> SkinCats = new(StringComparer.OrdinalIgnoreCase)
    {
        "tops", "pants", "helm", "mantle", "facewear", "underwear",
        "head", "body", "hair", "beard", "eyebrows", "backpack",
    };

    private const string KitMarker = "/Character/_kit/_equipment/";
    private const string ChMarker = "/Character/ch/";

    /// <summary>把壳的原始字节按 UTF-16LE 解成字符，取第一条 mdf2 引用（不带版本后缀）。</summary>
    public static string? MdfPathInShell(byte[] pfb)
    {
        if (pfb == null || pfb.Length < 2) return null;
        // 壳只有几百字节，整段解码最省事；正则只认 ASCII 路径字符，二进制噪声不会混进来
        var text = Encoding.Unicode.GetString(pfb);
        var m = MdfRef.Match(text);
        return m.Success ? m.Value : null;
    }

    /// <summary>
    /// 是不是皮肤壳：`.../Parts/&lt;cat&gt;/skin/&lt;name&gt;.pfb.&lt;ver&gt;`，且 cat 在白名单里。
    /// 判据是路径本身（不是文件名）——`Parts/furmask/map/stex/Helm_900_f.pfb.18`、
    /// `Parts/helm/mesh/...`、clsp、wrap 都不是皮肤壳。
    /// </summary>
    public static bool IsSkinShellPath(string path, out string name)
    {
        name = "";
        if (string.IsNullOrEmpty(path)) return false;
        var m = SkinShell.Match(path.Replace('\\', '/'));
        if (!m.Success) return false;
        var cat = m.Groups["cat"].Value;
        if (!SkinCats.Contains(cat)) return false;
        name = m.Groups["name"].Value.ToLowerInvariant();
        return true;
    }

    /// <summary>
    /// 同名冲突时保留哪一条：`_kit` 优先于 `ch`（角色变体那份不是装备页该用的）。
    /// 两个都不满足约定就返回 a——调用方约定 a 是既有条目，于是「都不满足」等价于「不换」。
    /// </summary>
    public static string PreferKitOverCh(string a, string b)
    {
        if (a == null) return b;
        if (b == null) return a;

        var aKit = a.Contains(KitMarker, StringComparison.OrdinalIgnoreCase);
        var bKit = b.Contains(KitMarker, StringComparison.OrdinalIgnoreCase);
        if (aKit && b.Contains(ChMarker, StringComparison.OrdinalIgnoreCase)) return a;
        if (bKit && a.Contains(ChMarker, StringComparison.OrdinalIgnoreCase)) return b;
        return a;
    }
}
