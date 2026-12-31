using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 导出纯校验器：只查悬空引用（跨槽引用在保存时已转资产，导出不生成任何东西） ----
    private static void ExportPlannerPlan()
    {
        var rowTops = new StyleRow { Style = "tops_001", Category = "Tops", Gender = "F", Number = 1 };
        var rowPants = new StyleRow { Style = "pants_001", Category = "Pants", Gender = "F", Number = 1 };
        var known = new HashSet<string>(StringComparer.Ordinal) { "tops_9001_am_f", "pants_9002_wl_f" };

        // 认得的（原版 / 导入）：原样通过、不改写
        var ok = ExportPlanner.Build(
            [new ExportEntry(rowTops, new Dictionary<string, object?> { ["_AmMeshID"] = "tops_9001_am_f" })],
            known.Contains);
        Eq("exportPlan.ok.error", "(null)", ok.Error ?? "(null)");
        Eq("exportPlan.ok.diff", "tops_9001_am_f", ok.Entries[0].Diff["_AmMeshID"] as string);

        // 跨槽值原样留在差异里（保存时早换成目标槽资产），这里不生成副本、不改写
        var cross = ExportPlanner.Build(
            [new ExportEntry(rowTops, new Dictionary<string, object?> { ["_WbMeshID"] = "pants_9002_wl_f" })],
            known.Contains);
        Eq("exportPlan.cross.error", "(null)", cross.Error ?? "(null)");
        Eq("exportPlan.cross.untouched", "pants_9002_wl_f", cross.Entries[0].Diff["_WbMeshID"] as string);

        // 0 / U 不算引用
        var none = ExportPlanner.Build(
            [new ExportEntry(rowTops, new Dictionary<string, object?> { ["_WbMeshID"] = 0, ["_AmMeshID"] = "U" })],
            _ => false);
        Eq("exportPlan.none.error", "(null)", none.Error ?? "(null)");

        // 悬空引用：整包拒绝
        var dangling = ExportPlanner.Build(
            [new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlMeshID"] = "ghost_1234_wl_f" })],
            known.Contains);
        Eq("exportPlan.dangling.error", "asset_missing", dangling.Error ?? "(null)");
    }
}
