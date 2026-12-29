using System.Numerics;
using ReeLib;
using ReeLib.Mesh;

namespace DD2OutfitEditor.Core;

/// <summary>每顶点 4 组蒙皮：index 为全量骨骼表下标，weight 已按这 4 项归一化。</summary>
public sealed record MeshSkinJson(int[] index, float[] weight);

public sealed record MeshGroupJson(int gid, int mat, float[] v, int[] i, float[]? n = null, float[]? t = null,
                                   MeshSkinJson? skin = null, float[]? t2 = null);
public sealed record MeshJson(string name, MeshGroupJson[] groups, string[] materials, float[] bbox,
                              int lodCount, int lod, string? error = null,
                              string[]? bones = null, int[]? boneParents = null, float[]? boneRest = null,
                              int[]? gids = null);

/// <summary>网格 -> 给 three.js 的扁平数据（按 viscon 组切）。</summary>
public static class MeshReader
{
    /// <summary>只读第一档 LOD 的 viscon 分组 id，供假人可见性计算使用（不建几何）。</summary>
    public static int[] GroupIds(byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mf = new MeshFile(fh);
        mf.Read();

        var lods = mf.MeshData?.LODs;
        if (lods == null || lods.Count == 0) return Array.Empty<int>();
        return lods[0].MeshGroups
            .Select(group => (int)group.groupId)
            .Distinct()
            .Order()
            .ToArray();
    }

    /// <summary>
    /// 第一档 LOD 每个 gid 的几何条目数（= Export 的 groups[] 里同 gid 出现几次：每个有顶点的 submesh 算一条；
    /// 0 条 submesh 的空组不在这里）。给批量替换的分组列表用，不建几何、不序列化整张网格。
    /// </summary>
    public static IReadOnlyList<(int Gid, int Count)> GroupCounts(byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mf = new MeshFile(fh);
        mf.Read();

        var lods = mf.MeshData?.LODs;
        if (lods == null || lods.Count == 0) return Array.Empty<(int, int)>();

        var counts = new Dictionary<int, int>();
        foreach (var group in lods[0].MeshGroups)
        {
            foreach (var sub in group.Submeshes)
            {
                if (sub.vertCount <= 0) continue;
                if (sub.Positions.Length == 0) continue;
                var gid = (int)group.groupId;
                counts[gid] = counts.TryGetValue(gid, out var current) ? current + 1 : 1;
            }
        }
        return counts.OrderBy(pair => pair.Key).Select(pair => (pair.Key, pair.Value)).ToArray();
    }

    /// <summary>只读骨骼名（不带 rest），给链条的 jointHash/前缀匹配用。</summary>
    public static string[] BoneNames(byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mf = new MeshFile(fh);
        mf.Read();
        return mf.BoneData?.Bones.Select(b => b.name).ToArray() ?? [];
    }

    /// <summary>只读材质名列表（不建几何），给材质反查用。</summary>
    public static string[] MaterialsOf(byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mf = new MeshFile(fh);
        mf.Read();
        return mf.MaterialNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// 只读骨骼名 + T-pose 局部 TRS（每骨 pos3 + quat4 + scale3），不建几何。
    /// 给「这条动作的四肢是不是就停在 T-pose」这类判断用，不要为了 rest 去 Export 整个网格。
    /// </summary>
    public static (string[] Names, float[]? localRest) BoneRestOf(byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mf = new MeshFile(fh);
        mf.Read();
        var table = BuildBoneTable(mf.BoneData, entryPath);
        if (table == null) return (Array.Empty<string>(), null);
        return (table.Names, table.Rest);
    }

    public static MeshJson Export(string name, byte[] bytes, string entryPath, int lodIndex = 0)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mf = new MeshFile(fh);
        mf.Read();

        // DD2 的网格有 streaming 段：主体低模 + 流式高模，不合并就只有个"素体"
        try
        {
            if (mf.StreamingInfo != null && mf.StreamingBuffers is { Count: > 0 })
            {
                fh.Seek(0);
                mf.LoadStreamingData(fh);
                mf.MergeStreamingMeshData();
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log("Streaming mesh merge failed " + name + ": " + ex.Message);
        }

        if (mf.MeshData == null)
            return new MeshJson(name, [], [], [], 0, 0, "网格没有主数据（可能只有 shadow/streaming）");

        var lods = mf.MeshData.LODs;
        var lod = Math.Clamp(lodIndex, 0, Math.Max(0, lods.Count - 1));
        if (lods.Count == 0)
            return new MeshJson(name, [], [], [], 0, 0, "网格没有 LOD");

        // 骨骼表按当前文件各算各的；拿不到就整块 null，JS 保持静态 Mesh。
        var boneTable = BuildBoneTable(mf.BoneData, name);

        var groups = new List<MeshGroupJson>(lods[lod].MeshGroups.Count);
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        foreach (var group in lods[lod].MeshGroups)
        {
            foreach (var sub in group.Submeshes)
            {
                var verts = sub.vertCount;
                if (verts <= 0) continue;

                var pos = sub.Positions;
                var idx = sub.Indices;
                if (pos.Length == 0) continue;

                var flat = new float[pos.Length * 3];
                var norms = sub.NormalsTangents;
                var hasNormals = norms.Length == pos.Length;
                var nrm = hasNormals ? new float[pos.Length * 3] : null;
                var uvs = sub.UV0;
                var hasUvs = uvs.Length == pos.Length;
                var uvt = hasUvs ? new float[pos.Length * 2] : null;
                // 第二套 UV（TEXCOORD1，DetailMap_UseSecondaryUV=1 的材质要用，如 Character_Detail 的 DetailMap）
                var uvs2 = sub.UV1;
                var hasUvs2 = uvs2.Length == pos.Length;
                var uv2t = hasUvs2 ? new float[pos.Length * 2] : null;
                for (int k = 0; k < pos.Length; k++)
                {
                    var p = pos[k];
                    flat[k * 3 + 0] = Round(p.X);
                    flat[k * 3 + 1] = Round(p.Y);
                    flat[k * 3 + 2] = Round(p.Z);
                    if (p.X < minX) minX = p.X; if (p.X > maxX) maxX = p.X;
                    if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
                    if (p.Z < minZ) minZ = p.Z; if (p.Z > maxZ) maxZ = p.Z;
                    if (hasNormals)
                    {
                        var nv = norms[k].Normal;
                        nrm![k * 3 + 0] = Round(nv.X);
                        nrm[k * 3 + 1] = Round(nv.Y);
                        nrm[k * 3 + 2] = Round(nv.Z);
                    }
                    if (hasUvs)
                    {
                        var uv = uvs[k];
                        uvt![k * 2 + 0] = Round((float)uv.x);
                        uvt[k * 2 + 1] = Round((float)uv.y);
                    }
                    if (hasUvs2)
                    {
                        var uv = uvs2[k];
                        uv2t![k * 2 + 0] = Round((float)uv.x);
                        uv2t[k * 2 + 1] = Round((float)uv.y);
                    }
                }

                // 索引可能是「整块 buffer 的绝对下标」，也可能是「子网格内相对下标」，
                // 两种都试：哪种全部落在范围内就用哪种（DD2 里两种都存在）
                var ind = new int[idx.Length];
                var baseIdx = sub.vertsIndexOffset;
                bool absOk = true, relOk = true;
                for (int k = 0; k < idx.Length; k++)
                {
                    int v0 = idx[k];
                    if (v0 < baseIdx || v0 >= baseIdx + verts) absOk = false;
                    if (v0 < 0 || v0 >= verts) relOk = false;
                    if (!absOk && !relOk) break;
                }
                for (int k = 0; k < idx.Length; k++)
                {
                    int local = absOk ? idx[k] - baseIdx : idx[k];
                    ind[k] = (local >= 0 && local < verts) ? local : 0;
                }

                var skin = boneTable == null ? null : ReadSkin(sub, boneTable, name);
                groups.Add(new MeshGroupJson(group.groupId, sub.materialIndex, flat, ind, nrm, uvt, skin, uv2t));
            }
        }

        var bbox = groups.Count == 0 ? new float[6] : [minX, minY, minZ, maxX, maxY, maxZ];
        // 本 LOD 的组号全量（含 0 条 submesh 的空组：组管理新开的占位组只在这里出现，groups 里没几何所以没有它）
        var groupIds = lods[lod].MeshGroups.Select(g => (int)g.groupId).Distinct().Order().ToArray();
        return new MeshJson(name, groups.ToArray(), mf.MaterialNames.ToArray(), bbox, lods.Count, lod,
            null, boneTable?.Names, boneTable?.Parents, boneTable?.Rest, groupIds);
    }

    private sealed record BoneTable(string[] Names, int[] Parents, int[] DeformToFull, int Root, float[]? Rest);

    /// <summary>
    /// 骨骼表：输出全量 Bones（parentIndex 就是这张表的下标），蒙皮槽位通过 DeformToFull 显式换算。
    /// 四条守卫：
    ///   1) Bones[i].index == i，否则整块降级为 null；
    ///   2) parentIndex 越界按根处理并记日志，不静默指错父；
    ///   3) 蒙皮索引存的是 deform 槽位，必须换成 DeformBones[slot].index；
    ///   4) 权重全 0 的顶点由 ReadSkin 回落根骨 1.0，避免缩到原点。
    /// </summary>
    private static BoneTable? BuildBoneTable(MeshBoneHierarchy? hierarchy, string meshName)
    {
        var bones = hierarchy?.Bones;
        if (bones == null || bones.Count == 0) return null;

        // 守卫 1：全量表的 index 必须等于数组下标，后面所有映射都建立在这个前提上。
        for (var i = 0; i < bones.Count; i++)
        {
            if (bones[i].index == i) continue;
            AppPaths.Log($"Mesh {meshName}: bone table index mismatch at {i} (index={bones[i].index}); skin disabled");
            return null;
        }

        var deform = hierarchy!.DeformBones;
        if (deform.Count == 0) return null;

        var names = new string[bones.Count];
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < bones.Count; i++)
        {
            var baseName = string.IsNullOrWhiteSpace(bones[i].name) ? "bone_" + i : bones[i].name;
            var candidate = baseName;
            var suffix = 1;
            while (!used.Add(candidate)) candidate = baseName + "#" + suffix++;
            names[i] = candidate;
        }

        // 守卫 2：parentIndex 是全量表下标（REE-Lib 里就是 Bones[parentIndex]），越界不能硬用。
        var parents = new int[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            var p = bones[i].parentIndex;
            if (p == -1) { parents[i] = -1; continue; }
            if (p < 0 || p >= bones.Count)
            {
                AppPaths.Log($"Mesh {meshName}: bone {names[i]} parentIndex {p} out of range; treated as root");
                parents[i] = -1;
                continue;
            }
            parents[i] = p;
        }

        // 守卫 3：蒙皮里存的是 deform 槽位，不是全量表下标（例：Hip 是 DeformBones[0]，全量下标 1）。
        var map = new int[deform.Count];
        for (var slot = 0; slot < deform.Count; slot++)
        {
            var full = deform[slot].index;
            if (full < 0 || full >= bones.Count || bones[full].index != full)
            {
                AppPaths.Log($"Mesh {meshName}: deform slot {slot} maps to invalid bone {full}; skin disabled");
                return null;
            }
            map[slot] = full;
        }

        var root = 0;
        for (var i = 0; i < parents.Length; i++)
        {
            if (parents[i] != -1) continue;
            root = i;
            break;
        }

        return new BoneTable(names, parents, map, root, BuildBoneRest(bones, parents, meshName));
    }

    /// <summary>
    /// 每根骨 10 个 float：pos(3) + quat(4) + scale(3)，来自 localTransform 的分解。
    /// 守卫：父链无环/无自指；四元数长度≈1；分解失败或出现 NaN 时整块返回 null（骨骼/蒙皮仍保留，JS 退回静态姿态）。
    /// </summary>
    private static float[]? BuildBoneRest(List<MeshBone> bones, int[] parents, string meshName)
    {
        // 父链检查：任何自指/环都会让 JS 的 Bone 树挂不出来。
        var state = new byte[bones.Count]; // 0=未访问 1=当前路径 2=已完成
        for (var i = 0; i < parents.Length; i++)
        {
            var path = new List<int>();
            var current = i;
            while (current != -1)
            {
                if (state[current] == 1)
                {
                    AppPaths.Log($"Mesh {meshName}: bone parent cycle at {current}; boneRest disabled");
                    return null;
                }
                if (state[current] == 2) break;
                state[current] = 1;
                path.Add(current);
                current = parents[current];
                if (path.Count > bones.Count)
                {
                    AppPaths.Log($"Mesh {meshName}: bone parent chain too long; boneRest disabled");
                    return null;
                }
            }
            foreach (var index in path) state[index] = 2;
        }

        var rest = new float[bones.Count * 10];
        for (var i = 0; i < bones.Count; i++)
        {
            var m = bones[i].localTransform;
            var matrix = new Matrix4x4(
                m.m00, m.m01, m.m02, m.m03,
                m.m10, m.m11, m.m12, m.m13,
                m.m20, m.m21, m.m22, m.m23,
                m.m30, m.m31, m.m32, m.m33);

            if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation))
            {
                AppPaths.Log($"Mesh {meshName}: bone {bones[i].name} localTransform cannot be decomposed; boneRest disabled");
                return null;
            }

            var qlen = MathF.Sqrt(rotation.X * rotation.X + rotation.Y * rotation.Y +
                                  rotation.Z * rotation.Z + rotation.W * rotation.W);
            if (!float.IsFinite(qlen) || MathF.Abs(qlen - 1f) > 1e-3f)
            {
                AppPaths.Log($"Mesh {meshName}: bone {bones[i].name} quaternion length {qlen}; boneRest disabled");
                return null;
            }

            if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z) ||
                !float.IsFinite(translation.X) || !float.IsFinite(translation.Y) || !float.IsFinite(translation.Z))
            {
                AppPaths.Log($"Mesh {meshName}: bone {bones[i].name} rest contains NaN/inf; boneRest disabled");
                return null;
            }

            var o = i * 10;
            rest[o + 0] = translation.X;
            rest[o + 1] = translation.Y;
            rest[o + 2] = translation.Z;
            rest[o + 3] = rotation.X;
            rest[o + 4] = rotation.Y;
            rest[o + 5] = rotation.Z;
            rest[o + 6] = rotation.W;
            rest[o + 7] = scale.X;
            rest[o + 8] = scale.Y;
            rest[o + 9] = scale.Z;
        }

        return rest;
    }

    /// <summary>读一个子网格的蒙皮，输出扁平 4 组/顶点；权重为 0 的顶点回落根骨。</summary>
    private static MeshSkinJson? ReadSkin(Submesh sub, BoneTable table, string meshName)
    {
        var verts = sub.vertCount;
        if (verts <= 0) return null;
        var start = sub.vertsIndexOffset;
        var buffer = sub.Buffer;
        if (buffer?.Weights == null || buffer.Weights.Length < start + verts) return null;

        var primary = buffer.Weights.AsSpan(start, verts);
        var extraBuffer = buffer.ExtraWeights;
        var hasExtra = extraBuffer != null && extraBuffer.Length >= start + verts;
        var extra = hasExtra ? extraBuffer!.AsSpan(start, verts) : default;

        var indices = new int[verts * 4];
        var weights = new float[verts * 4];
        var candidatesIdx = new int[16];
        var candidatesWeight = new float[16];
        var badIndices = 0;
        var zeroWeights = 0;

        for (var v = 0; v < verts; v++)
        {
            var count = CollectWeights(primary[v], table, candidatesIdx, candidatesWeight, 0, ref badIndices);
            if (hasExtra)
                count = CollectWeights(extra[v], table, candidatesIdx, candidatesWeight, count, ref badIndices);

            // three 的 skinIndex 只有 4 组：取前 4 大，再按这 4 项重新归一化。
            SortCandidates(candidatesIdx, candidatesWeight, count, 4);
            var kept = Math.Min(4, count);
            var sum = 0f;
            for (var k = 0; k < kept; k++) sum += candidatesWeight[k];

            var baseOffset = v * 4;
            if (sum <= 1e-6f)
            {
                // 守卫 4：全 0 的 skinIndex/skinWeight 会让顶点缩到原点。
                indices[baseOffset] = table.Root;
                weights[baseOffset] = 1f;
                zeroWeights++;
                continue;
            }

            for (var k = 0; k < 4; k++)
            {
                indices[baseOffset + k] = k < kept ? candidatesIdx[k] : 0;
                weights[baseOffset + k] = k < kept ? candidatesWeight[k] / sum : 0f;
            }
        }

        if (badIndices > 0)
            AppPaths.Log($"Mesh {meshName}: dropped {badIndices} skin weights with out-of-range bone index");
        if (zeroWeights > 0)
            AppPaths.Log($"Mesh {meshName}: {zeroWeights} vertices had no skin weight; bound to root bone");

        return new MeshSkinJson(indices, weights);
    }

    /// <summary>
    /// 把一个顶点的权重读成 (全量表下标, 权重) 列表。
    /// VertexBoneWeights 是引用类型，直接 NormalizeWeights()/SortWeights() 会改到解析缓存，先拷一份。
    /// DD2 的 IndexCount 固定为 8（REE-Lib 只对 SF6/MHWILDS/Pragmata 返回 6）。
    /// </summary>
    private static int CollectWeights(VertexBoneWeights source, BoneTable table,
        int[] indices, float[] weights, int count, ref int badIndices)
    {
        var copy = new VertexBoneWeights();
        Array.Copy(source.boneIndices, copy.boneIndices, copy.boneIndices.Length);
        Array.Copy(source.boneWeights, copy.boneWeights, copy.boneWeights.Length);

        var total = 0f;
        for (var i = 0; i < copy.boneWeights.Length; i++) total += copy.GetWeight(i);
        if (total > 1e-4f) copy.NormalizeWeights();
        copy.SortWeights();

        for (var i = 0; i < copy.IndexCount && count < indices.Length; i++)
        {
            var weight = copy.GetWeight(i);
            if (weight <= 0f) continue;

            var slot = copy.GetIndex(i);
            if (slot < 0 || slot >= table.DeformToFull.Length) { badIndices++; continue; }
            var full = table.DeformToFull[slot];
            if (full < 0 || full >= table.Names.Length) { badIndices++; continue; }

            var existing = -1;
            for (var j = 0; j < count; j++)
            {
                if (indices[j] != full) continue;
                existing = j;
                break;
            }

            if (existing >= 0) weights[existing] += weight;
            else
            {
                indices[count] = full;
                weights[count] = weight;
                count++;
            }
        }

        return count;
    }

    /// <summary>只把前 keep 个位置按权重降序排好，剩余位置不参与。</summary>
    private static void SortCandidates(int[] indices, float[] weights, int count, int keep)
    {
        var limit = Math.Min(keep, count);
        for (var i = 0; i < limit; i++)
        {
            var best = i;
            for (var j = i + 1; j < count; j++)
            {
                if (weights[j] > weights[best]) best = j;
            }
            if (best == i) continue;
            (indices[i], indices[best]) = (indices[best], indices[i]);
            (weights[i], weights[best]) = (weights[best], weights[i]);
        }
    }

    private static float Round(float v) => MathF.Round(v, 4);
}
