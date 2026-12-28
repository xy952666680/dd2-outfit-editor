namespace DD2OutfitEditor.Core;

/// <summary>网格名拆出来的三样：分类（名字前缀映射，未收录为 null）、部位（小写 key，无部位段为空串）、性别（`F` / `M`，不合规则为空串）。</summary>
public readonly record struct MeshNameParts(string? Category, string Part, string Gender);

/// <summary>
/// 左栏「网格列表」的数据规则：候选 / 筛选 / 搜索 / 只看已改，纯逻辑（组件只渲染）。
/// 解析只有一份 —— <see cref="MeshCatalog.SplitName"/>（分类 = 前缀、部位 = am/bd/…、性别 = 尾缀 _f/_m）。
/// </summary>
public static class MeshListing
{
    /// <summary>候选里出现过的分类（按 <see cref="StyleTerms.SortCategories"/> 的固定顺序）。</summary>
    public static List<string> Categories(IEnumerable<string> names)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var category = MeshCatalog.SplitName(name).Category;
            if (!string.IsNullOrEmpty(category)) set.Add(category!);
        }
        return StyleTerms.SortCategories(set);
    }

    /// <summary>
    /// 只留装备网格：名字能被 <see cref="MeshCatalog.SplitName"/> 解析出分类（`分类_编号[_部位]_性别`，
    /// 与装备网格候选同一套命名规则）；角色身体件（`13_ch50_…`）/ 场景件 / 特效件这类解析不出分类的不进网格列表。
    /// </summary>
    public static List<string> Equipment(IEnumerable<string> names)
    {
        var result = new List<string>();
        foreach (var name in names)
            if (MeshCatalog.SplitName(name).Category != null) result.Add(name);
        return result;
    }

    /// <summary>
    /// 部位候选（小写 key，字母序）：跟着所选分类二次筛 —— <paramref name="category"/> 非空只列该分类出现过的部位，
    /// 空 = 全部分类。换分类后原部位不在新清单里就回「全部」（组件里清 <c>View.Part</c>）。
    /// </summary>
    public static List<string> Parts(IEnumerable<string> names, string category)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var info = MeshCatalog.SplitName(name);
            if (category.Length > 0 && !string.Equals(info.Category, category, StringComparison.Ordinal)) continue;
            if (info.Part.Length > 0) set.Add(info.Part);
        }
        var list = set.ToList();
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>
    /// 按 分类 / 部位 / 性别（空 = 全部）+ 搜索词（网格名包含，不分大小写）+ 编辑筛选
    /// （「已修改」= <paramref name="isEdited"/> 已落盘替换件；「编辑中」= <paramref name="isDraft"/> 未应用草稿；
    /// 判定走 <see cref="EditFilterRules.Match"/>）过滤；保持传入顺序（置顶由调用方按收藏再排）。
    /// </summary>
    public static List<string> Filter(IEnumerable<string> names, string category, string part, string gender,
        string search, EditFilter editFilter, Func<string, bool> isEdited, Func<string, bool> isDraft)
    {
        var query = search.Trim();
        var result = new List<string>();
        foreach (var name in names)
        {
            var info = MeshCatalog.SplitName(name);
            if (category.Length > 0 && !string.Equals(info.Category, category, StringComparison.Ordinal)) continue;
            if (part.Length > 0 && !string.Equals(info.Part, part, StringComparison.Ordinal)) continue;
            if (gender.Length > 0 && !string.Equals(info.Gender, gender, StringComparison.Ordinal)) continue;
            if (!EditFilterRules.Match(editFilter, isEdited(name), isDraft(name))) continue;
            if (query.Length > 0 && !name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(name);
        }
        return result;
    }
}
