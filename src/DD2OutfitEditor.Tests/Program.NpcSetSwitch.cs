using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

/// <summary>
/// NPC 左栏展开区点另一套的装备行：必须先切到那一套再写草稿（`SetSlotAt`）——
/// 只写「当前套」会把别的套改掉（点套二装备改写套一、点了回不去）。
/// </summary>
internal static partial class Program
{
    private static void NpcSetSwitchTests()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-npcswitch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var host = new AppHost();
            host.Npcs.UseEntries([
                new NpcEntry("科洛维丝", 819194497u, "hair_001", [Costume(0), Costume(1)],
                    "Female", "Human", true,
                    [new NpcAppearance(0, "科洛维丝", "Female", "Human", "hair_001", [])],
                    "ch300011"),
            ]);
            var ws = new WorkspaceState(host, new EditStore());
            var store = new NpcEditStore(root);
            var app = new AppState(ws, host, store, null, null, null);
            var preset = new NpcPresetState(app);

            preset.Select(819194497u, 0);
            // 点套一的装备行：切到套一、写套一
            preset.SetSlotAt(0, "Tops", "Tops_001");
            Eq("npcSetSwitch.set1.costume", 0, preset.CostumeIndex);
            Eq("npcSetSwitch.set1.value", "Tops_001",
                preset.DraftSlotsOf(819194497u, 0).GetValueOrDefault("Tops") ?? "(null)");
            Eq("npcSetSwitch.set2.untouched", "(null)",
                preset.DraftSlotsOf(819194497u, 1).GetValueOrDefault("Tops") ?? "(null)");

            // 点套二的装备行：先切到套二、写套二，套一不被改
            preset.SetSlotAt(1, "Tops", "Tops_020");
            Eq("npcSetSwitch.set2.costume", 1, preset.CostumeIndex);
            Eq("npcSetSwitch.set2.value", "Tops_020",
                preset.DraftSlotsOf(819194497u, 1).GetValueOrDefault("Tops") ?? "(null)");
            Eq("npcSetSwitch.set1.kept", "Tops_001",
                preset.DraftSlotsOf(819194497u, 0).GetValueOrDefault("Tops") ?? "(null)");

            // 再点回套一的装备行：切回套一，套二保持自己的
            preset.SetSlotAt(0, "Tops", "Tops_001");
            Eq("npcSetSwitch.back.costume", 0, preset.CostumeIndex);
            Eq("npcSetSwitch.set2.kept", "Tops_020",
                preset.DraftSlotsOf(819194497u, 1).GetValueOrDefault("Tops") ?? "(null)");

            // 套号越界夹回范围内（与 SelectCostume 同一条口径）
            preset.SetSlotAt(9, "Pants", "Pants_003");
            Eq("npcSetSwitch.clamp.costume", 1, preset.CostumeIndex);
            Eq("npcSetSwitch.clamp.value", "Pants_003",
                preset.DraftSlotsOf(819194497u, 1).GetValueOrDefault("Pants") ?? "(null)");

            preset.Dispose();
            ws.Dispose();
            app.Dispose();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 清理失败不算用例失败 */ }
        }
    }
}
