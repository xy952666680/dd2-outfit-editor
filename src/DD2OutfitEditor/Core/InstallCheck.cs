namespace DD2OutfitEditor.Core;

/// <summary>一条「随包必需文件」的判定结果：<see cref="Key"/> 是排障/断言用的稳定标识（不翻译）。</summary>
public sealed record InstallItem(string Key, string Path);

/// <summary>
/// 软件完整性：随包发布的文件齐不齐。
///
/// **唯一判定处** —— 闸门只读 <see cref="Check"/> 的结果，别处不许自己 <c>File.Exists</c> 一堆资源路径
/// （路径也只经 <see cref="AppPaths"/> 算，`A15-asset-roots` 守着）。
///
/// 判据只有一条：**文件在 + 长度 &gt; 0**。不校验哈希（重解压 / 升级后字节本来就会变），
/// 也不解压任何东西 —— 这一步要能在首帧渲染之前跑完（8 次 <c>File.Exists</c>，毫秒级）。
///
/// 只查「运行期真的要用」的那几件：`dd2_probe.lua`（捏人侧采集）不在清单里 ——
/// 程序不装它、也没有任何代码读它的产物，它是「要重新采集体型数据时才手工装」的工具。
/// </summary>
public static class InstallCheck
{
    /// 必需文件。顺序 = 闸门上的列出顺序（也方便排障时按名单对）。
    private static readonly (string Key, string Path)[] Required =
    [
        ("pathlist", FileIn(AppPaths.PathListDir, "dd2.list.gz")),
        ("probe", FileIn(AppPaths.ProbeDir, "autorun", "dd2_outfit_probe.lua")),
        ("rsz", FileIn(AppPaths.RszDir, "rsz_template.json.gz")),
        ("tpl-mesh", FileIn(AppPaths.PfbTemplateDir, "mesh.pfb")),
        ("tpl-skin", FileIn(AppPaths.PfbTemplateDir, "skin.pfb")),
        ("tpl-chain", FileIn(AppPaths.PfbTemplateDir, "chain.pfb")),
        ("tpl-clsp", FileIn(AppPaths.PfbTemplateDir, "clsp.pfb")),
        ("lang-en", FileIn(AppPaths.LangDir, "en.json")),
    ];

    private static string FileIn(string dir, params string[] parts)
    {
        foreach (var p in parts) dir = Path.Combine(dir, p);
        return dir;
    }

    /// <summary>缺哪些文件（空 = 完整）。</summary>
    /// <param name="rootDir">只为测试注入一个假的安装根目录；生产传 null = exe 所在目录。</param>
    public static IReadOnlyList<InstallItem> Check(string? rootDir = null)
    {
        var missing = new List<InstallItem>();
        foreach (var (key, path) in Required)
        {
            var p = rootDir is null ? path : Path.Combine(rootDir, Path.GetRelativePath(AppPaths.BaseDir, path));
            if (File.Exists(p) && new FileInfo(p).Length > 0) continue;
            missing.Add(new InstallItem(key, p));
        }
        return missing;
    }
}
