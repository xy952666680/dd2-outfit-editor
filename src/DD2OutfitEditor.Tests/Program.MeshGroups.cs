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
            Eq("plan.emptyGroup", "plan_empty_group",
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
    }
}
