using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using ReeLib;
using ReeLib.Mesh;
using ReeLib.MplyMesh;
using ViaColor = ReeLib.via.Color;

namespace DD2OutfitEditor.Core;

/// <summary>一个连通块（按三角形共用顶点 union-find 算出来的几何团）。<c>Id</c> 在所属 submesh 内从 0 起、按最小顶点号排序，稳定可复现。</summary>
public sealed record MeshTreeComponent(int Id, int VertexCount, int TriangleCount);

/// <summary>一条 submesh：<c>Index</c> = 在 LOD0 的扁平下标（= <c>MeshPlanSubmesh.Source</c>）。</summary>
public sealed record MeshTreeSubmesh(
    int Index, int Gid, int Material, string MaterialName,
    int VertexCount, int TriangleCount, IReadOnlyList<MeshTreeComponent> Components);

public sealed record MeshTreeNode(int Gid, IReadOnlyList<MeshTreeSubmesh> Submeshes);

/// <summary>一份网格 LOD0 的分组树：组（gid）→ submesh → 连通块。</summary>
public sealed record MeshTree(int LodCount, IReadOnlyList<string> Materials, IReadOnlyList<MeshTreeNode> Groups);

/// <summary>落盘计划里的一条 submesh：取自哪个源 submesh（LOD0 扁平下标）+ 要哪些连通块。</summary>
public sealed record MeshPlanSubmesh(int Source, IReadOnlyList<int> Components);

public sealed record MeshPlanGroup(int Gid, IReadOnlyList<MeshPlanSubmesh> Submeshes);

/// <summary>
/// 目标树（整份替换，不是增量）：每组的 gid + 每条输出 submesh 由「源 submesh + 连通块集合」组成。
/// 每个 LOD0 连通块必须恰好出现一次（校验在 <see cref="MeshGroupSurgery.ValidatePlan"/>）。
/// </summary>
public sealed record MeshPlan(IReadOnlyList<MeshPlanGroup> Groups);

/// <summary>
/// LODk ⇄ LOD0 的 submesh 配对摘要：所属组号 + 包围盒中心 + 包围盒对角线长（<c>Size &lt; 0</c> = 空 submesh）。
/// 低 LOD 会删掉小件 submesh、组内顺序也会变（实测 <c>tops_621_bd_f</c>：LOD0 14 条 / LOD1 13 条），
/// 所以只能按组 + 几何配，不能按下标配。
/// </summary>
public sealed record LodSubmeshShape(int Gid, Vector3 Center, float Size);

public sealed record MeshSurgeryResult(byte[]? Bytes, string? Error, IReadOnlyList<int> Gids, IReadOnlyList<string> Notes)
{
    public static MeshSurgeryResult Fail(string error, IReadOnlyList<string>? notes = null) =>
        new(null, error, [], notes ?? []);
}

/// <summary>
/// 网格分组（gid）结构手术：读树（LOD0 组 → submesh → 连通块）与按计划重建（改 gid / 换组 / 拆 submesh / 删空 submesh）。
///
/// 数据事实（实测，见 docs/mesh-gid-split.md）：
///   · 顶点/索引缓冲按「LOD0 全组 → LOD1 …」顺序扁平排布，子网格段首尾相接；
///   · submesh 不存 vertCount，读的时候按「同组下一条的 vertsIndexOffset」差出来 → 组内必须首尾相接；
///   · 每组 indicesCount = Σ(子网格 indicesCount + 偶数 pad)，submesh 里的 indicesCount 不含 pad；
///   · 多 LOD 时必须每个 LOD 同规则重排，否则近看新分组、远看旧分组。
///
/// 做法：把每条输出 submesh 变成一块（顶点集 + 三角形），按计划顺序把整段顶点/索引缓冲重排
/// （等价于「整份重写」），REE-Lib <c>WriteTo</c> 落字节后读回自证（三角形位置签名多重集必须逐条相同）。
/// </summary>
public static class MeshGroupSurgery
{
    public const int MaxGid = 63;

    /// <summary>
    /// 多 LOD 时 LODk 的连通块映射到 LOD0 连通块：按「质心最近三角形投票」的多数归边。
    /// 主导票占比低于这个值（且不是极小碎块）会在 notes 里记一条，供排查；不拒绝——实测 LOD1 碎块
    /// 常有 7/13、1/2 这种混合归属，严格拒绝会让绝大多数装备网格的连通块拖拽都做不了。
    /// </summary>
    public const float MinLodMapPurity = 0.6f;
    public const int SmallLodComponentTriangles = 4;

    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly FieldInfo VerSub = typeof(Submesh).GetField("Version", NP)!;
    private static readonly FieldInfo VerGrp = typeof(MeshGroup).GetField("Version", NP)!;
    private static readonly FieldInfo OffGrp = typeof(MeshGroup).GetField("meshVertexOffset", NP)!;

    // ───────────────────────────── 读树 ─────────────────────────────

    /// <summary>读 LOD0 的分组树（组 → submesh → 连通块）。读不了返回 null（不抛）。</summary>
    public static MeshTree? ReadTree(byte[] bytes, string entryPath)
    {
        try
        {
            using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
            var mf = new MeshFile(fh);
            mf.Read();
            return TreeOf(mf);
        }
        catch (Exception e)
        {
            AppPaths.Log($"mesh tree read failed ({entryPath}): {e.Message}");
            return null;
        }
    }

    private static MeshTree? TreeOf(MeshFile mf)
    {
        if (mf.MeshData?.LODs == null || mf.MeshData.LODs.Count == 0) return null;
        var lod = mf.MeshData.LODs[0];
        var materials = mf.MaterialNames.ToArray();
        var groups = new List<MeshTreeNode>(lod.MeshGroups.Count);
        var index = 0;
        foreach (var group in lod.MeshGroups)
        {
            var subs = new List<MeshTreeSubmesh>(group.Submeshes.Count);
            foreach (var sub in group.Submeshes)
            {
                var tris = LocalIndices(sub);
                var (labels, count) = ComponentLabels(sub.vertCount, tris);
                var vertexCounts = new int[count];
                var triCounts = new int[count];
                for (var v = 0; v < labels.Length; v++)
                    if (labels[v] >= 0) vertexCounts[labels[v]]++;
                for (var t = 0; t < tris.Length; t += 3)
                    triCounts[labels[tris[t]]]++;
                var comps = new List<MeshTreeComponent>(count);
                for (var c = 0; c < count; c++) comps.Add(new MeshTreeComponent(c, vertexCounts[c], triCounts[c]));
                var material = sub.materialIndex;
                subs.Add(new MeshTreeSubmesh(
                    index++, group.groupId, material,
                    material < materials.Length ? materials[material] : "",
                    sub.vertCount, tris.Length / 3, comps));
            }
            groups.Add(new MeshTreeNode(group.groupId, subs));
        }
        return new MeshTree(mf.MeshData.LODs.Count, materials, groups);
    }

    /// <summary>submesh 的三角形索引（归一化成相对本 submesh 的局部号；与 <c>MeshReader.Export</c> 同一套绝对/相对判定）。</summary>
    private static int[] LocalIndices(Submesh sub)
    {
        var raw = sub.Indices;
        var verts = sub.vertCount;
        var baseIdx = sub.vertsIndexOffset;
        var absOk = true;
        var relOk = true;
        for (var k = 0; k < raw.Length; k++)
        {
            int v0 = raw[k];
            if (v0 < baseIdx || v0 >= baseIdx + verts) absOk = false;
            if (v0 < 0 || v0 >= verts) relOk = false;
            if (!absOk && !relOk) break;
        }
        var result = new int[raw.Length];
        for (var k = 0; k < raw.Length; k++)
        {
            var local = absOk ? raw[k] - baseIdx : raw[k];
            result[k] = local >= 0 && local < verts ? local : 0;
        }
        return result;
    }

    /// <summary>
    /// 连通块标签：按三角形「共用顶点」做 union-find。返回每个顶点的连通块号（未引用的顶点 = -1），
    /// 连通块号从 0 起、按最小顶点号排序（稳定）。<paramref name="tris"/> 长度须是 3 的倍数。
    /// </summary>
    public static (int[] Labels, int Count) ComponentLabels(int vertexCount, int[] tris)
    {
        var parent = new int[vertexCount];
        for (var i = 0; i < vertexCount; i++) parent[i] = i;
        var used = new bool[vertexCount];

        int Find(int a)
        {
            while (parent[a] != a)
            {
                parent[a] = parent[parent[a]];
                a = parent[a];
            }
            return a;
        }
        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b) parent[b] = a;
        }

        for (var t = 0; t + 2 < tris.Length; t += 3)
        {
            var a = tris[t];
            var b = tris[t + 1];
            var c = tris[t + 2];
            used[a] = used[b] = used[c] = true;
            Union(a, b);
            Union(a, c);
        }

        var labels = new int[vertexCount];
        Array.Fill(labels, -1);
        var roots = new Dictionary<int, int>();
        var count = 0;
        for (var v = 0; v < vertexCount; v++)
        {
            if (!used[v]) continue;
            var r = Find(v);
            if (!roots.TryGetValue(r, out var id)) roots[r] = id = count++;
            labels[v] = id;
        }
        return (labels, count);
    }

    // ───────────────────────────── 多 LOD 映射 ─────────────────────────────

    /// <summary>
    /// 把粗 LOD（LODk）的连通块映射到细 LOD（LOD0）的连通块：每条粗 LOD 三角形找一个
    /// 质心最近的细 LOD 三角形、投它所属的连通块，主导票胜出。
    /// <para>返回 <c>Map[coarseComp] = fineComp</c> 与 <c>Purity[coarseComp] = 主导票 / 总票</c>。</para>
    /// </summary>
    public static (int[] Map, float[] Purity) MapCoarseComponents(
        IReadOnlyList<Vector3> fineTriCentroids, IReadOnlyList<int> fineTriComp, int fineCompCount,
        IReadOnlyList<Vector3> coarseTriCentroids, IReadOnlyList<int> coarseTriComp, int coarseCompCount)
    {
        var map = new int[coarseCompCount];
        var purity = new float[coarseCompCount];
        var votes = new int[coarseCompCount][];
        for (var c = 0; c < coarseCompCount; c++) votes[c] = new int[fineCompCount];
        var totals = new int[coarseCompCount];
        for (var t = 0; t < coarseTriCentroids.Count; t++)
        {
            var p = coarseTriCentroids[t];
            var best = float.MaxValue;
            var bestFine = -1;
            for (var j = 0; j < fineTriCentroids.Count; j++)
            {
                var d = Vector3.DistanceSquared(p, fineTriCentroids[j]);
                if (d >= best) continue;
                best = d;
                bestFine = j;
            }
            if (bestFine < 0) continue;
            var coarseComp = coarseTriComp[t];
            if (coarseComp < 0 || coarseComp >= coarseCompCount) continue;
            var fineComp = fineTriComp[bestFine];
            votes[coarseComp][fineComp]++;
            totals[coarseComp]++;
        }
        for (var c = 0; c < coarseCompCount; c++)
        {
            var best = 0;
            var bestCount = 0;
            for (var f = 0; f < fineCompCount; f++)
            {
                if (votes[c][f] > bestCount)
                {
                    bestCount = votes[c][f];
                    best = f;
                }
            }
            map[c] = best;
            purity[c] = totals[c] == 0 ? 0 : (float)bestCount / totals[c];
        }
        return (map, purity);
    }

    // ───────────────────────────── LOD submesh 配对 ─────────────────────────────

    /// <summary>
    /// 把粗 LOD 的 submesh 配到 LOD0 的源 submesh（**不按下标**）：
    /// 只在同一组号（gid）内配；组内按几何配（包围盒中心距离 + 对角线长差最小优先，代价相同偏向同下标以保持旧行为）。
    /// 返回 <c>LodToSource[j] = LOD0 的扁平下标</c>，<c>-1</c> 表示粗模把这条删掉了（没几何）。
    /// 粗 LOD 在同一组里比 LOD0 还多、或出现 LOD0 没有的组号 → <c>lod_submesh_unmatched</c>（拒写，不丢几何）。
    /// 材质号不参与配对：实测 <c>tops_042_bd_f</c> 的 LOD1 把同一条 submesh 指到别的 materialIndex（材质名表相同）。
    /// </summary>
    public static (int[] LodToSource, string? Error) MatchLodSubmeshes(
        IReadOnlyList<LodSubmeshShape> lod0, IReadOnlyList<LodSubmeshShape> lodk)
    {
        var result = new int[lodk.Count];
        Array.Fill(result, -1);
        var byGid0 = new Dictionary<int, List<int>>();
        for (var i = 0; i < lod0.Count; i++)
        {
            if (!byGid0.TryGetValue(lod0[i].Gid, out var list)) byGid0[lod0[i].Gid] = list = new List<int>();
            list.Add(i);
        }
        var byGidK = new Dictionary<int, List<int>>();
        for (var j = 0; j < lodk.Count; j++)
        {
            if (!byGidK.TryGetValue(lodk[j].Gid, out var list)) byGidK[lodk[j].Gid] = list = new List<int>();
            list.Add(j);
        }
        foreach (var (gid, listK) in byGidK)
        {
            if (!byGid0.TryGetValue(gid, out var list0)) return (result, "lod_submesh_unmatched");
            if (listK.Count > list0.Count) return (result, "lod_submesh_unmatched");
            var pairs = new List<(float Cost, int I, int J)>();
            foreach (var i in list0)
                foreach (var j in listK)
                    pairs.Add((ShapeCost(lod0[i], lodk[j]), i, j));
            pairs.Sort((a, b) =>
            {
                var c = a.Cost.CompareTo(b.Cost);
                if (c != 0) return c;
                c = Math.Abs(a.I - a.J).CompareTo(Math.Abs(b.I - b.J));
                if (c != 0) return c;
                c = a.I.CompareTo(b.I);
                return c != 0 ? c : a.J.CompareTo(b.J);
            });
            var used0 = new HashSet<int>();
            var left = listK.Count;
            foreach (var (_, i, j) in pairs)
            {
                if (left == 0) break;
                if (result[j] >= 0 || used0.Contains(i)) continue;
                result[j] = i;
                used0.Add(i);
                left--;
            }
        }
        return (result, null);
    }

    private static float ShapeCost(LodSubmeshShape a, LodSubmeshShape b)
    {
        if (a.Size < 0 || b.Size < 0) return float.MaxValue - 1;   // 空 submesh 不抢配对
        return Vector3.Distance(a.Center, b.Center) + Math.Abs(a.Size - b.Size);
    }

    /// <summary>把本 LOD 的组表摊平成 submesh 列表 + 每条的形状摘要（顺序与 <c>SelectMany(Submeshes)</c> 一致）。</summary>
    private static List<LodSubmeshShape> DescribeSubmeshes(
        IReadOnlyList<MeshGroup> groups, MeshBuffer mb, out List<Submesh> flat)
    {
        flat = new List<Submesh>();
        var shapes = new List<LodSubmeshShape>();
        foreach (var group in groups)
        {
            foreach (var sub in group.Submeshes)
            {
                flat.Add(sub);
                shapes.Add(ShapeOf(sub, group.groupId, mb));
            }
        }
        return shapes;
    }

    private static LodSubmeshShape ShapeOf(Submesh sub, int gid, MeshBuffer mb)
    {
        var n = sub.vertCount;
        if (n <= 0) return new LodSubmeshShape(gid, Vector3.Zero, -1f);
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var k = 0; k < n; k++)
        {
            var p = mb.Positions[sub.vertsIndexOffset + k];
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return new LodSubmeshShape(gid, (min + max) / 2f, Vector3.Distance(min, max));
    }

    // ───────────────────────────── 计划校验 ─────────────────────────────

    /// <summary>计划校验：要么返回 null（合法），要么返回错误码（语言包翻译）。</summary>
    public static string? ValidatePlan(MeshTree tree, MeshPlan plan)
    {
        if (plan.Groups == null || plan.Groups.Count == 0) return "plan_no_groups";
        var byGid = new HashSet<int>();
        var seen = new HashSet<(int Source, int Component)>();
        var all = new HashSet<(int Source, int Component)>();
        foreach (var group in tree.Groups)
            foreach (var sub in group.Submeshes)
                foreach (var comp in sub.Components)
                    all.Add((sub.Index, comp.Id));

        var submeshByIndex = tree.Groups.SelectMany(g => g.Submeshes).ToDictionary(s => s.Index);
        foreach (var group in plan.Groups)
        {
            if (group.Gid is < 0 or > MaxGid) return "plan_bad_gid";
            if (!byGid.Add(group.Gid)) return "plan_dup_gid";
            if (group.Submeshes == null || group.Submeshes.Count == 0) continue;   // 空组（组管理新开的占位组）= 0 条 submesh 的组，允许落盘
            foreach (var sub in group.Submeshes)
            {
                if (!submeshByIndex.TryGetValue(sub.Source, out var source)) return "plan_bad_source";
                if (sub.Components == null || sub.Components.Count == 0) return "plan_empty_submesh";
                foreach (var id in sub.Components)
                {
                    if (id < 0 || id >= source.Components.Count) return "plan_bad_component";
                    if (!seen.Add((sub.Source, id))) return "plan_dup_component";
                }
            }
        }
        return seen.Count == all.Count ? null : "plan_missing_component";
    }

    // ───────────────────────────── 应用计划 ─────────────────────────────

    private sealed class Block
    {
        public int Lod;
        public byte Gid;
        public Submesh Source;
        public int[] Verts;         // 旧全局顶点号（升序）
        public int[] Tris;          // 旧全局顶点号（三角形列表）
        public int NewVertStart;
        public int NewFaceStart;
    }

    /// <summary>
    /// 按计划重建网格文件字节。<paramref name="entryPath"/> 只用于 REE-Lib 的 FileHandler 名字与日志。
    /// 失败返回 <see cref="MeshSurgeryResult.Error"/>（不会交出半成品字节）。
    /// </summary>
    public static MeshSurgeryResult Apply(byte[] bytes, string entryPath, MeshPlan plan)
    {
        try
        {
            using var inFh = new FileHandler(new MemoryStream(bytes), entryPath);
            var mf = new MeshFile(inFh);
            mf.Read();
            var tree = TreeOf(mf);
            if (tree == null) return MeshSurgeryResult.Fail("mesh_no_data");

            var error = ValidatePlan(tree, plan);
            if (error != null) return MeshSurgeryResult.Fail(error);

            var (ok, newGids) = BuildBlocks(mf, tree, plan, out var blocks, out var notes);
            if (!ok) return MeshSurgeryResult.Fail(notes[0], notes);

            // 读回自证用的原件三角形签名
            var before = TriangleSignature(mf);

            Repack(mf, plan, blocks, out var oldV, out var newV, out var oldF, out var newF);

            byte[] written;
            using (var outMs = new MemoryStream())
            {
                using (var outFh = new FileHandler(outMs, entryPath) { FileVersion = inFh.FileVersion })
                {
                    if (!mf.WriteTo(outFh, saveFile: false))
                        return MeshSurgeryResult.Fail("mesh_write_failed");
                }
                written = outMs.ToArray();
            }

            // 读回自证：结构按计划、几何一个三角形不多不少
            MeshTree? after;
            string? afterSig;
            using (var backFh = new FileHandler(new MemoryStream(written), entryPath))
            {
                var back = new MeshFile(backFh);
                back.Read();
                after = TreeOf(back);
                afterSig = TriangleSignature(back);
            }
            if (after == null) return MeshSurgeryResult.Fail("mesh_verify_failed", ["readback is null"]);
            if (afterSig != before) return MeshSurgeryResult.Fail("mesh_verify_failed", [$"triangle signature {before} -> {afterSig}"]);
            if (after.Groups.Count != plan.Groups.Count ||
                after.Groups.Where((g, i) => g.Gid != plan.Groups[i].Gid ||
                    g.Submeshes.Count != plan.Groups[i].Submeshes.Count).Any())
                return MeshSurgeryResult.Fail("mesh_verify_failed", ["group structure mismatch after write"]);

            notes.Add($"repack: verts {oldV}->{newV}, faces {oldF}->{newF}");
            var gids = after.Groups.Select(g => g.Gid).Order().ToArray();
            return new MeshSurgeryResult(written, null, gids, notes) { };
        }
        catch (Exception e)
        {
            AppPaths.Log($"mesh group surgery failed ({entryPath}): {e}");
            return MeshSurgeryResult.Fail("mesh_surgery_failed", [e.Message]);
        }
    }

    /// <summary>把计划变成每条 LOD 的块表（LOD0 直接吃计划；LODk 先把连通块按票映射回 LOD0 连通块）。</summary>
    private static (bool Ok, int[] NewGids) BuildBlocks(
        MeshFile mf, MeshTree tree, MeshPlan plan, out List<Block> blocks, out List<string> notes)
    {
        blocks = new List<Block>();
        notes = new List<string>();
        var newGids = new List<int>();
        var knownGids = new HashSet<int>(tree.Groups.Select(g => g.Gid));
        foreach (var g in plan.Groups)
            if (!knownGids.Contains(g.Gid)) newGids.Add(g.Gid);

        var mb = mf.MeshBuffer;
        var lod0Groups = mf.MeshData.LODs[0].MeshGroups;
        var lod0Shapes = DescribeSubmeshes(lod0Groups, mb, out var lod0Flat);
        for (var li = 0; li < mf.MeshData.LODs.Count; li++)
        {
            var lod = mf.MeshData.LODs[li];
            var shapes = DescribeSubmeshes(lod.MeshGroups, mb, out var flat);
            // 本 LOD 第 j 条 submesh 配到 LOD0 的第几条（-1 = 粗模里没有这条；不按下标：低模会删小件、组内顺序也会变）
            int[] toSource;
            if (li == 0)
            {
                toSource = new int[flat.Count];
                for (var i = 0; i < toSource.Length; i++) toSource[i] = i;
            }
            else
            {
                var (lodMap, mapError) = MatchLodSubmeshes(lod0Shapes, shapes);
                if (mapError != null)
                {
                    notes.Add(mapError);
                    return (false, []);
                }
                toSource = lodMap;
                var differs = flat.Count != lod0Flat.Count;
                for (var j = 0; !differs && j < toSource.Length; j++) differs = toSource[j] != j;
                if (differs)
                    notes.Add($"lod{li} submesh map: {flat.Count}/{lod0Flat.Count} subs, by shape [{string.Join(",", toSource)}]");
            }

            // 本 LOD 每条 submesh 的三角形（局部号）与连通块标签
            var tris = new int[flat.Count][];
            var labels = new int[flat.Count][];
            var compCount = new int[flat.Count];
            for (var i = 0; i < flat.Count; i++)
            {
                tris[i] = LocalIndices(flat[i]);
                var (l, c) = ComponentLabels(flat[i].vertCount, tris[i]);
                labels[i] = l;
                compCount[i] = c;
            }

            // 每条计划 submesh 在本 LOD 里对应的连通块集合（连同它的输出 gid）
            var lodCompSet = new List<(int Gid, MeshPlanSubmesh Plan, Submesh SourceSub, int SourceIndex, HashSet<int> Comps)>();
            if (li == 0)
            {
                foreach (var group in plan.Groups)
                    foreach (var ps in group.Submeshes)
                        lodCompSet.Add((group.Gid, ps, flat[ps.Source], ps.Source, new HashSet<int>(ps.Components)));
            }
            else
            {
                // 源下标 → 本 LOD 下标（粗模没这条就是 -1）
                var lodIndexOf = new int[lod0Flat.Count];
                Array.Fill(lodIndexOf, -1);
                for (var j = 0; j < toSource.Length; j++)
                    if (toSource[j] >= 0) lodIndexOf[toSource[j]] = j;

                // 每条源 submesh：LODk 连通块 → LOD0 连通块（质心最近票）
                var maps = new int[flat.Count][];
                var purities = new float[flat.Count][];
                for (var j = 0; j < flat.Count; j++)
                {
                    var (fineCen, fineComp, fineCount) = TriCentroids(mb, lod0Flat[toSource[j]]);
                    var (coarseCen, coarseComp, _) = TriCentroids(mb, flat[j]);
                    var coarseTriCount = new int[compCount[j]];
                    foreach (var cc in coarseComp) coarseTriCount[cc]++;
                    var (map, purity) = MapCoarseComponents(fineCen, fineComp, fineCount, coarseCen, coarseComp, compCount[j]);
                    maps[j] = map;
                    purities[j] = purity;
                    var low = 0;
                    var worst = 1f;
                    for (var c = 0; c < purity.Length; c++)
                    {
                        if (purity[c] >= MinLodMapPurity || coarseTriCount[c] <= SmallLodComponentTriangles) continue;
                        low++;
                        if (purity[c] < worst) worst = purity[c];
                    }
                    if (low > 0) notes.Add($"lod{li} sub{j}: {low} coarse comp(s) mapped by majority vote, worst purity {worst:F2}");
                }
                foreach (var group in plan.Groups)
                {
                    foreach (var ps in group.Submeshes)
                    {
                        var j = lodIndexOf[ps.Source];
                        if (j < 0) continue;                   // 粗模把这条源 submesh 删掉了：本 LOD 不给它几何
                        var set = new HashSet<int>();
                        for (var c = 0; c < compCount[j]; c++)
                            if (ps.Components.Contains(maps[j][c])) set.Add(c);
                        if (set.Count == 0) continue;          // 这条子块在本 LOD 没对应几何（粗模被简化掉了）
                        lodCompSet.Add((group.Gid, ps, flat[j], j, set));
                    }
                }
            }

            // 组装块（保持计划顺序）
            var firstBlockOfSource = new Dictionary<int, Block>();
            var usedComp = new HashSet<(int, int)>();
            foreach (var (gid, ps, sourceSub, sourceIndex, comps) in lodCompSet)
            {
                var globals = new List<int>();
                var triList = new List<int>();
                var t3 = tris[sourceIndex];
                var lab = labels[sourceIndex];
                var vbase = sourceSub.vertsIndexOffset;
                for (var t = 0; t + 2 < t3.Length; t += 3)
                {
                    if (!comps.Contains(lab[t3[t]])) continue;
                    triList.Add(vbase + t3[t]);
                    triList.Add(vbase + t3[t + 1]);
                    triList.Add(vbase + t3[t + 2]);
                }
                if (triList.Count == 0) continue;
                for (var v = 0; v < lab.Length; v++)
                    if (lab[v] >= 0 && comps.Contains(lab[v])) globals.Add(vbase + v);
                foreach (var c in comps) usedComp.Add((sourceIndex, c));
                var block = new Block
                {
                    Lod = li,
                    Gid = (byte)gid,
                    Source = sourceSub,
                    Verts = globals.ToArray(),
                    Tris = triList.ToArray(),
                };
                blocks.Add(block);
                if (!firstBlockOfSource.ContainsKey(sourceIndex)) firstBlockOfSource[sourceIndex] = block;
            }
            // 没被任何三角形引用的顶点（孤儿）：挂到该源 submesh 的第一块上，不丢顶点
            for (var i = 0; i < flat.Count; i++)
            {
                var lab = labels[i];
                var orphans = new List<int>();
                var vbase = flat[i].vertsIndexOffset;
                for (var v = 0; v < lab.Length; v++)
                {
                    if (lab[v] != -1) continue;
                    // 已在上面的连通块集合里出现过的顶点不重复加（lab=-1 的一定没被引用）
                    orphans.Add(vbase + v);
                }
                if (orphans.Count == 0) continue;
                if (!firstBlockOfSource.TryGetValue(i, out var host))
                {
                    notes.Add($"orphan_without_block sub{i} count={orphans.Count}");
                    return (false, []);
                }
                var merged = host.Verts.Concat(orphans).Distinct().OrderBy(x => x).ToArray();
                if (merged.Length != host.Verts.Length + orphans.Count)
                {
                    notes.Add($"orphan_overlap sub{i}");
                    return (false, []);
                }
                host.Verts = merged;
            }
        }
        return (true, newGids.ToArray());
    }

    private static (List<Vector3> Centroids, List<int> Comps, int CompCount) TriCentroids(
        MeshBuffer mb, Submesh sub)
    {
        var tris = LocalIndices(sub);
        var (labels, count) = ComponentLabels(sub.vertCount, tris);
        var cen = new List<Vector3>(tris.Length / 3);
        var comp = new List<int>(tris.Length / 3);
        var vbase = sub.vertsIndexOffset;
        for (var t = 0; t + 2 < tris.Length; t += 3)
        {
            var a = mb.Positions[vbase + tris[t]];
            var b = mb.Positions[vbase + tris[t + 1]];
            var c = mb.Positions[vbase + tris[t + 2]];
            cen.Add((a + b + c) / 3f);
            comp.Add(labels[tris[t]]);
        }
        return (cen, comp, count);
    }

    /// <summary>三角形位置签名（排序后的顶点坐标三元组做 SHA256）；几何零改动时前后必须相同。</summary>
    public static string TriangleSignature(MeshFile mf)
    {
        var mb = mf.MeshBuffer;
        var list = new List<string>();
        foreach (var lod in mf.MeshData.LODs)
            foreach (var g in lod.MeshGroups)
                foreach (var s in g.Submeshes)
                {
                    var tris = LocalIndices(s);
                    var vbase = s.vertsIndexOffset;
                    for (var t = 0; t + 2 < tris.Length; t += 3)
                    {
                        var p0 = mb.Positions[vbase + tris[t]];
                        var p1 = mb.Positions[vbase + tris[t + 1]];
                        var p2 = mb.Positions[vbase + tris[t + 2]];
                        var arr = new[] { p0, p1, p2 };
                        Array.Sort(arr, CompareVec);
                        list.Add($"{arr[0].X:R},{arr[0].Y:R},{arr[0].Z:R}|{arr[1].X:R},{arr[1].Y:R},{arr[1].Z:R}|{arr[2].X:R},{arr[2].Y:R},{arr[2].Z:R}");
                    }
                }
        list.Sort(StringComparer.Ordinal);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", list)));
        return $"{list.Count}:{Convert.ToHexString(hash)[..16]}";
    }

    private static int CompareVec(Vector3 x, Vector3 y)
    {
        var c = x.X.CompareTo(y.X);
        if (c != 0) return c;
        c = x.Y.CompareTo(y.Y);
        return c != 0 ? c : x.Z.CompareTo(y.Z);
    }

    /// <summary>整段重排：按块表顺序重写顶点缓冲（全部逐顶点数组）与索引缓冲、submesh/组偏移与计数。</summary>
    private static void Repack(MeshFile mf, MeshPlan plan, List<Block> blocks, out int oldV, out int newV, out int oldF, out int newF)
    {
        var mb = mf.MeshBuffer;
        oldV = mb.Positions.Length;
        oldF = mb.Faces.Length;
        newV = blocks.Sum(b => b.Verts.Length);
        newF = blocks.Sum(b => b.Tris.Length + (b.Tris.Length % 2));

        var vmap = new int[oldV];
        var pos = new Vector3[newV];
        var nt = new QuantizedNorTan[newV];
        var uv0 = new HFloat2[newV];
        var uv1 = new HFloat2[newV];
        var uv2 = mb.UV2 is { Length: > 0 } ? new HFloat2[newV] : null;
        var col = mb.Colors is { Length: > 0 } ? new ViaColor[newV] : null;
        var wgt = new VertexBoneWeights[newV];
        var ewgt = mb.ExtraWeights is { Length: > 0 } ? new VertexBoneWeights[newV] : null;
        var skw = mb.ShapeKeyWeights is { Length: > 0 } ? new VertexBoneWeights[newV] : null;

        var nv = 0;
        foreach (var b in blocks)
        {
            b.NewVertStart = nv;
            foreach (var o in b.Verts)
            {
                vmap[o] = nv;
                pos[nv] = mb.Positions[o];
                nt[nv] = mb.NormalsTangents[o];
                uv0[nv] = mb.UV0[o];
                uv1[nv] = mb.UV1[o];
                if (uv2 != null) uv2[nv] = mb.UV2[o];
                if (col != null) col[nv] = mb.Colors[o];
                wgt[nv] = mb.Weights[o];
                if (ewgt != null) ewgt[nv] = mb.ExtraWeights[o];
                if (skw != null) skw[nv] = mb.ShapeKeyWeights[o];
                nv++;
            }
        }

        var faces = new ushort[newF];
        var fp = 0;
        foreach (var b in blocks)
        {
            b.NewFaceStart = fp;
            for (var i = 0; i < b.Tris.Length; i++)
            {
                var local = vmap[b.Tris[i]] - b.NewVertStart;
                if (local < 0 || local >= b.Verts.Length)
                    throw new InvalidOperationException($"vertex remap out of range (local {local}, block verts {b.Verts.Length})");
                faces[fp++] = (ushort)local;
            }
            if (b.Tris.Length % 2 == 1) faces[fp++] = 0;
        }
        if (fp != newF) throw new InvalidOperationException("face buffer size mismatch");

        // 组 / submesh 按「(LOD, 块连续同 gid)」重建
        var lodSamples = mf.MeshData.LODs.Select(l => l.MeshGroups.Count > 0 ? l.MeshGroups[0] : null).ToArray();
        foreach (var lod in mf.MeshData.LODs) lod.MeshGroups.Clear();
        var lodGroups = mf.MeshData.LODs.Select(_ => new List<MeshGroup>()).ToArray();
        var bi = 0;
        while (bi < blocks.Count)
        {
            var first = blocks[bi];
            var grp = new MeshGroup(mb);
            var sample = lodSamples[first.Lod];
            if (sample != null)
            {
                VerGrp.SetValue(grp, VerGrp.GetValue(sample)!);
                OffGrp.SetValue(grp, OffGrp.GetValue(sample)!);
            }
            grp.groupId = first.Gid;
            while (bi < blocks.Count && blocks[bi].Lod == first.Lod && blocks[bi].Gid == first.Gid)
            {
                var b = blocks[bi];
                var sub = new Submesh(mb);
                VerSub.SetValue(sub, VerSub.GetValue(b.Source)!);
                sub.materialIndex = b.Source.materialIndex;
                sub.bufferIndex = b.Source.bufferIndex;
                sub.uknByte = b.Source.uknByte;
                sub.ukn1 = b.Source.ukn1;
                sub.ukn2 = b.Source.ukn2;
                sub.streamingOffset = b.Source.streamingOffset;
                sub.streamingOffset2 = b.Source.streamingOffset2;
                sub.indicesCount = b.Tris.Length;
                sub.facesIndexOffset = b.NewFaceStart;
                sub.vertsIndexOffset = b.NewVertStart;
                sub.vertCount = b.Verts.Length;
                grp.Submeshes.Add(sub);
                bi++;
            }
            grp.submeshCount = (byte)grp.Submeshes.Count;
            grp.vertexCount = grp.Submeshes.Sum(s => s.vertCount);
            grp.indicesCount = grp.Submeshes.Sum(s => s.indicesCount + (s.indicesCount % 2));
            lodGroups[first.Lod].Add(grp);
        }
        // 计划里的空组（组管理新开的占位组）每个 LOD 都要有一个 0 条 submesh 的组；
        // 各 LOD 的组顺序按计划组顺序排（空组按 gid 位置插好，不堆到末尾）。
        var planOrder = new Dictionary<byte, int>();
        for (var i = 0; i < plan.Groups.Count; i++) planOrder[(byte)plan.Groups[i].Gid] = i;
        for (var li = 0; li < mf.MeshData.LODs.Count; li++)
        {
            var have = new HashSet<byte>(lodGroups[li].Select(g => g.groupId));
            foreach (var pg in plan.Groups)
            {
                if (have.Contains((byte)pg.Gid)) continue;
                var empty = new MeshGroup(mb);
                var sample = lodSamples[li];
                if (sample != null)
                {
                    VerGrp.SetValue(empty, VerGrp.GetValue(sample)!);
                    OffGrp.SetValue(empty, OffGrp.GetValue(sample)!);
                }
                empty.groupId = (byte)pg.Gid;
                empty.submeshCount = 0;
                empty.vertexCount = 0;
                empty.indicesCount = 0;
                lodGroups[li].Add(empty);
            }
            lodGroups[li].Sort((a, b) =>
                planOrder.TryGetValue(a.groupId, out var ai) && planOrder.TryGetValue(b.groupId, out var bi)
                    ? ai.CompareTo(bi) : 0);
            foreach (var g in lodGroups[li]) mf.MeshData.LODs[li].MeshGroups.Add(g);
        }

        mb.Positions = pos;
        mb.NormalsTangents = nt;
        mb.UV0 = uv0;
        mb.UV1 = uv1;
        if (uv2 != null) mb.UV2 = uv2;
        if (col != null) mb.Colors = col;
        mb.Weights = wgt;
        if (ewgt != null) mb.ExtraWeights = ewgt;
        if (skw != null) mb.ShapeKeyWeights = skw;
        if (mb.IntegerFaces != null)
        {
            var intFaces = new int[newF];
            for (var i = 0; i < newF; i++) intFaces[i] = faces[i];
            mb.IntegerFaces = intFaces;
        }
        mb.Faces = faces;
    }
}
