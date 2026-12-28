using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace DD2OutfitEditor.Core;

/// <summary>NPC 列表的排序方式。`Default` = 表里的原始顺序（不排），`Name` = 按当前语言首字母排真名。</summary>
public enum NpcSort
{
    Default,
    Name,
}

/// <summary>NPC 列表这一格的状态：性别 / 种族筛选（`null` = 不筛）、搜索串、排序方式、编辑筛选（`EditFilter`：不筛选 / 已修改 / 编辑中）。</summary>
public readonly record struct NpcQuery(string? Gender, string? Species, string Search, NpcSort Sort, EditFilter Edit = EditFilter.None)
{
    public static NpcQuery All => new(null, null, "", NpcSort.Default);
}

/// <summary>
/// NPC 列表的「展开外观 → 筛选 → 搜索 → 排序」：**唯一判定处**，razor 里不许再写 `Where` / `OrderBy`。
///
/// 列表按**外观**列行（<see cref="NpcRow"/>：一个 NPC 的 `_Appearances[]` 一份外观一行，`·p{N}` 从 1 起）：
/// 1. **搜索只搜真名**：行自己有探针真名才参与搜索（`NpcRow.HasName`），且只匹配**这一份外观自己的名字**
///    （搜「匹斯提亚」只命中 819194497 的 p2 行，不带上同一 NPC 的科洛维丝行）；没名字的 `ch3xxxx·pN` 行、
///    编号、性别、种族、套数都不搜。空搜索 = 全匹配。
/// 2. **首字母排序排真名**，用**当前界面语言**的排序规则（zh-CN 出拼音序、en 出字母序）；每行按自己的名字排，
///    没名字的整批排在最后，彼此保持**原始顺序**（`OrderBy` 稳定）。默认 = 原始顺序（同一 NPC 的 p1、p2 相邻）。
/// 3. 性别 / 种族筛选看**这一份外观自己的** `Gender` / `Species`；筛选只影响候选，**不改已选中的那个 NPC**；
///    编辑筛选按 NPC 判（`editedIds` = `NpcPresetState.EditedIds` 已修改、`draftIds` = `NpcPresetState.DraftIds` 编辑中，
///    由调用方给，同一 NPC 的每行都算）；判定走 `EditFilterRules.Match`。
/// 读不到性别 / 种族的行（`null`）在按该字段筛选时**不命中**——未知不等于匹配。
/// </summary>
public static class NpcFilter
{
    /// <summary>把 NPC 列表展开成外观行（每个 NPC 的 `_Appearances[]` 依次一行，p1、p2 相邻）。</summary>
    public static IReadOnlyList<NpcRow> Rows(IEnumerable<NpcEntry> entries)
    {
        var list = new List<NpcRow>();
        foreach (var entry in entries)
            foreach (var appearance in entry.AllAppearances)
                list.Add(new NpcRow(entry, appearance));
        return list;
    }

    /// <summary>
    /// 按语言缓存「整份源列表按真名排好序」的结果：同一个源对象（<see cref="Rows"/> 建的那份、列表面板长期持有）
    /// 同一语言只排一次；筛选再在这份已排序的表上过一遍，顺序与「先筛后排」完全一致（稳定排序取子序列）。
    /// 缓存挂在源对象上（弱引用），源换一代（NPC 表重读）自动作废。
    /// </summary>
    private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, IReadOnlyList<NpcRow>>> SortedByNameCache = new();

    /// <summary>行级「筛选 → 搜索 → 排序」。输入 = <see cref="Rows"/> 展开的列表（或已筛过的子集）。</summary>
    public static IReadOnlyList<NpcRow> Apply(IEnumerable<NpcRow> source, NpcQuery query, string? language = null,
        IReadOnlySet<uint>? editedIds = null, IReadOnlySet<uint>? draftIds = null)
    {
        var term = query.Search?.Trim() ?? "";

        // 首字母排序 = 当前语言下的真名序（每行自己的名字）；没名字的排最后（OrderBy 稳定，彼此保持原始顺序）。
        // 排整份源列表并缓存，再在它上面筛选（不重复做 ICU 拼音比较）。
        var ordered = query.Sort == NpcSort.Name ? SortedByName(source, language) : source;

        // 1) 性别 / 种族筛选（这份外观自己的）+ 编辑筛选（按 NPC）+ 2) 搜索（只认这份外观的真名）
        var list = new List<NpcRow>();
        foreach (var row in ordered)
        {
            var appearance = row.Appearance;
            if (query.Gender != null && !string.Equals(appearance.Gender, query.Gender, StringComparison.Ordinal)) continue;
            if (query.Species != null && !string.Equals(appearance.Species, query.Species, StringComparison.Ordinal)) continue;
            if (!EditFilterRules.Match(query.Edit, editedIds?.Contains(row.Id) == true, draftIds?.Contains(row.Id) == true)) continue;
            if (term.Length > 0 && (!row.HasName || appearance.Name!.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)) continue;
            list.Add(row);
        }

        return list;
    }

    /// <summary>整份源列表按真名排序（同一源 + 语言复用上一次结果）。</summary>
    public static IReadOnlyList<NpcRow> SortedByName(IEnumerable<NpcRow> source, string? language)
    {
        var list = source as IReadOnlyList<NpcRow> ?? source.ToList();
        var byLang = SortedByNameCache.GetOrCreateValue((object)list);
        return byLang.GetOrAdd(language ?? "", _ =>
        {
            var collation = StringComparer.Create(CultureOf(language), ignoreCase: true);
            return [.. list.OrderBy(row => row.HasName ? 0 : 1)
                .ThenBy(row => row.HasName ? row.Appearance.Name : "", collation)];
        });
    }

    /// <summary>
    /// NPC 级候选（克隆区来源下拉这类按 NPC 列的列表）：走同一份行判定，再按 NPC 去重（保留**出现的第一行**）。
    /// </summary>
    public static IReadOnlyList<NpcEntry> ApplyNpcs(IEnumerable<NpcEntry> entries, NpcQuery query, string? language = null,
        IReadOnlySet<uint>? editedIds = null)
    {
        var seen = new HashSet<uint>();
        var list = new List<NpcEntry>();
        foreach (var row in Apply(Rows(entries), query, language, editedIds))
            if (seen.Add(row.Id)) list.Add(row.Npc);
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
