namespace DD2OutfitEditor.Core;

/// <summary>
/// 内衣（Underwear）显隐规则：游戏把内衣按上 / 下半身两块管理（`app.UnderwearPartFlags { NONE=0, Pants=1, Top=2, ALL=3 }`），
/// 没穿上衣才显示上半、没穿裤子才显示下半。
/// 网格分组与这两块一一对应（实测 `underwear_000_f`：gid 0 = shorts 下半身、gid 1 = body_cloth 上半身；
/// 男款 `underwear_000_m` 只有 gid 0）。返回值是 `HideMasks` 位图：bit gid = 要隐藏的组。
/// </summary>
public static class UnderwearRule
{
    /// <summary>下半身（shorts）分组号。</summary>
    public const int LowerGid = 0;

    /// <summary>上半身（bra）分组号。</summary>
    public const int UpperGid = 1;

    /// <summary>按上衣 / 裤子在不在，算内衣要隐藏哪些 gid（0 = 全显示）。</summary>
    public static ulong HiddenMask(bool hasTops, bool hasPants)
    {
        var mask = 0UL;
        if (hasPants) mask |= 1UL << LowerGid;
        if (hasTops) mask |= 1UL << UpperGid;
        return mask;
    }

    /// <summary>
    /// 按槽位 + 覆盖部位（当前装备 / 组件预览）算内衣隐藏位：分类槽位有值，或该分类有带网格的覆盖件，就算穿着。
    /// </summary>
    public static ulong HiddenMask(IReadOnlyDictionary<string, string?> slots, IEnumerable<string>? overrideCategories = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var worn = new HashSet<string>(StringComparer.Ordinal);
        if (overrideCategories != null)
        {
            foreach (var category in overrideCategories)
                if (!string.IsNullOrEmpty(category)) worn.Add(category);
        }

        var hasTops = worn.Contains("Tops") || !string.IsNullOrWhiteSpace(slots.GetValueOrDefault("Tops"));
        var hasPants = worn.Contains("Pants") || !string.IsNullOrWhiteSpace(slots.GetValueOrDefault("Pants"));
        return HiddenMask(hasTops, hasPants);
    }
}
