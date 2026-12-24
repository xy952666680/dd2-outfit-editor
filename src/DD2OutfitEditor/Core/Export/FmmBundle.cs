using System.Text;

namespace DD2OutfitEditor.Core;

/// <summary>
/// FMM 直装包的结构：**每个条目都是 zip 顶层的一个文件夹**，分组只靠 <c>NameAsBundle</c> 表达。
/// 没有根条目文件夹（旧版那个 <c>DD2OE/modinfo.ini</c> 已删）：MOD 名 = 用户在导出弹窗里填的名字，
/// 写进每一条 modinfo.ini 的 <c>NameAsBundle=</c>，FMM 据此把这几条归成一个 bundle；
/// zip 文件名也就是这个 MOD 名（<c>Packer.PackBinary</c> 的 name 同一个值）。
///
/// <code>
/// a0.Scripts/modinfo.ini                Name=a0.Scripts                  NameAsBundle=&lt;MOD名&gt;
/// a1.[003] pants_003 F/modinfo.ini      Name=a1.[003] pants_003 F        NameAsBundle=&lt;MOD名&gt;
/// b0.Assets/modinfo.ini                 Name=b0.Assets                   NameAsBundle=&lt;MOD名&gt;
/// b1.[9004] pants_9004_wl_f/modinfo.ini Name=b1.[9004] pants_9004_wl_f   NameAsBundle=&lt;MOD名&gt;
/// </code>
///
/// FMM 里看到的形状（bundle 名 = MOD 名）：
/// <code>
/// &lt;MOD名&gt;
///   ├ a0.Scripts        （标签）
///   ├ a1.[003] pants_003 F
///   ├ a1.[004] pants_004 F
///   ├ b0.Assets         （标签）
///   ├ b1.[9004] pants_9004_wl_f
///   └ b1.[9005] …
/// </code>
/// 文件夹一律 ASCII，且 <c>Name=</c> 与文件夹名一致；显示顺序按文件夹名字母序，
/// 所以前缀取 a0. &lt; a1. &lt; b0. &lt; b1.。子项**不能**塞进某个父目录——FMM 只扫一层。
/// </summary>
public static class FmmBundle
{
    /// <summary>默认 MOD 名（导出弹窗里没改时的 NameAsBundle 值 / zip 包名）。唯一一份默认值。</summary>
    public const string DefaultName = "DD2OE";

    /// <summary>
    /// 分组标签的文件夹名（也是 Name）。FMM 按**文件夹名**升序排（实测截图），
    /// 所以顺序靠前缀压：a0.Scripts → a1.&lt;脚本&gt; → b0.Assets → b1.&lt;资产&gt;。
    /// </summary>
    public const string ScriptsFolder = "a0.Scripts";
    public const string AssetsFolder = "b0.Assets";
    public const string ScriptsPrefix = "a1.";
    public const string AssetsPrefix = "b1.";
    public const string ScriptsTitle = "Scripts";
    public const string AssetsTitle = "Assets";
    /// <summary>NPC 预设条目（顶层文件夹，单条）：写回后的整张 <c>EditDataTable_Npc.user.3</c>（松散覆盖）。带 C0. 前缀排在 a*/b* 之后。</summary>
    public const string NpcFolder = "C0.NpcPresets";

    /// <summary>条目在 FMM 里显示的名字（也等于它的文件夹名）：<c>a1.[006] pants_006 F</c>。</summary>
    public static string ItemName(bool script, string title) => (script ? ScriptsPrefix : AssetsPrefix) + title;

    /// <summary>条目文件夹名（与 Name 一致，顶层同级）：<c>a1.[006] pants_006 F</c>。</summary>
    public static string ItemFolder(bool script, string title) => ItemName(script, title);

    /// <summary>标签文件夹名（顶层同级）：<c>a0.Scripts</c> / <c>b0.Assets</c>。</summary>
    public static string LabelFolder(bool script) => script ? ScriptsFolder : AssetsFolder;

    /// <summary>MOD 名允许的字符集：英文、数字、空格、`_` `-` `.`（FMM 与 zip 文件名都只认 ASCII）。</summary>
    public static bool IsValidName(string? modName)
    {
        var name = (modName ?? "").Trim();
        if (name.Length == 0) return false;
        foreach (var ch in name)
            if (ch is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or ' ' or '_' or '-' or '.'))
                return false;
        return true;
    }

    /// <summary>
    /// MOD 名的归一：只去首尾空白、空就回落到 <see cref="DefaultName"/>；
    /// **不替用户剔字符**（用户口径：不许静默删除，非法字符要在界面上给提示让他自己改）。
    /// 合法性由 <see cref="IsValidName"/> 判，导出入口（`NewAssetState.Pack`）拦 `bad_mod_name`。
    /// </summary>
    public static string NormalizeName(string? modName)
    {
        var name = (modName ?? "").Trim();
        return name.Length == 0 ? DefaultName : name;
    }

    /// <summary>
    /// modinfo.ini 的正文。FMM 用 <c>NameAsBundle</c> 把若干顶层条目归成一个 bundle（= MOD 名）；
    /// 不再写 <c>AddonFor</c>（没有父条目了 —— 那棵树本来就是靠根条目 DD2OE 建的）。
    /// </summary>
    public static string ModInfoText(string name, string bundleName, string description) =>
        "Name=" + name + "\r\n" +
        "Version=1.0\r\n" +
        "Author=DD2 Outfit Editor\r\n" +
        "NameAsBundle=" + NormalizeName(bundleName) + "\r\n" +
        "Description=" + description.Replace("\r", " ").Replace("\n", " ") + "\r\n";

    /// <summary>
    /// 一个开关项：<paramref name="Number"/> 决定同组内的先后（样式编号 / 资产编号），
    /// <paramref name="Id"/> 只用来拼文件夹名（ASCII、唯一），<paramref name="Title"/> 是 FMM 里显示的名字。
    /// </summary>
    public sealed record BundleItem(int Number, string Id, string Title, string Description, IReadOnlyList<(string Path, byte[] Bytes)> Files);

    /// <summary>
    /// 拼出整包：<c>a0.Scripts</c> 标签、<c>a1.&lt;脚本&gt;</c> 条目、<c>b0.Assets</c> 标签、<c>b1.&lt;资产&gt;</c> 条目，
    /// 以及（给了 <paramref name="npcTable"/> 时）<c>C0.NpcPresets</c> 单条（<c>modinfo.ini</c> + 整张 NPC 表）；
    /// 全部是 zip 顶层文件夹（没有根条目文件夹），每条 modinfo.ini 都带 <c>NameAsBundle=&lt;MOD名&gt;</c>。
    /// 全空时返回空列表（调用方据此报「没有东西可打包」）。
    /// </summary>
    public static IReadOnlyList<PackBinFile> Build(
        IEnumerable<BundleItem> scripts,
        IEnumerable<BundleItem> assets,
        string? modName = null,
        byte[]? npcTable = null)
    {
        var bundle = NormalizeName(modName);
        var scriptList = scripts.OrderBy(i => i.Number).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        var assetList = assets.OrderBy(i => i.Number).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        var hasNpc = npcTable is { Length: > 0 };
        var files = new List<PackBinFile>();
        if (scriptList.Count == 0 && assetList.Count == 0 && !hasNpc) return files;

        AddGroup(files, ScriptsFolder, ScriptsTitle, scriptList, script: true, bundle);
        AddGroup(files, AssetsFolder, AssetsTitle, assetList, script: false, bundle);
        if (hasNpc)
        {
            // NPC 是一张总表：不管选了几个 NPC，包里都只有这一条（写回后的整表）
            files.Add(new PackBinFile(NpcFolder, "modinfo.ini",
                Encoding.UTF8.GetBytes(ModInfoText(NpcFolder, bundle, "NPC preset table override."))));
            files.Add(new PackBinFile(NpcFolder, NpcTable.TablePath, npcTable!));
        }
        return files;
    }

    private static void AddGroup(List<PackBinFile> files, string labelFolder, string title, IReadOnlyList<BundleItem> items, bool script, string bundle)
    {
        if (items.Count == 0) return;
        files.Add(new PackBinFile(LabelFolder(script), "modinfo.ini",
            Encoding.UTF8.GetBytes(ModInfoText(script ? ScriptsFolder : AssetsFolder, bundle, title + " group."))));
        foreach (var item in items)
        {
            // Name= 与文件夹名一致（含 a1./b1. 前缀），显示顺序靠这个前缀；分组靠 NameAsBundle=<MOD名>
            var dir = ItemFolder(script, item.Title);
            files.Add(new PackBinFile(dir, "modinfo.ini",
                Encoding.UTF8.GetBytes(ModInfoText(ItemName(script, item.Title), bundle, item.Description))));
            foreach (var (path, bytes) in item.Files) files.Add(new PackBinFile(dir, path, bytes));
        }
    }
}
