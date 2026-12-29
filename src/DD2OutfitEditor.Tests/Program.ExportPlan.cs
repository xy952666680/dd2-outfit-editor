using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 导出纯计划器：跨槽转槽计划 / 复用已有 Auto / 同目标复用 / 悬空 / 失败零写盘 ----
    private static void ExportPlannerPlan()
    {
        var tops = new ExportAssetRef("tops_9001_am_f", StylesBuilder.HashName("tops_9001_am_f"), "tops", "am", false, null);
        var pants = new ExportAssetRef("pants_9002_wl_f", StylesBuilder.HashName("pants_9002_wl_f"), "pants", "wl", false, null);
        var assets = new[] { tops, pants };
        var taken = new[] { tops.Name, pants.Name };
        var rowTops = new StyleRow { Style = "tops_001", Category = "Tops", Gender = "F", Number = 1 };
        var rowPants = new StyleRow { Style = "pants_001", Category = "Pants", Gender = "F", Number = 1 };

        var known = new HashSet<string>(StringComparer.Ordinal) { tops.Name, pants.Name };

        // 同槽：不改写、不转槽
        var same = ExportPlanner.Build(
            [new ExportEntry(rowTops, new Dictionary<string, object?> { ["_AmMeshID"] = tops.Name })],
            assets, taken, known.Contains, _ => true);
        Eq("exportPlan.same.error", "(null)", same.Error ?? "(null)");
        Eq("exportPlan.same.retargets", 0, same.Retargets.Count);
        Eq("exportPlan.same.diff", tops.Name, same.Entries[0].Diff["_AmMeshID"] as string);

        // 跨槽：计划一份新资产（pants wl 9000 起）、差异 + 同源 SkinID 一起改写；计划阶段不写盘
        var cross = ExportPlanner.Build(
            [new ExportEntry(rowPants, new Dictionary<string, object?>
            {
                ["_WlMeshID"] = tops.Name,
                ["_WlSkinID"] = tops.Name,
            })],
            assets, taken, _ => false, _ => true);
        Eq("exportPlan.cross.error", "(null)", cross.Error ?? "(null)");
        Eq("exportPlan.cross.retargets", 1, cross.Retargets.Count);
        Eq("exportPlan.cross.newName", "pants_9000_wl_f", cross.Retargets[0].NewName);
        Eq("exportPlan.cross.newFrom", tops.Name, cross.Retargets[0].SourceName);
        Eq("exportPlan.cross.meshId", "pants_9000_wl_f", cross.Entries[0].Diff["_WlMeshID"] as string);
        Eq("exportPlan.cross.skinId", "pants_9000_wl_f", cross.Entries[0].Diff["_WlSkinID"] as string);
        Eq("exportPlan.cross.newId", NewAssetService.IdOf("pants_9000_wl_f"), cross.Retargets[0].NewId);

        // 两个条目同 (源资产, 目标槽)：只计划一份，共用名字
        var twice = ExportPlanner.Build(
            [
                new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlMeshID"] = tops.Name }),
                new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlSubMeshID"] = tops.Name }),
            ],
            assets, taken, _ => false, _ => true);
        Eq("exportPlan.twice.retargets", 1, twice.Retargets.Count);
        Eq("exportPlan.twice.second", "pants_9000_wl_f", twice.Entries[1].Diff["_WlSubMeshID"] as string);

        // 不同目标槽（Tops wb）：各占一个新名，不撞号
        var twoSlots = ExportPlanner.Build(
            [
                new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlMeshID"] = tops.Name }),
                new ExportEntry(rowTops, new Dictionary<string, object?> { ["_WbMeshID"] = pants.Name }),
            ],
            assets, taken, _ => false, _ => true);
        Eq("exportPlan.twoSlots.retargets", 2, twoSlots.Retargets.Count);
        Eq("exportPlan.twoSlots.wl", "pants_9000_wl_f", twoSlots.Retargets[0].NewName);
        Eq("exportPlan.twoSlots.wb", "tops_9000_wb_f", twoSlots.Retargets[1].NewName);
        Check("exportPlan.twoSlots.distinct", twoSlots.Retargets[0].NewName != twoSlots.Retargets[1].NewName);

        // 已有同（源, 目标槽）的 Auto 资产：直接复用，不再计划新建
        var autoExisting = new ExportAssetRef("pants_9005_wl_f", NewAssetService.IdOf("pants_9005_wl_f"),
            "pants", "wl", true, tops.Name);
        var reuse = ExportPlanner.Build(
            [new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlMeshID"] = tops.Name })],
            [tops, pants, autoExisting], taken, text => known.Contains(text) || text == autoExisting.Name, _ => true);
        Eq("exportPlan.reuse.error", "(null)", reuse.Error ?? "(null)");
        Eq("exportPlan.reuse.retargets", 0, reuse.Retargets.Count);
        Eq("exportPlan.reuse.target", "pants_9005_wl_f", reuse.Entries[0].Diff["_WlMeshID"] as string);

        // 源网格取不到：失败码 asset_retarget_failed（不产生转槽计划）
        var noSource = ExportPlanner.Build(
            [new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlMeshID"] = tops.Name })],
            assets, taken, _ => false, _ => false);
        Eq("exportPlan.noSource.error", "asset_retarget_failed", noSource.Error ?? "(null)");
        Eq("exportPlan.noSource.retargets", 0, noSource.Retargets.Count);

        // 悬空引用：既不是原版也不是导入资产、也不是本次计划的新名字
        var dangling = ExportPlanner.Build(
            [new ExportEntry(rowPants, new Dictionary<string, object?> { ["_WlMeshID"] = "ghost_1234_wl_f" })],
            assets, taken, _ => false, _ => true);
        Eq("exportPlan.dangling.error", "asset_missing", dangling.Error ?? "(null)");
    }
}
