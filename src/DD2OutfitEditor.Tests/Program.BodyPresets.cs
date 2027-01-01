using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 体型预设：body-presets.json 往返、名字唯一、坏文件 / 高版本不崩 ----
    private static void BodyPresets()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-bodypreset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "body-presets.json");
            var store = new BodyPresetStore(path);
            Check("bp.emptyByDefault", store.Count == 0 && store.Presets.Count == 0 && store.Find("高挑") == null);

            var changed = 0;
            store.Changed += () => changed++;
            var values = new Dictionary<string, double> { ["General_Height_Height"] = 180, ["General_Bust_Bust"] = 30.5, ["bogus_nan"] = double.NaN };

            Check("bp.add", store.Add("  高挑  ", "F", "sim", values));
            Eq("bp.add.nameTrimmed", "高挑", store.Find("高挑")!.Name);
            Eq("bp.add.count", 1, store.Count);
            Eq("bp.add.changed", 1, changed);
            Check("bp.savedAtomically", File.Exists(path) && !File.Exists(path + ".tmp"));

            // 名字唯一（不分大小写 / 忽略前后空白）；空名 / 无值不收；非有限数值丢掉
            Check("bp.add.duplicate", !store.Add("高挑", "M", "npc", values));
            Check("bp.add.emptyName", !store.Add("   ", "F", "sim", values));
            Check("bp.add.nullValues", !store.Add("x", "F", "sim", null));
            var stored = store.Find("高挑")!;
            Eq("bp.add.gender", "F", stored.Gender);
            Eq("bp.add.mode", "sim", stored.Mode);
            Eq("bp.add.value", 180d, stored.Values["General_Height_Height"]);
            Check("bp.add.nanDropped", !stored.Values.ContainsKey("bogus_nan"));

            // 大小写不敏感的重名判定
            Check("bp.add.case", store.Add("Heavy", "M", "npc", new Dictionary<string, double> { ["k"] = 1 }));
            Check("bp.add.caseDup", !store.Add("heavy", "M", "npc", new Dictionary<string, double> { ["k"] = 2 }));
            Eq("bp.find.caseInsensitive", "Heavy", store.Find("HEAVY")!.Name);

            // 落盘往返
            var reloaded = new BodyPresetStore(path);
            Eq("bp.roundTrip.count", 2, reloaded.Count);
            Eq("bp.roundTrip.first", "高挑", reloaded.Presets[0].Name);
            Eq("bp.roundTrip.gender", "M", reloaded.Find("Heavy")!.Gender);
            Eq("bp.roundTrip.mode", "npc", reloaded.Find("Heavy")!.Mode);
            Eq("bp.roundTrip.value", 30.5d, reloaded.Find("高挑")!.Values["General_Bust_Bust"]);

            // 删除
            var c2 = changed;
            Check("bp.delete", store.Delete("高挑") && store.Count == 1 && store.Find("高挑") == null);
            Check("bp.delete.missing", !store.Delete("高挑"));
            Eq("bp.delete.changed", c2 + 1, changed);
            Eq("bp.delete.persisted", 1, new BodyPresetStore(path).Count);

            // 坏文件：当空表，不崩
            var broken = Path.Combine(root, "broken.json");
            File.WriteAllText(broken, "{ not json");
            var brokenStore = new BodyPresetStore(broken);
            Check("bp.corruptEmpty", brokenStore.Count == 0);

            // 高版本文件：只读不写（原文件不动）、备份一份
            var newer = Path.Combine(root, "newer.json");
            var raw = "{\"Version\":99,\"Presets\":[{\"Name\":\"A\",\"Gender\":\"F\",\"Mode\":\"sim\",\"Values\":{\"k\":1}}]}";
            File.WriteAllText(newer, raw);
            var newerStore = new BodyPresetStore(newer);
            Check("bp.newerEmpty", newerStore.Count == 0);
            Check("bp.newerIsReadOnly", newerStore.IsReadOnly);
            Check("bp.newerAddRefused", !newerStore.Add("B", "F", "sim", new Dictionary<string, double> { ["k"] = 2 }) && newerStore.Count == 0);
            Check("bp.newerDeleteRefused", !newerStore.Delete("A"));
            Eq("bp.newerReadOnly", raw, File.ReadAllText(newer));
            Check("bp.newerBackup", Directory.GetFiles(root, "newer.json.v99-backup-*.json").Length == 1);

            // ── 体型克隆来源 = 体型预设：预览 / 应用（记一步可撤销）/ 该性别没有的滑块不改 / 互斥与清空 ──
            var clonePath = Path.Combine(root, "clone-presets.json");
            var cloneStore = new BodyPresetStore(clonePath);
            var fValues = new Dictionary<string, double>
            {
                ["General_Height_Height"] = 195,
                ["Core_Torso_Bust__Distance"] = 50,
                ["Core_Torso_Bust__Vertical"] = -30,
            };
            Check("bp.clone.seedF", cloneStore.Add("女预设", "F", "sim", fValues));
            Check("bp.clone.seedM", cloneStore.Add("男预设", "M", "sim", new Dictionary<string, double> { ["General_Height_Height"] = 170 }));

            var host = new AppHost();
            host.Npcs.UseEntries([
                new NpcEntry("女A", 2001u, null, [new NpcCostume(1, new Dictionary<string, uint>())], "Female", "Human", true,
                    [new NpcAppearance(0, "女A", "Female", "Human", null, [])]),
                new NpcEntry("男B", 2002u, null, [new NpcCostume(1, new Dictionary<string, uint>())], "Male", "Human", true,
                    [new NpcAppearance(0, "男B", "Male", "Human", null, [])]),
            ]);
            var ws = new WorkspaceState(host, new EditStore());
            var app = new AppState(ws, host, new NpcEditStore(root), null, null, null, null, cloneStore);
            var preset = new NpcPresetState(app);

            preset.Select(2001u, 0);
            preset.SetCloneBodyPreset("女预设");
            Eq("bp.clone.presetSet", "女预设", preset.CloneBodyPreset);
            Eq("bp.clone.presetClearsNpc", 0u, preset.CloneBodyNpcId);
            Check("bp.clone.hasSource", preset.HasBodyCloneSource);
            var uiF = preset.CloneBodySourceUi;
            Check("bp.clone.previewF", uiF != null && uiF["General_Height_Height"] == 195 &&
                uiF["Core_Torso_Bust__Distance"] == 50 && uiF["Core_Torso_Bust__Vertical"] == -30);
            // 换个 NPC 来源 → 清掉预设来源
            preset.SetCloneBodySource(2002u);
            Check("bp.clone.npcClearsPreset", preset.CloneBodyPreset == "" && preset.CloneBodyNpcId == 2002u &&
                preset.CloneBodySourceUi != null);
            // 清空预览：两种来源一起清
            preset.SetCloneBodyPreset("女预设");
            preset.ClearClonePreview();
            Check("bp.clone.clearAll", preset.CloneBodyPreset == "" && preset.CloneBodyNpcId == 0u &&
                preset.CloneBodySourceUi == null);

            // 应用到女性 NPC：可用滑块全部写入，记一步、可撤销
            preset.Select(2001u, 0);
            preset.SetCloneBodyPreset("女预设");
            Check("bp.clone.applyF", preset.ApplyBodyClonePreset("女预设"));
            Eq("bp.clone.applyF.height", 195d, preset.NpcBodyUi["General_Height_Height"]);
            Eq("bp.clone.applyF.bustDist", 50d, preset.NpcBodyUi["Core_Torso_Bust__Distance"]);
            Eq("bp.clone.applyF.bustVert", -30d, preset.NpcBodyUi["Core_Torso_Bust__Vertical"]);
            Eq("bp.clone.applyF.steps", 1, preset.StepCount);
            preset.Undo();
            Eq("bp.clone.applyF.undo", 180d, preset.NpcBodyUi["General_Height_Height"]);
            Eq("bp.clone.applyF.undoSteps", 0, preset.StepCount);

            // 应用到男性 NPC（预设是女那份）：可用滑块写入；男性没有的胸部聚拢 / 胸部位置保持原值、预览也不改
            preset.Select(2002u, 0);
            preset.SetCloneBodyPreset("女预设");
            var uiM = preset.CloneBodySourceUi;
            Check("bp.clone.previewM.skipUnavailable", uiM != null && uiM["General_Height_Height"] == 195 &&
                uiM["Core_Torso_Bust__Distance"] == 0 && uiM["Core_Torso_Bust__Vertical"] == 0,
                uiM == null ? "null" : $"{uiM["Core_Torso_Bust__Distance"]}/{uiM["Core_Torso_Bust__Vertical"]}");
            Check("bp.clone.applyM", preset.ApplyBodyClonePreset("女预设"));
            Eq("bp.clone.applyM.height", 195d, preset.NpcBodyUi["General_Height_Height"]);
            Eq("bp.clone.applyM.bustDistKept", 0d, preset.NpcBodyUi["Core_Torso_Bust__Distance"]);
            Eq("bp.clone.applyM.bustVertKept", 0d, preset.NpcBodyUi["Core_Torso_Bust__Vertical"]);
            // 预设不存在 → 应用 false、来源设不上
            preset.SetCloneBodyPreset("不存在");
            Check("bp.clone.missingPreset", preset.CloneBodyPreset == "" && !preset.ApplyBodyClonePreset("不存在"));

            preset.Dispose();
            ws.Dispose();
            app.Dispose();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
