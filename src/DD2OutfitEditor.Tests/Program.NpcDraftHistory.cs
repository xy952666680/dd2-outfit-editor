using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

/// <summary>NPC 编辑草稿步历史（按 (NPC, 套) 各存一份、撤销 / 重做 / 清当前）。</summary>
internal static partial class Program
{
    private static Dictionary<string, string?> NpcSlots(string? tops) => new(StringComparer.Ordinal)
    {
        ["Helm"] = "Helm_001",
        ["Facewear"] = null,
        ["Mantle"] = null,
        ["Tops"] = tops,
        ["Pants"] = "Pants_001",
    };

    private static Dictionary<string, double> NpcBody(double height) => new(StringComparer.Ordinal)
    {
        ["General_Height_Height"] = height,
        ["Core_Torso_Bust__Size"] = 0,
    };

    private static void NpcDraftHistoryTests()
    {
        var h = new NpcDraftHistory();

        // 改一次槽一步；同值不记步
        Check("npcHist.slot.record", h.RecordSlots(1001, 0, NpcSlots("Tops_001"), NpcSlots("Tops_010")));
        Check("npcHist.slot.same", !h.RecordSlots(1001, 0, NpcSlots("Tops_010"), NpcSlots("Tops_010")));
        Eq("npcHist.slot.count", 1, h.StepCount(1001, 0));
        Check("npcHist.slot.canUndo", h.CanUndo(1001, 0) && !h.CanRedo(1001, 0));

        // 撤销给 Before，重做给 After
        Check("npcHist.slot.undo.ok", h.TryUndo(1001, 0, out var restored));
        Eq("npcHist.slot.undo.value", "Tops_001", restored?.Slots?["Tops"]);
        Check("npcHist.slot.undo.body", restored?.Body == null);
        Eq("npcHist.slot.undo.count", 0, h.StepCount(1001, 0));
        Check("npcHist.slot.undo.canRedo", !h.CanUndo(1001, 0) && h.CanRedo(1001, 0));
        Check("npcHist.slot.redo.ok", h.TryRedo(1001, 0, out var redone));
        Eq("npcHist.slot.redo.value", "Tops_010", redone?.Slots?["Tops"]);
        Eq("npcHist.slot.redo.count", 1, h.StepCount(1001, 0));

        // 撤销后记新步 → 重做栈清空
        h.TryUndo(1001, 0, out _);
        Check("npcHist.slot.newStep", h.RecordSlots(1001, 0, NpcSlots("Tops_001"), NpcSlots("Tops_011")));
        Check("npcHist.slot.newStep.clearsRedo", !h.CanRedo(1001, 0));
        Eq("npcHist.slot.newStep.count", 1, h.StepCount(1001, 0));

        // 各存各的：同 NPC 另一套 / 另一 NPC 互不影响
        Check("npcHist.slot.otherSet", h.RecordSlots(1001, 1, NpcSlots("Tops_002"), NpcSlots("Tops_012")));
        Check("npcHist.slot.otherNpc", h.RecordSlots(1002, 0, NpcSlots("Tops_003"), NpcSlots("Tops_013")));
        Eq("npcHist.slot.otherSet.count", 1, h.StepCount(1001, 1));
        Eq("npcHist.slot.otherNpc.count", 1, h.StepCount(1002, 0));
        Check("npcHist.slot.otherSet.undo", h.TryUndo(1001, 1, out var o1) && o1?.Slots?["Tops"] == "Tops_002");
        Eq("npcHist.slot.otherNpc.untouched", 1, h.StepCount(1002, 0));

        // 克隆一次（五格一起）算一步
        var cloneBefore = NpcSlots("Tops_001");
        var cloneAfter = NpcSlots("Tops_020");
        cloneAfter["Pants"] = "Pants_020";
        Check("npcHist.clone.oneStep", h.RecordSlots(2001, 0, cloneBefore, cloneAfter));
        Eq("npcHist.clone.count", 1, h.StepCount(2001, 0));
        Check("npcHist.clone.undo", h.TryUndo(2001, 0, out var c1) && c1?.Slots?["Tops"] == "Tops_001" && c1?.Slots?["Pants"] == "Pants_001");
        Check("npcHist.clone.redo", h.TryRedo(2001, 0, out var c2) && c2?.Slots?["Tops"] == "Tops_020" && c2?.Slots?["Pants"] == "Pants_020");

        // 体型滑块一步：快照只带 Body（Slots 为 null），同值不记
        Check("npcHist.body.record", h.RecordBody(1001, 0, NpcBody(180), NpcBody(190)));
        Check("npcHist.body.same", !h.RecordBody(1001, 0, NpcBody(190), NpcBody(190)));
        Eq("npcHist.body.count", 2, h.StepCount(1001, 0));
        Check("npcHist.body.undo", h.TryUndo(1001, 0, out var b1));
        Eq("npcHist.body.undo.value", 180d, b1?.Body?["General_Height_Height"]);
        Check("npcHist.body.undo.slotsNull", b1?.Slots == null);
        Check("npcHist.body.redo", h.TryRedo(1001, 0, out var b2) && b2?.Body?["General_Height_Height"] == 190);

        // 快照是深拷贝：调用方改原字典不影响已记的步
        var live = NpcBody(180);
        Check("npcHist.copy.record", h.RecordBody(3001, 0, live, NpcBody(190)));
        live["General_Height_Height"] = 999;
        Check("npcHist.copy.undo", h.TryUndo(3001, 0, out var cp) && cp?.Body?["General_Height_Height"] == 180);

        // 头发一步：快照只带 Hair（槽位 / 体型为 null），可清成 null，同值不记
        Check("npcHist.hair.record", h.RecordHair(5001, 0, "hair_011", "hair_028"));
        Check("npcHist.hair.same", !h.RecordHair(5001, 0, "hair_028", "hair_028"));
        Check("npcHist.hair.undo", h.TryUndo(5001, 0, out var h1));
        Check("npcHist.hair.undo.value", h1 is { HairChanged: true, Hair: "hair_011", Slots: null, Body: null });
        Check("npcHist.hair.redo", h.TryRedo(5001, 0, out var h2) && h2 is { HairChanged: true, Hair: "hair_028" });
        Check("npcHist.hair.clear", h.RecordHair(5001, 0, "hair_028", null));
        Check("npcHist.hair.undo.clear", h.TryUndo(5001, 0, out var h3) && h3 is { HairChanged: true, Hair: "hair_028" });
        Check("npcHist.hair.redo.clear", h.TryRedo(5001, 0, out var h4) && h4 is { HairChanged: true, Hair: null });
        // 槽位步不带头发：Slots 步里 HairChanged = false
        Check("npcHist.slot.noHair", h.RecordSlots(5002, 0, NpcSlots("Tops_001"), NpcSlots("Tops_002")));
        Check("npcHist.slot.noHair.undo", h.TryUndo(5002, 0, out var s1) && s1 is { HairChanged: false, Hair: null } && s1.Slots != null);

        // 清当前只清这一个 (NPC, 套)
        h.Clear(1001, 0);
        Eq("npcHist.clear.current", 0, h.StepCount(1001, 0));
        Check("npcHist.clear.redo", !h.CanRedo(1001, 0));
        Check("npcHist.clear.otherNpc", h.CanUndo(1002, 0));

        // 空栈撤销 / 重做回 false
        Check("npcHist.empty", !h.TryUndo(4001, 0, out var none) && none == null && !h.TryRedo(4001, 0, out _));

        // ClearNpc：只清这个 NPC 各套的栈，别的 NPC 不动（角色面板 应用 / 取消 / 恢复 只作用当前 NPC）
        Check("npcHist.clearNpc.a", h.RecordSlots(6001, 0, NpcSlots("Tops_001"), NpcSlots("Tops_002")));
        Check("npcHist.clearNpc.b", h.RecordSlots(6001, 1, NpcSlots("Tops_001"), NpcSlots("Tops_003")));
        Check("npcHist.clearNpc.c", h.RecordSlots(6002, 0, NpcSlots("Tops_001"), NpcSlots("Tops_004")));
        h.ClearNpc(6001);
        Eq("npcHist.clearNpc.set0", 0, h.StepCount(6001, 0));
        Eq("npcHist.clearNpc.set1", 0, h.StepCount(6001, 1));
        Eq("npcHist.clearNpc.other", 1, h.StepCount(6002, 0));

        // ClearAll 清所有
        h.ClearAll();
        Check("npcHist.clearAll", !h.CanUndo(1001, 1) && !h.CanUndo(1002, 0) && !h.CanRedo(2001, 0));
    }
}
