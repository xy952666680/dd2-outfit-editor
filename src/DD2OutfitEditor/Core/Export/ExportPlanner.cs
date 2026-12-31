using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>纯计划结果：导出条目 + 错误码（失败时零写盘）。</summary>
public sealed record ExportPlan(IReadOnlyList<ExportEntry> Entries, string? Error);

/// <summary>
/// 导出的纯校验器（不碰磁盘 / 不改状态 / 不建资产）：只查悬空引用。
/// 跨槽网格引用在「保存」时就已转成目标槽资产并改写槽位值（<see cref="WorkspaceState"/> 保存前一步 + Web 层 <c>CrossSlotService</c>），
/// 导出只做导出，不再生成任何资产。
/// </summary>
public static class ExportPlanner
{
    /// <summary>
    /// 校验：差异里每个 <c>*MeshID</c> 的值必须认识（原版网格 / 导入资产 / 名字或 id）。
    /// 有悬空引用就整包拒绝（返回 <c>asset_missing</c>），不产出半截包。
    /// </summary>
    public static ExportPlan Build(
        IReadOnlyList<ExportEntry> entries,
        Func<string, bool> isKnownAssetValue,
        Action<string>? log = null)
    {
        var dangling = new List<string>();
        foreach (var entry in entries)
        {
            foreach (var (key, value) in entry.Diff)
            {
                if (!key.EndsWith("MeshID", StringComparison.Ordinal)) continue;
                var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(text) || text is "0" or "U") continue;
                if (isKnownAssetValue(text)) continue;
                dangling.Add($"{entry.Row.Style}|{entry.Row.Gender}:{text}");
            }
        }
        if (dangling.Count > 0)
        {
            log?.Invoke($"pack blocked: {dangling.Count} dangling ref(s) [{string.Join(", ", dangling.Take(8))}]");
            return new ExportPlan(entries, "asset_missing");
        }
        return new ExportPlan(entries, null);
    }
}
