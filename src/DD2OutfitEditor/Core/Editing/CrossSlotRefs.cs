using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 保存期「跨槽网格引用」的纯规则（不碰磁盘 / 资产）：
/// 行分类 + 部件键 → 目标槽（分类 + 部位），以及槽位数组里「换成目标槽资产」的改写口径。
/// 资产本身（建 / 复用 / 回滚）在 Web 层 <c>CrossSlotService</c>，由 <see cref="WorkspaceState.CrossSlotResolver"/> 注入。
/// </summary>
public static class CrossSlotRefs
{
    /// <summary>样式行的部件键（am/bd/bt/wb/lg/wl/one…）→ 目标槽的部位段（<c>one</c> = 整件、部位为 null）。</summary>
    public static string? PartOf(string part) =>
        string.IsNullOrEmpty(part) || part == "one" ? null : part;

    /// <summary>行分类 + 部件键 → 目标槽（小写分类 + 部位）；分类不认识返回 null。</summary>
    public static (string Category, string? Part)? TargetSlot(string? rowCategory, string part)
    {
        var category = NewAssetService.AssetCategoryOf(rowCategory);
        return category == null ? null : (category, PartOf(part));
    }

    /// <summary>一个部位里要查跨槽引用的两个网格槽：0 = 主件，2 = 子件（1 / 3 是它们的 Skin 槽）。</summary>
    public static readonly int[] MeshSlots = [0, 2];

    /// <summary>
    /// 这个网格槽当前选的材质表名（材质槽 = 网格槽 + 1；空 / `"0"` / `"U"` 返回 null，名字解析不到也回 null）。
    /// 跨槽保存建资产时按它打包 mdf 副本 —— 改写槽位后 Skin 槽会变成资产 id，手选材质全靠这一步保住。
    /// </summary>
    public static string? MaterialNameOf(PartSlots slots, int meshSlot, Func<string, string?> nameOf)
    {
        var raw = slots[meshSlot + 1]?.Trim();
        if (string.IsNullOrEmpty(raw) || raw is "0" or "U") return null;
        var name = nameOf(raw);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>
    /// 把一个网格槽换成目标槽资产（与导出 <c>AlignSkinIds</c> 同一口径）：
    /// 网格槽与它的 Skin 槽都写成资产 id；链条 / 布料开关关掉（新资产的壳里 chain / gpuc 是 nil，开着游戏会找不到资源整件不渲染）。
    /// </summary>
    public static void RewriteSlots(PartSlots slots, int meshSlot, uint targetId)
    {
        var id = targetId.ToString(CultureInfo.InvariantCulture);
        slots[meshSlot] = id;
        slots[meshSlot + 1] = id;
        slots[meshSlot == 0 ? 6 : 9] = "0";    // UseChain / SubUseChain
        slots[meshSlot == 0 ? 7 : 10] = "0";   // UseGpuCloth / SubUseGpuCloth
    }

    /// <summary>网格文件的版本后缀默认值（原版网格路径里取不到时用；与手动导入的默认一致）。</summary>
    public const string DefaultMeshVersion = ".260421070";

    /// <summary>
    /// 从网格路径（`.../pants_018_wl_f.mesh.260421070`）取版本后缀 `.260421070`；
    /// 路径为空 / 没有 `.mesh.数字` 后缀就回默认值（绝不返回空后缀——无后缀的散文件扫不进导入索引）。
    /// </summary>
    public static string MeshVersionSuffix(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            var fileName = System.IO.Path.GetFileName(path);
            const string ext = ".mesh";
            var at = fileName.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                var version = fileName[(at + ext.Length)..];
                var digits = version.Length > 1 && version[0] == '.' && version[1..].All(char.IsAsciiDigit);
                if (digits) return version;
            }
        }
        return DefaultMeshVersion;
    }
}
