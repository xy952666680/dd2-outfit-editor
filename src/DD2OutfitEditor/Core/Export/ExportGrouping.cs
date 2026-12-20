namespace DD2OutfitEditor.Core;

/// <summary>
/// 导出弹窗里的一行。<see cref="Key"/> 是选中的键：「样式|性别」（男女各占一行，不合并）。
/// </summary>
public sealed record ExportRow(
    string Key,
    int Number,
    string Label,
    bool HasItem,
    IReadOnlyList<string> Genders,
    IReadOnlyList<ExportEntry> Entries);

/// <summary>
/// 把「有改动的条目」摆成弹窗列表。规则只有一条来源，别在组件里再写一遍：
/// **每 (样式, 性别) 一行** —— 男女分两条写、不合并（用户口径：「男女分两条写 不要合并到一条 还是按照这个格式
/// 只是后边性别那里 男是男 女是女」）。「跨性别修改」那个设置只影响改值同步，不再影响这里的摆法。
/// </summary>
public static class ExportGrouping
{
    public static IReadOnlyList<ExportRow> Build(IReadOnlyList<ExportEntry> entries)
    {
        var rows = new List<ExportRow>(entries.Count);
        foreach (var entry in entries
                     .OrderBy(entry => entry.Row.Number)
                     .ThenBy(entry => entry.Row.Gender == "F" ? 0 : 1, Comparer<int>.Default)
                     .ThenBy(entry => entry.Row.Style, StringComparer.Ordinal))
        {
            var row = entry.Row;
            rows.Add(new ExportRow(
                row.Style + "|" + row.Gender,
                row.Number,
                row.Item,
                !string.IsNullOrEmpty(row.Item),
                [row.Gender],
                [entry]));
        }
        return rows;
    }
}
