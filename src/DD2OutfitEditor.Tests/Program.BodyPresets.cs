using DD2OutfitEditor.Core;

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
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
