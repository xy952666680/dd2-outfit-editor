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

            // NPC 外观条目收藏：键 npc:<id>#p<N>（P1/P2 各收各的；旧 npc:<id> 键载入时丢弃）
            var npcApp1 = new NpcAppearance(0, "甲", "Female", "Human", null, []);
            var npcApp2 = new NpcAppearance(1, "乙", "Female", "Human", null, []);
            var n1 = new NpcEntry("甲", 1001, null, [], Appearances: [npcApp1, npcApp2]);
            var n2 = new NpcEntry("乙", 1002, null, [], Appearances: [new NpcAppearance(0, "乙", "Male", "Human", null, [])]);
            var nr1 = new NpcRow(n1, npcApp1);
            var nr1b = new NpcRow(n1, npcApp2);
            var nr2 = new NpcRow(n2, n2.AllAppearances[0]);
            Eq("fav.npcKey", "npc:1001#p1", FavoritesStore.KeyOfNpcAppearance(nr1));
            Eq("fav.npcKeyP2", "npc:1001#p2", FavoritesStore.KeyOfNpcAppearance(nr1b));
            Check("fav.npcToggle", fav.ToggleNpcAppearance(nr1) && fav.IsFavoriteNpcAppearance(nr1) &&
                                   !fav.IsFavoriteNpcAppearance(nr1b) && !fav.IsFavoriteNpcAppearance(nr2));
            Check("fav.npcAnyAppearance", fav.IsFavoriteAnyAppearance(n1) && !fav.IsFavoriteAnyAppearance(n2));
            var npcRowsPinned = fav.PinRows(new[] { nr2, nr1b, nr1 }).Select(FavoritesStore.KeyOfNpcAppearance).ToList();
            Eq("fav.npcPinRowFirst", "npc:1001#p1", npcRowsPinned[0]);
            Eq("fav.npcPinRowStable", "npc:1002#p1,npc:1001#p2", string.Join(",", npcRowsPinned.Skip(1)));
            var npcPinned = fav.PinNpcs(new[] { n2, n1 }).Select(e => e.Id).ToList();
            Eq("fav.npcPinFirst", 1001u, npcPinned[0]);
            Eq("fav.npcPinStable", 1002u, npcPinned[1]);
            var reloadedNpc = new FavoritesStore(path);
            Check("fav.npcRoundTrip", reloadedNpc.IsFavoriteNpcAppearance(nr1) && !reloadedNpc.IsFavoriteNpcAppearance(nr1b) &&
                                      !reloadedNpc.IsFavoriteNpcAppearance(nr2));
            // 旧版键 npc:<id>（整只 NPC 收藏）不再识别：载入时丢弃
            var legacyPath = Path.Combine(root, "legacy.json");
            File.WriteAllText(legacyPath, "{\"Version\":1,\"Items\":[\"npc:1001\",\"npc:1002#p2\"]}");
            var legacyStore = new FavoritesStore(legacyPath);
            Check("fav.legacyNpcDropped", legacyStore.Count == 1 && legacyStore.Contains("npc:1002#p2") &&
                                          !legacyStore.IsFavoriteAnyAppearance(n1));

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
            Check("fav.newerIsReadOnly", newerStore.IsReadOnly);
            Check("fav.newerToggleRefused", !newerStore.Toggle(f1) && newerStore.Count == 0 && !newerStore.IsFavorite(f1));
            Eq("fav.newerReadOnly", raw, File.ReadAllText(newer));
            Check("fav.newerBackup", Directory.GetFiles(root, "newer.json.v99-backup-*.json").Length == 1);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
