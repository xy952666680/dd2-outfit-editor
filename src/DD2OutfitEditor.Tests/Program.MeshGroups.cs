using System.Numerics;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    /// <summary>
    /// 网格分组手术（<see cref="MeshGroupSurgery"/>）的纯逻辑：连通块、LOD 连通块映射、计划校验。
    /// 字节级手术（REE-Lib 读 → 重排缓冲 → 写回 → 读回三角形签名）在离线 console 里对着真实网格验过，见 docs/mesh-gid-split.md。
    /// </summary>
    private static void MeshGroupSurgeryPure()
    {
        // ---- 连通块：按三角形共用顶点 union-find；未引用顶点 = -1；号按最小顶点号排 ----
        {
            var (labels, count) = MeshGroupSurgery.ComponentLabels(4, [0, 1, 2]);
            Eq("comp.one.count", 1, count);
            Eq("comp.one.v0", 0, labels[0]);
            Eq("comp.one.v2", 0, labels[2]);
            Eq("comp.one.unused", -1, labels[3]);

            var (two, twoCount) = MeshGroupSurgery.ComponentLabels(6, [0, 1, 2, 3, 4, 5]);
            Eq("comp.two.count", 2, twoCount);
            Eq("comp.two.first", 0, two[0]);
            Eq("comp.two.second", 1, two[3]);

            var (shared, sharedCount) = MeshGroupSurgery.ComponentLabels(5, [0, 1, 2, 2, 3, 4]);
            Eq("comp.shared.count", 1, sharedCount);
            Eq("comp.shared.v4", 0, shared[4]);

            // 三角形顺序不影响编号（按最小顶点号排序）
            var (ordered, _) = MeshGroupSurgery.ComponentLabels(6, [3, 4, 5, 0, 1, 2]);
            Eq("comp.order.v0", 0, ordered[0]);
            Eq("comp.order.v3", 1, ordered[3]);
        }

        // ---- LOD 连通块映射：质心最近投票，多数归边 + 纯度 ----
        {
            var fineCen = new List<Vector3> { new(0, 0, 0), new(10, 0, 0) };
            var fineComp = new List<int> { 0, 1 };

            var (map, purity) = MeshGroupSurgery.MapCoarseComponents(
                fineCen, fineComp, 2,
                new List<Vector3> { new(0.1f, 0, 0) }, new List<int> { 0 }, 1);
            Eq("lodmap.near", 0, map[0]);
            Eq("lodmap.near.purity", 1f, purity[0]);

            // 粗连通块 0 = 3 个三角形贴近细连通块 1、1 个贴近细连通块 0 → 归 1（0.75）
            var (map2, purity2) = MeshGroupSurgery.MapCoarseComponents(
                fineCen, fineComp, 2,
                new List<Vector3> { new(10, 0, 0), new(10.1f, 0, 0), new(9.9f, 0, 0), new(0.2f, 0, 0) },
                new List<int> { 0, 0, 0, 0 }, 1);
            Eq("lodmap.majority", 1, map2[0]);
            Check("lodmap.majority.purity", Math.Abs(purity2[0] - 0.75f) < 1e-4f, $"purity={purity2[0]}");

            // 两个粗连通块各自映射
            var (map3, _) = MeshGroupSurgery.MapCoarseComponents(
                fineCen, fineComp, 2,
                new List<Vector3> { new(0, 0, 0), new(10, 0, 0) },
                new List<int> { 0, 1 }, 2);
            Eq("lodmap.two.a", 0, map3[0]);
            Eq("lodmap.two.b", 1, map3[1]);
        }

        // ---- LOD submesh 配对：按组 + 几何，不按下标（实机 tops_621_bd_f：LOD0 14 条 / LOD1 13 条）----
        {
            static string Sig(int[] m) => string.Join(",", m);
            var same = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(0, new Vector3(0, 0, 0), 1f), new LodSubmeshShape(0, new Vector3(1, 0, 0), 1f), new LodSubmeshShape(10, new Vector3(0, 0, 0), 2f)],
                [new LodSubmeshShape(0, new Vector3(0, 0, 0), 1f), new LodSubmeshShape(0, new Vector3(1, 0, 0), 1f), new LodSubmeshShape(10, new Vector3(0, 0, 0), 2f)]);
            Eq("lodmatch.identity.err", null, same.Error);
            Eq("lodmatch.identity", "0,1,2", Sig(same.LodToSource));

            // 组内顺序不同（tops_621_bd_f 的 Group 0：LOD0 Buckle→Belt，LOD1 Belt→Buckle）
            var swapped = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(0, new Vector3(0, 0, 0), 1f), new LodSubmeshShape(0, new Vector3(1, 0, 0), 1f)],
                [new LodSubmeshShape(0, new Vector3(1, 0, 0), 1f), new LodSubmeshShape(0, new Vector3(0, 0, 0), 1f)]);
            Eq("lodmatch.swap.err", null, swapped.Error);
            Eq("lodmatch.swap", "1,0", Sig(swapped.LodToSource));

            // 粗模删掉小件（tops_621_bd_f 的 Group 20：LOD0 Shoulder+Buckle，LOD1 只剩 Shoulder）
            var dropped = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(20, new Vector3(0, 0, 0), 0.3f), new LodSubmeshShape(20, new Vector3(0.2f, 0.1f, 0), 0.05f)],
                [new LodSubmeshShape(20, new Vector3(0.01f, 0, 0), 0.29f)]);
            Eq("lodmatch.drop.err", null, dropped.Error);
            Eq("lodmatch.drop", "0", Sig(dropped.LodToSource));

            // 小件在前、大件在后：粗模那一条要配到后一条（2 → 下标 1），没配上的 LOD0 不出现
            var dropped2 = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(20, new Vector3(0.2f, 0.1f, 0), 0.05f), new LodSubmeshShape(20, new Vector3(0, 0, 0), 0.3f)],
                [new LodSubmeshShape(20, new Vector3(0.01f, 0, 0), 0.29f)]);
            Eq("lodmatch.drop.first", "1", Sig(dropped2.LodToSource));

            // 空 submesh（Size < 0）不抢配对
            var empty = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(0, Vector3.Zero, -1f), new LodSubmeshShape(0, new Vector3(5, 0, 0), 1f)],
                [new LodSubmeshShape(0, new Vector3(5, 0.01f, 0), 1f)]);
            Eq("lodmatch.emptySub", "1", Sig(empty.LodToSource));

            // 粗模比 LOD0 多 / 出现 LOD0 没有的组号 → 拒写（不丢几何）
            var more = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(10, new Vector3(0, 0, 0), 1f)],
                [new LodSubmeshShape(10, new Vector3(0, 0, 0), 1f), new LodSubmeshShape(10, new Vector3(1, 0, 0), 1f)]);
            Eq("lodmatch.more", "lod_submesh_unmatched", more.Error);
            var badGid = MeshGroupSurgery.MatchLodSubmeshes(
                [new LodSubmeshShape(10, new Vector3(0, 0, 0), 1f)],
                [new LodSubmeshShape(11, new Vector3(0, 0, 0), 1f)]);
            Eq("lodmatch.badGid", "lod_submesh_unmatched", badGid.Error);
        }

        // ---- 计划校验 ----
        {
            var tree = new MeshTree(1, ["m0", "m1", "m2"],
            [
                new MeshTreeNode(13,
                [
                    new MeshTreeSubmesh(0, 13, 0, "m0", 100, 50,
                        [new MeshTreeComponent(0, 60, 30), new MeshTreeComponent(1, 40, 20)]),
                ]),
                new MeshTreeNode(14,
                [
                    new MeshTreeSubmesh(1, 14, 1, "m1", 50, 20, [new MeshTreeComponent(0, 50, 20)]),
                ]),
            ]);

            var valid = new MeshPlan(
            [
                new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0])]),
                new MeshPlanGroup(14, [new MeshPlanSubmesh(1, [0])]),
                new MeshPlanGroup(60, [new MeshPlanSubmesh(0, [1])]),
            ]);
            Eq("plan.valid", null, MeshGroupSurgery.ValidatePlan(tree, valid));

            // 合并到同一组：多条 submesh 在同一 gid 下合法
            var merged = new MeshPlan(
            [
                new MeshPlanGroup(13,
                [
                    new MeshPlanSubmesh(0, [0, 1]),
                    new MeshPlanSubmesh(1, [0]),
                ]),
            ]);
            Eq("plan.merged", null, MeshGroupSurgery.ValidatePlan(tree, merged));

            Eq("plan.noGroups", "plan_no_groups", MeshGroupSurgery.ValidatePlan(tree, new MeshPlan([])));
            Eq("plan.badGid", "plan_bad_gid",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(64, [new MeshPlanSubmesh(0, [0, 1]), new MeshPlanSubmesh(1, [0])]),
                ])));
            Eq("plan.dupGid", "plan_dup_gid",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0])]),
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [1]), new MeshPlanSubmesh(1, [0])]),
                ])));
            // 空组（组管理新开的占位组）现在允许落盘：0 条 submesh 的组
            Eq("plan.emptyGroupOk", null,
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0, 1]), new MeshPlanSubmesh(1, [0])]),
                    new MeshPlanGroup(60, []),
                ])));
            Eq("plan.emptySubmesh", "plan_empty_submesh",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0, 1]), new MeshPlanSubmesh(1, [])]),
                ])));
            Eq("plan.badSource", "plan_bad_source",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(9, [0])]),
                ])));
            Eq("plan.badComponent", "plan_bad_component",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0, 1, 5]), new MeshPlanSubmesh(1, [0])]),
                ])));
            Eq("plan.dupComponent", "plan_dup_component",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0]), new MeshPlanSubmesh(1, [0])]),
                    new MeshPlanGroup(60, [new MeshPlanSubmesh(0, [0, 1])]),
                ])));
            Eq("plan.missingComponent", "plan_missing_component",
                MeshGroupSurgery.ValidatePlan(tree, new MeshPlan(
                [
                    new MeshPlanGroup(13, [new MeshPlanSubmesh(0, [0]), new MeshPlanSubmesh(1, [0])]),
                ])));
        }

        MeshGroupDraftOps();
    }

    /// <summary>分组草稿（拖拽语义）：新建组 / 换组 / 合并 / 自动建 submesh / 空 submesh 与空组自动删。</summary>
    private static void MeshGroupDraftOps()
    {
        static MeshTree Tree() => new(1, ["m0", "m1"],
        [
            new MeshTreeNode(13,
            [
                new MeshTreeSubmesh(0, 13, 0, "m0", 100, 50,
                    [new MeshTreeComponent(0, 60, 30), new MeshTreeComponent(1, 40, 20)]),
            ]),
            new MeshTreeNode(14,
            [
                new MeshTreeSubmesh(1, 14, 1, "m1", 50, 20, [new MeshTreeComponent(0, 50, 20)]),
            ]),
        ]);

        // 初始草稿不算改动；立一个空组就算改动（空组也进计划、要落盘）
        var draft = new MeshGroupDraft(Tree());
        Check("draft.clean", !draft.IsDirty);
        var gid = draft.NewGroup();
        Eq("draft.newGroup.gid", 0, gid);
        Eq("draft.newGroup.count", 3, draft.Groups.Count);
        Check("draft.newGroup.dirty", draft.IsDirty);
        Eq("draft.plan.emptyKept", 3, draft.ToPlan().Groups.Count);
        Check("draft.newGroup.planValid", MeshGroupSurgery.ValidatePlan(draft.Tree, draft.ToPlan()) == null);
        draft.Restore(draft.Snapshot());
        Check("draft.restore", draft.IsDirty);

        // 连通块拖进新组：自动建 submesh；源 submesh 还有剩就不删
        Check("draft.moveComp", draft.MoveComponent(13, 0, 0, 0));
        Check("draft.moveComp.dirty", draft.IsDirty);
        var g0 = draft.Groups.First(g => g.Gid == 0);
        Eq("draft.moveComp.newSub", 1, g0.Submeshes.Count);
        Eq("draft.moveComp.newSub.source", 0, g0.Submeshes[0].Source);
        Eq("draft.moveComp.newSub.comps", "0", string.Join(",", g0.Submeshes[0].Components));
        Eq("draft.moveComp.left", "1", string.Join(",", draft.Groups.First(g => g.Gid == 13).Submeshes[0].Components));

        // 再把剩下的连通块也拖过去：源 submesh 空了自动删、源组空了跟着删；目标组同源 submesh 吸收合并
        Check("draft.moveComp2", draft.MoveComponent(13, 0, 1, 0));
        Check("draft.emptySubmesh.removed", draft.Groups.All(g => g.Gid != 13));
        g0 = draft.Groups.First(g => g.Gid == 0);
        Eq("draft.absorb.count", 1, g0.Submeshes.Count);
        Eq("draft.absorb.comps", "0,1", string.Join(",", g0.Submeshes[0].Components));
        Eq("draft.planValid", null, MeshGroupSurgery.ValidatePlan(draft.Tree, draft.ToPlan()));

        // 组拖到组 = 合并（源组删掉）
        Check("draft.merge", draft.MergeGroup(14, 0));
        Eq("draft.merge.groups", 1, draft.Groups.Count);
        Eq("draft.merge.subs", 2, draft.Groups[0].Submeshes.Count);
        Eq("draft.merge.planValid", null, MeshGroupSurgery.ValidatePlan(draft.Tree, draft.ToPlan()));

        // submesh 拖到组 = 整条换组；源组空了删
        var d2 = new MeshGroupDraft(Tree());
        Check("draft.moveSub", d2.MoveSubmesh(13, 0, 14));
        Check("draft.moveSub.srcGone", d2.Groups.All(g => g.Gid != 13));
        Eq("draft.moveSub.targetSubs", 2, d2.Groups.First(g => g.Gid == 14).Submeshes.Count);
        Eq("draft.moveSub.planValid", null, MeshGroupSurgery.ValidatePlan(d2.Tree, d2.ToPlan()));

        // 拖到自己组 = 不动作；非法编号 = false
        Check("draft.sameGroup.noop", !d2.MoveSubmesh(14, 0, 14));
        Check("draft.badGid.noop", !d2.MoveComponent(14, 0, 0, 99));

        // 快照 / 还原（底栏「撤销 / 重做」按步回退用）：还原回哪一步就是那一步的结构
        static string Sig(MeshGroupDraft d) => string.Join("|", d.Groups.Select(g =>
            g.Gid + ":" + string.Join(",", g.Submeshes.Select(s =>
                s.Source + "[" + string.Join(",", s.Components) + "]"))));
        var d3 = new MeshGroupDraft(Tree());
        var snap0 = d3.Snapshot();
        Eq("snap.initial", "13:0[0,1]|14:1[0]", Sig(d3));
        Check("snap.move1", d3.MoveComponent(13, 0, 0, 14));
        var snap1 = d3.Snapshot();
        Eq("snap.after1", "13:0[1]|14:1[0],0[0]", Sig(d3));
        Check("snap.move2", d3.MoveComponent(13, 0, 1, 14));
        Eq("snap.after2", "14:1[0],0[0,1]", Sig(d3));
        d3.Restore(snap1);
        Eq("snap.undo2", "13:0[1]|14:1[0],0[0]", Sig(d3));
        Check("snap.undo2.dirty", d3.IsDirty);
        d3.Restore(snap0);
        Eq("snap.undo1", "13:0[0,1]|14:1[0]", Sig(d3));
        Check("snap.undo1.clean", !d3.IsDirty);

        // 组管理（弹窗一次确定）：改名 = 改组号；关闭 = 删空组（含 submesh 不能关）；新增空组；同批互换；冲突拒绝
        var g1 = new MeshGroupDraft(Tree());
        Check("gedit.rename", g1.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(13, 5, true)], []));
        Eq("gedit.rename.sig", "5:0[0,1]|14:1[0]", Sig(g1));
        Check("gedit.rename.dirty", g1.IsDirty);
        Check("gedit.rename.collide", !g1.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(5, 14, true)], []));
        Check("gedit.rename.range", !g1.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(5, 64, true)], []));
        Check("gedit.rename.missing", !g1.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(9, 10, true)], []));
        Check("gedit.deleteNonEmpty", !g1.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(5, 5, false)], []));
        Check("gedit.noop", !g1.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(5, 5, true), new MeshGroupDraft.GroupEdit(14, 14, true)], []));

        // 同批互换组号（两段改号，不能互相踩）
        var g2 = new MeshGroupDraft(Tree());
        Check("gedit.swap", g2.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(13, 14, true), new MeshGroupDraft.GroupEdit(14, 13, true)], []));
        Eq("gedit.swap.sig", "14:0[0,1]|13:1[0]", Sig(g2));

        // 空组：可关闭（删除）；可新增；删除释放的组号同一批里能给别的组
        var g3 = new MeshGroupDraft(Tree());
        Eq("gedit.newGroup", 0, g3.NewGroup());
        Check("gedit.deleteEmpty", g3.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(0, 0, false)], []));
        Eq("gedit.deleteEmpty.sig", "13:0[0,1]|14:1[0]", Sig(g3));
        Check("gedit.deleteEmpty.clean", !g3.IsDirty);
        Check("gedit.add", g3.ApplyGroupEdits([], [15]));
        Eq("gedit.add.sig", "13:0[0,1]|14:1[0]|15:", Sig(g3));
        Check("gedit.add.dirty", g3.IsDirty);                           // 空组进计划（要落盘），算改动
        Check("gedit.add.collideStay", !g3.ApplyGroupEdits([], [13]));
        Check("gedit.add.dupAdd", !g3.ApplyGroupEdits([], [15]));
        Check("gedit.combined", g3.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(13, 30, true), new MeshGroupDraft.GroupEdit(15, 15, false)], [0]));
        Eq("gedit.combined.sig", "0:|30:0[0,1]|14:1[0]", Sig(g3));
        Check("gedit.takeFreedGid", g3.ApplyGroupEdits([new MeshGroupDraft.GroupEdit(14, 15, true), new MeshGroupDraft.GroupEdit(0, 0, false)], []));
        Eq("gedit.takeFreedGid.sig", "30:0[0,1]|15:1[0]", Sig(g3));

        // 新开的组按组号插进列表（最前 / 中间 / 末尾），不追加到末尾
        var g4 = new MeshGroupDraft(Tree());
        Check("gedit.add.front", g4.ApplyGroupEdits([], [0]));
        Eq("gedit.add.front.sig", "0:|13:0[0,1]|14:1[0]", Sig(g4));
        Check("gedit.add.end", g4.ApplyGroupEdits([], [15]));
        Eq("gedit.add.end.sig", "0:|13:0[0,1]|14:1[0]|15:", Sig(g4));
        Check("gedit.add.middle", g4.ApplyGroupEdits([], [5]));
        Eq("gedit.add.middle.sig", "0:|5:|13:0[0,1]|14:1[0]|15:", Sig(g4));
        var g5 = new MeshGroupDraft(Tree());
        Check("gedit.add.multi", g5.ApplyGroupEdits([], [20, 5]));
        Eq("gedit.add.multi.sig", "5:|13:0[0,1]|14:1[0]|20:", Sig(g5));

        // 多选一起挪（高亮选项一次性拖动）：一批连通块一次进目标组；同组的 / 重复的 / 目标不存在的跳过
        var m1 = new MeshGroupDraft(Tree());
        Check("draft.multiMove", m1.MoveComponents([(13, 0, 0), (14, 1, 0)], 14));
        Eq("draft.multiMove.sig", "13:0[1]|14:1[0],0[0]", Sig(m1));
        var m2 = new MeshGroupDraft(Tree());
        Check("draft.multiMove.whole", m2.MoveComponents([(13, 0, 0), (13, 0, 1)], 14));
        Eq("draft.multiMove.whole.sig", "14:1[0],0[0,1]", Sig(m2));
        var m3 = new MeshGroupDraft(Tree());
        Check("draft.multiMove.sameGid", !m3.MoveComponents([(13, 0, 0), (13, 0, 1)], 13));
        Eq("draft.multiMove.sameGid.sig", "13:0[0,1]|14:1[0]", Sig(m3));
        Check("draft.multiMove.empty", !m3.MoveComponents([], 14));
        Check("draft.multiMove.dup", m3.MoveComponents([(13, 0, 0), (13, 0, 0)], 14));
        Eq("draft.multiMove.dup.sig", "13:0[1]|14:1[0],0[0]", Sig(m3));
        Check("draft.multiMove.noTarget", !m3.MoveComponents([(14, 1, 0)], 99));
        Eq("draft.multiMove.noTarget.sig", "13:0[1]|14:1[0],0[0]", Sig(m3));
    }
}
