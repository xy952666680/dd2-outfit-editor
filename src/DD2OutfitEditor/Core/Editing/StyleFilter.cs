namespace DD2OutfitEditor.Core;

/// <summary>
/// 三个筛选下拉的当前值（分类 / 部位 / 性别）。空串 = 不筛。
/// 这是「筛选」的唯一数据形状：UI 组件、网格列表、批量扫描共用。
/// </summary>
public readonly record struct StyleFilterState(string Category, string Part, string Gender)
{
    public static readonly StyleFilterState Empty = new("", "", "");

    public bool IsEmpty => Category.Length == 0 && Part.Length == 0 && Gender.Length == 0;
}

/// <summary>
/// 唯一的筛选谓词。网格列表、批量扫描、以后任何列表都调这里 ——
/// 判定逻辑只允许有一份，页面/组件只负责表达当前值。
/// </summary>
public static class StyleFilter
{
    /// <summary>行级：分类 + 性别（网格列表用；部位是槽位不是行属性）。</summary>
    public static bool MatchRow(StyleRow row, StyleFilterState filter) =>
        (filter.Category.Length == 0 || string.Equals(row.Category, filter.Category, StringComparison.Ordinal)) &&
        (filter.Gender.Length == 0 || string.Equals(row.Gender, filter.Gender, StringComparison.Ordinal));

    /// <summary>「编辑筛选」（已修改 / 编辑中）：改为 <see cref="EditFilterRules.Match"/> 判定 —
    /// 「已修改」吃 <paramref name="isEdited"/>（已落盘），「编辑中」吃 <paramref name="isDraft"/>（未保存草稿）；
    /// 判定只有 Core 一份，列表只喂值。</summary>
    public static bool MatchEditFilter(EditFilter filter, bool isEdited, bool isDraft) =>
        EditFilterRules.Match(filter, isEdited, isDraft);

    /// <summary>引用级：部位 + 性别 + 分类（批量扫描用；分类取自该引用所属行）。</summary>
    public static bool MatchRef(BatchRef reference, string? category, StyleFilterState filter) =>
        (filter.Part.Length == 0 || string.Equals(reference.Part, filter.Part, StringComparison.Ordinal)) &&
        (filter.Gender.Length == 0 || string.Equals(reference.Gender, filter.Gender, StringComparison.Ordinal)) &&
        (filter.Category.Length == 0 || string.Equals(category, filter.Category, StringComparison.Ordinal));
}
