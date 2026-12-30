using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

/// <summary>
/// NPC 编辑树（Web/NpcEditTreeViews.cs）与按叶子命令 / 导出 EditsFor 的护栏：
/// 树形与三态选中纯逻辑、分组只列改过的叶子、按叶子保存 / 丢弃 / 恢复互不串台、导出只带选中的叶子。
/// </summary>
internal static partial class Program
{
    private static void NpcEditTreeTests()
    {
        // ── 纯逻辑：树形 / 三态 / 全选全不选 / 单叶 / 范围选 / 叶子键 ──
        {
            var a = new NpcEditLeaf(new NpcLeafRef(7, NpcLeafKind.Appearance, 1), null);
            var b = new NpcEditLeaf(new NpcLeafRef(7, NpcLeafKind.Costume, 0), null);
            var c = new NpcEditLeaf(new NpcLeafRef(8, NpcLeafKind.Costume, 2), null);
            var g7 = new NpcEditGroup(7, "ch000007", "F", 2, [a, b]);
            var g8 = new NpcEditGroup(8, "ch000008", "M", 1, [c]);
            IReadOnlyList<NpcEditGroup> groups = [g7, g8];

            var ka = NpcLeafKeys.Of(a.Ref);
            var kb = NpcLeafKeys.Of(b.Ref);
            var kc = NpcLeafKeys.Of(c.Ref);
            Eq("tree.key.appearance", "7|a|1", ka);
            Eq("tree.key.costume", "7|c|0", kb);
            Check("tree.key.parse", NpcLeafKeys.TryParse(kb, out var parsed) && parsed == b.Ref);
            Check("tree.key.parseBad", !NpcLeafKeys.TryParse("7|x|0", out _) && !NpcLeafKeys.TryParse(null, out _));

            Eq("tree.appearanceText.noname", "p2", NpcEditTreeLogic.AppearanceText(a));
            Eq("tree.appearanceText.name", "科洛维丝",
                NpcEditTreeLogic.AppearanceText(new NpcEditLeaf(new NpcLeafRef(7, NpcLeafKind.Appearance, 0), "科洛维丝")));

            var rows = NpcEditTreeLogic.Flatten(groups);
            Eq("tree.flat.count", 5, rows.Count);
            Check("tree.flat.order", rows[0].IsGroup && rows[1].Leaf == a && rows[2].Leaf == b && rows[3].IsGroup && rows[4].Leaf == c);

            var sel = new HashSet<string>(StringComparer.Ordinal);
            Eq("tree.check.none", NpcGroupCheck.None, NpcEditTreeLogic.CheckOf(sel, g7));
            NpcEditTreeLogic.ToggleLeaf(sel, a.Ref);
            Eq("tree.check.partial", NpcGroupCheck.Partial, NpcEditTreeLogic.CheckOf(sel, g7));
            NpcEditTreeLogic.ToggleGroup(sel, g7);          // 部分选中 → 点父行 = 全选
            Eq("tree.check.all", NpcGroupCheck.All, NpcEditTreeLogic.CheckOf(sel, g7));
            Eq("tree.toggleGroup.allCount", 2, sel.Count);
            NpcEditTreeLogic.ToggleGroup(sel, g7);          // 已全选 → 点父行 = 全不选
            Eq("tree.toggleGroup.clear", 0, sel.Count);

            sel.Add(ka);
            NpcEditTreeLogic.SelectRange(sel, rows, 1, 4);  // 平铺行 1..4 = 叶子 a、叶子 b、组 8 的父行（→ 它的叶子 c）、叶子 c
            Check("tree.range", sel.SetEquals([ka, kb, kc]), string.Join(",", sel));
            NpcEditTreeLogic.SelectRange(sel, rows, 3, 3);  // 父行 → 它的全部叶子
            Check("tree.range.group", sel.SetEquals([kc]));
            Eq("tree.byNpc", "7:8", string.Join(":", NpcEditTreeLogic.ByNpc([ka, kb, kc]).Select(x => x.Key)));
        }

        // ── 状态：分组只列改过的叶子 / 按叶子保存・丢弃・恢复 / 导出 EditsFor 按叶子收窄 / 落盘 ──
        {
            var root = Path.Combine(Path.GetTempPath(), "dd2-npctree-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var host = new AppHost();
                host.Npcs.UseEntries([
                    new NpcEntry("科洛维丝", 819194497u, "hair_001", [Costume(0), Costume(1)],
                        "Female", "Human", true,
                        [new NpcAppearance(0, "科洛维丝", "Female", "Human", "hair_001", []),
                         new NpcAppearance(1, null, "Female", "Human", null, [])],
                        "ch300011"),
                    new NpcEntry("ch300022", 1002u, null, [Costume(0)], "Male", "Human", false,
                        [new NpcAppearance(0, null, "Male", "Human", null, [])], "ch300022"),
                ]);
                var ws = new WorkspaceState(host, new EditStore());
                var store = new NpcEditStore(root);
                var app = new AppState(ws, host, store, null, null, null);
                var preset = new NpcPresetState(app);

                // 草稿：NPC 819194497 改了外观 p2 的头发 + 套1 / 套2 各一个槽；另一只 NPC 也改一个槽
                preset.Select(819194497u, 0);
                preset.SelectCostume(0);
                preset.SetSlot("Pants", "Pants_020");
                preset.SelectCostume(1);
                preset.SetSlot("Tops", "Tops_010");
                preset.Select(819194497u, 1);
                preset.SetHair("hair_028");
                preset.Select(1002u, 0);
                preset.SetSlot("Tops", "Tops_099");

                var draftGroups = preset.DraftEditGroups();
                Eq("tree.drafts.groups", 2, draftGroups.Count);
                var dg = draftGroups.First(g => g.NpcId == 819194497u);
                Eq("tree.drafts.label", "ch300011", dg.Label);
                Eq("tree.drafts.gender", "F", dg.GenderCode ?? "");
                Eq("tree.drafts.leaves", "a1,c0,c1", LeafCodes(dg));
                Eq("tree.drafts.nonameLeaf", "p2", NpcEditTreeLogic.AppearanceText(dg.Leaves[0]));
                // 点选中的空草稿（Select 建的基线草稿）不算改动：NPC 1002 的树只有 c0 一个叶子
                Eq("tree.drafts.second", "c0", LeafCodes(draftGroups.First(g => g.NpcId == 1002u)));

                // 按叶子保存 p2 的头发：只有 p2 进已应用，套1 / 套2 的草稿还在；别的 NPC 草稿不动
                var leafApp1 = dg.Leaves[0].Ref;
                var leafCos0 = dg.Leaves[1].Ref;
                var leafCos1 = dg.Leaves[2].Ref;
                Check("tree.saveLeaf.changed", preset.ApplyNpcDraftLeaves(819194497u, [leafApp1]));
                var applied = preset.AppliedEditGroups().First(g => g.NpcId == 819194497u);
                Eq("tree.saveLeaf.applied", "a1", LeafCodes(applied));
                Eq("tree.saveLeaf.draftLeft", "c0,c1", LeafCodes(preset.DraftEditGroups().First(g => g.NpcId == 819194497u)));
                Check("tree.saveLeaf.saved", File.Exists(store.FilePath) && File.ReadAllText(store.FilePath).Contains("hair"));
                Check("tree.saveLeaf.otherNpcDraft", preset.HasDraft(1002u));

                // 按叶子保存套2：已应用 = a1 + c1，草稿只剩 c0
                Check("tree.saveCos1.changed", preset.ApplyNpcDraftLeaves(819194497u, [leafCos1]));
                applied = preset.AppliedEditGroups().First(g => g.NpcId == 819194497u);
                Eq("tree.saveCos1.applied", "a1,c1", LeafCodes(applied));
                Eq("tree.saveCos1.draftLeft", "c0", LeafCodes(preset.DraftEditGroups().First(g => g.NpcId == 819194497u)));

                // 导出 EditsFor：选 a1 + c1 → 一条 NpcEdit（套 2 = CostumeIndex 2）带该套槽位 + 只带 p2 的头发
                var edits = preset.EditsFor([leafApp1, leafCos1]);
                Eq("tree.edits.count", 1, edits.Count);
                var e = edits[0];
                Eq("tree.edits.id", 819194497u, e.NpcId);
                Eq("tree.edits.costumeIndex", 2, e.CostumeIndex);
                Eq("tree.edits.tops", "Tops_010", e.Styles["Tops"]);
                Check("tree.edits.noPants", !e.Styles.ContainsKey("Pants"));
                Eq("tree.edits.hairCount", 1, e.Hairs?.Count ?? 0);
                Eq("tree.edits.hairApp", 1, e.Hairs![0].AppearanceIndex);
                Eq("tree.edits.hair", "hair_028", e.Hairs[0].Style ?? "");
                // 只选外观叶：兜底 CostumeIndex 1 + 空 Styles，头发照带
                var edits2 = preset.EditsFor([leafApp1]);
                Eq("tree.edits.appOnly.count", 1, edits2.Count);
                Eq("tree.edits.appOnly.costume", 1, edits2[0].CostumeIndex);
                Eq("tree.edits.appOnly.styles", 0, edits2[0].Styles.Count);
                Check("tree.edits.appOnly.hair", edits2[0].Hairs is { Count: 1 });
                // 没选任何叶子 = 空
                Eq("tree.edits.none", 0, preset.EditsFor([]).Count);

                // 按叶子丢弃草稿（c0）：不碰已应用、不写盘
                var jsonBefore = File.ReadAllText(store.FilePath);
                Check("tree.cancelLeaf.dropped", preset.CancelNpcDraftLeaves(819194497u, [leafCos0]));
                Check("tree.cancelLeaf.draftGone", !preset.HasDraft(819194497u));
                Eq("tree.cancelLeaf.appliedKept", "a1,c1",
                    LeafCodes(preset.AppliedEditGroups().First(g => g.NpcId == 819194497u)));
                Eq("tree.cancelLeaf.noWrite", jsonBefore, File.ReadAllText(store.FilePath));

                // 按叶子恢复已应用（a1）：只删头发，c1 留着；再恢复同一片 = false（不重复写）
                Check("tree.restoreLeaf.removed", preset.RestoreNpcLeaves(819194497u, [leafApp1]));
                Eq("tree.restoreLeaf.left", "c1",
                    LeafCodes(preset.AppliedEditGroups().First(g => g.NpcId == 819194497u)));
                Eq("tree.restoreLeaf.hairGone", 0, preset.EditsFor([leafApp1]).Count);
                Check("tree.restoreLeaf.missing", !preset.RestoreNpcLeaves(819194497u, [leafApp1]));

                // 落盘后重开一份 AppState：剩下的已应用只有 c1（1002 的草稿没提交，不进盘）
                var app2 = new AppState(ws, host, new NpcEditStore(root), null, null, null);
                var applied2 = app2.AppliedEditGroups();
                Eq("tree.reload.groups", 1, applied2.Count);
                Eq("tree.reload.leaves", "c1", LeafCodes(applied2[0]));
                preset.Dispose();
                ws.Dispose();
                app2.Dispose();
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { /* 清理失败不算用例失败 */ }
            }
        }
    }

    /// <summary>叶子列表压成 `a0,c1` 这种短串（断言用）。</summary>
    private static string LeafCodes(NpcEditGroup group) =>
        string.Join(",", group.Leaves.Select(l => (l.Ref.Kind == NpcLeafKind.Appearance ? "a" : "c") + l.Ref.Index));

    private static NpcCostume Costume(int index) => new(index, new Dictionary<string, uint>(StringComparer.Ordinal));
}
