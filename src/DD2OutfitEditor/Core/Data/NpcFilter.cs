using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>NPC 列表的排序方式。`Default` = 表里的原始顺序（不排），`Name` = 按当前语言首字母排真名。</summary>
public enum NpcSort
{
    Default,
    Name,
}

/// <summary>NPC 列表这一格的状态：性别 / 种族筛选（`null` = 不筛）、搜索串、排序方式、是否只看已改。</summary>
public readonly record struct NpcQuery(string? Gender, string? Species, string Search, NpcSort Sort, bool EditedOnly = false)
{
    public static NpcQuery All => new(null, null, "", NpcSort.Default);
}

/// <summary>
/// NPC 列表的「筛选 → 搜索 → 排序」：**唯一判定处**，razor 里不许再写 `Where` / `OrderBy`。
///
/// 三条规矩（用户口径）：
/// 1. **搜索只搜真名**：`NpcEntry.HasName == false` 的那种（名字表抓不到、界面显示 `ch300936` 的）
///    永远不参与搜索——编号、性别、种族、套数都不搜。空搜索 = 全匹配（照常显示全部）。
/// 2. **首字母排序排真名**，用**当前界面语言**的排序规则（zh-CN 出拼音序、en 出字母序）；
///    没名字的整批排在最后，彼此保持**原始顺序**。
/// 3. 筛选只影响候选，**不改已选中的那个 NPC**（筛掉了也照样显示他，身上的套装不动）；
///    「只看已改」的已改集合由调用方给（`NpcPresetState.EditedIds`），判定在这一个函数里。
/// 读不到性别 / 种族的 NPC（`null`）在按该字段筛选时**不命中**——未知不等于匹配。
/// </summary>
public static class NpcFilter
{
    public static IReadOnlyList<NpcEntry> Apply(IEnumerable<NpcEntry> source, NpcQuery query, string? language = null,
        IReadOnlySet<uint>? editedIds = null)
    {
        var term = query.Search?.Trim() ?? "";

        // 1) 性别 / 种族筛选 + 只看已改 + 2) 搜索（只认真名：编号不算名字，没名字的一律不命中）
        var list = new List<NpcEntry>();
        foreach (var npc in source)
        {
            if (query.Gender != null && !string.Equals(npc.Gender, query.Gender, StringComparison.Ordinal)) continue;
            if (query.Species != null && !string.Equals(npc.Species, query.Species, StringComparison.Ordinal)) continue;
            if (query.EditedOnly && (editedIds == null || !editedIds.Contains(npc.Id))) continue;
            if (term.Length > 0 && (!npc.HasName || npc.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)) continue;
            list.Add(npc);
        }

        // 3) 排序：首字母 = 当前语言下的真名序；没名字的排最后（OrderBy 稳定，彼此保持原始顺序）
        if (query.Sort == NpcSort.Name)
        {
            var collation = StringComparer.Create(CultureOf(language), ignoreCase: true);
            list = [.. list.OrderBy(npc => npc.HasName ? 0 : 1).ThenBy(npc => npc.Name, collation)];
        }

        return list;
    }

    /// <summary>界面语言 → 排序用的 culture（`zh-CN` 出拼音序）。认不出来的语言退回不变文化（= 码位序）。</summary>
    public static CultureInfo CultureOf(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return CultureInfo.InvariantCulture;
        try { return CultureInfo.GetCultureInfo(language); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }
}
