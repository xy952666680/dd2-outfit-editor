using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 收藏：按行 `样式|性别` 键、favorites.json 往返、置顶稳定、坏文件/高版本不崩 ----
    private static void Favorites()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-fav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "favorites.json");
            var fav = new FavoritesStore(path);
            var f1 = new StyleRow { Style = "Tops_001", Gender = "F", Number = 1, Item = "某上衣" };
            var m1 = new StyleRow { Style = "Tops_001", Gender = "M", Number = 1, Item = "某上衣" };
            var f2 = new StyleRow { Style = "Pants_003", Gender = "F", Number = 3 };
            var other = new StyleRow { Style = "Helm_002", Gender = "F", Number = 2 };

            Check("fav.emptyByDefault", !fav.IsFavorite(f1) && fav.Count == 0);
            Eq("fav.key", "Tops_001|F", FavoritesStore.KeyOf(f1));

            var changed = 0;
            fav.Changed += () => changed++;
            Check("fav.toggleOn", fav.Toggle(f1) && fav.IsFavorite(f1) && changed == 1);
            // 按行：同款男版不跟着收藏
            Check("fav.perRowGender", !fav.IsFavorite(m1));
            Check("fav.savedAtomically", File.Exists(path) && !File.Exists(path + ".tmp"));

            // 新实例读回（落盘往返）
            var reloaded = new FavoritesStore(path);
            Check("fav.roundTrip", reloaded.IsFavorite(f1) && !reloaded.IsFavorite(m1) && reloaded.Count == 1);

            // 再点一次取消
            fav.Toggle(f2);
            Check("fav.toggleOff", !fav.Toggle(f1) && !fav.IsFavorite(f1) && fav.IsFavorite(f2) && changed == 3);

            // 置顶：收藏在前、其余在后，组内保持原顺序
            var rows = new List<StyleRow> { other, f1, f2, m1 };
            var pinned = fav.Pin(rows).Select(FavoritesStore.KeyOf).ToList();
            Eq("fav.pinFirst", "Pants_003|F", pinned[0]);
            Eq("fav.pinStable", "Helm_002|F,Tops_001|F,Tops_001|M", string.Join(",", pinned.Skip(1)));
            // 不改原集合
            Eq("fav.pinDoesNotMutate", "Helm_002|F", FavoritesStore.KeyOf(rows[0]));

            // 无名称的行也能收藏（金色仍斜体只是 UI 样式）
            Check("fav.noItemName", fav.Toggle(other) && fav.IsFavorite(other));

            // NPC 收藏：同一份 Items（键 npc:<id>），按 NPC 置顶
            var n1 = new NpcEntry("甲", 1001, null, []);
            var n2 = new NpcEntry("乙", 1002, null, []);
            Eq("fav.npcKey", "npc:1001", FavoritesStore.KeyOfNpc(n1));
            Check("fav.npcToggle", fav.ToggleNpc(n1) && fav.IsFavoriteNpc(n1) && !fav.IsFavoriteNpc(n2));
            var npcPinned = fav.PinNpcs(new[] { n2, n1 }).Select(e => e.Id).ToList();
            Eq("fav.npcPinFirst", 1001u, npcPinned[0]);
            Eq("fav.npcPinStable", 1002u, npcPinned[1]);
            var reloadedNpc = new FavoritesStore(path);
            Check("fav.npcRoundTrip", reloadedNpc.IsFavoriteNpc(n1) && !reloadedNpc.IsFavoriteNpc(n2));

            // 坏文件：当空表，不崩
            var broken = Path.Combine(root, "broken.json");
            File.WriteAllText(broken, "{ not json");
            var brokenStore = new FavoritesStore(broken);
            Check("fav.corruptEmpty", brokenStore.Count == 0 && !brokenStore.IsFavorite(f1));

            // 高版本文件：只读不写（原文件不动）、备份一份
            var newer = Path.Combine(root, "newer.json");
            var raw = "{\"Version\":99,\"Items\":[\"Tops_001|F\"]}";
            File.WriteAllText(newer, raw);
            var newerStore = new FavoritesStore(newer);
            Check("fav.newerEmpty", newerStore.Count == 0);
            newerStore.Toggle(f1);
            Eq("fav.newerReadOnly", raw, File.ReadAllText(newer));
            Check("fav.newerBackup", Directory.GetFiles(root, "newer.json.v99-backup-*.json").Length == 1);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
