using System.Security.Cryptography;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// AppState 的 MeshDoc 切片（Phase 3B）：原 FileEditState 的网格分组草稿 / 树缓存 / 眼睛 / 步历史 / 几何版本
/// 与落盘事务（`MeshSurgeryTx` 仍是 effects）全部归状态机；每次改动走 <see cref="PublishMesh"/> 一次提交
/// `AppChange.MeshDoc`（落盘成功 / 还原失效也走同一切片）。
/// </summary>
public sealed partial class AppState
{
    private AppHost _feHost = null!;
    private NewAssetState _feAssets = null!;
    private SceneAssembler _feAssembler = null!;
    private MeshLookup _feLookup = null!;
    private readonly Dictionary<string, MeshTree> _feTrees = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _feTreeSha = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MeshGroupDraft> _feDrafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(int Source, int Comp)>> _feHidden = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<FeHistoryStep>> _feUndo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<FeHistoryStep>> _feRedo = new(StringComparer.Ordinal);
    private long _feSeq;
    private long _feGeometryVersion;

    /// <summary>一步改动：Before → After 两份草稿快照（撤销 / 重做按步还原）。Seq 全局递增，多网格之间按时间先后走。</summary>
    private sealed record FeHistoryStep(long Seq, List<MeshGroupDraftGroup> Before, List<MeshGroupDraftGroup> After);

    private bool MeshDocReady => _feHost != null;

    public long GeometryVersion => Volatile.Read(ref _feGeometryVersion);

    private void InitializeMeshDoc(AppHost host, NewAssetState assets, SceneAssembler assembler, MeshLookup lookup)
    {
        _feHost = host;
        _feAssets = assets;
        _feAssembler = assembler;
        _feLookup = lookup;
        _feHost.DataChanged += OnStylesChanged;
        _feAssets.MeshReverted += OnMeshReverted;
    }

    private void OnStylesChanged()
    {
        lock (_gate)
        {
            _feTrees.Clear();
            _feTreeSha.Clear();
            _feDrafts.Clear();
            _feDraftTargets.Clear();
            _feHidden.Clear();
            _feUndo.Clear();
            _feRedo.Clear();
        }
        PublishMesh();
    }

    /// <summary>替换件还原回原版：这份网格的树 / 草稿 / gid 缓存 / 3D 几何一起作废（所有还原入口共用，别靠调用方记得调）。</summary>
    private void OnMeshReverted(string mesh) => InvalidateMesh(mesh);

    // ───────────────────────────── 树 / 草稿 ─────────────────────────────

    /// <summary>读（或从缓存取）这份网格的 LOD0 分组树；读不到返回 null。</summary>
    public MeshTree? TreeOf(string? mesh)
    {
        var name = mesh?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var bytes = _feHost.Files.Read(name, "mesh");
        if (bytes == null) return null;
        var sha = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        lock (_gate)
        {
            if (_feTreeSha.TryGetValue(name, out var cachedSha) && cachedSha == sha &&
                _feTrees.TryGetValue(name, out var cached))
            {
                return cached;
            }
        }
        var entry = _feHost.Files.PathOf(name, "mesh") ?? name;
        var tree = MeshGroupSurgery.ReadTree(bytes, entry);
        if (tree == null) return null;
        lock (_gate)
        {
            _feTrees[name] = tree;
            _feTreeSha[name] = sha;
        }
        return tree;
    }

    /// <summary>当前草稿（没改过就是 null → 显示原始树）。</summary>
    public MeshGroupDraft? DraftOf(string mesh)
    {
        lock (_gate) return _feDrafts.GetValueOrDefault(mesh);
    }

    public MeshGroupDraft? EnsureDraft(string mesh)
    {
        lock (_gate)
        {
            if (_feDrafts.TryGetValue(mesh, out var existing)) return existing;
        }
        var tree = TreeOf(mesh);
        if (tree == null) return null;
        var draft = new MeshGroupDraft(tree);
        lock (_gate) _feDrafts[mesh] = draft;
        return draft;
    }

    /// <summary>
    /// 组管理弹窗的「确定」：改组号 / 删空组 / 新增空组一批一起应用，算一步（可撤销 / 重做）。
    /// 校验不过（撞号、含 submesh 的组要删…）返回 false，草稿一点不动。
    /// </summary>
    public bool ApplyGroupEdits(string mesh, IReadOnlyList<MeshGroupDraft.GroupEdit> edits, IReadOnlyList<int> addGids)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.ApplyGroupEdits(edits, addGids)) return false;
        Record(mesh, before, draft);
        PublishMesh();
        return true;
    }

    public bool MergeGroup(string mesh, int fromGid, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MergeGroup(fromGid, toGid)) return false;
        Record(mesh, before, draft);
        PublishMesh();
        return true;
    }

    public bool MoveSubmesh(string mesh, int fromGid, int subIndex, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MoveSubmesh(fromGid, subIndex, toGid)) return false;
        Record(mesh, before, draft);
        PublishMesh();
        return true;
    }

    public bool MoveComponent(string mesh, int fromGid, int subIndex, int componentId, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MoveComponent(fromGid, subIndex, componentId, toGid)) return false;
        Record(mesh, before, draft);
        PublishMesh();
        return true;
    }

    /// <summary>多选一起拖：一批连通块一起挪进目标组，算一步（可撤销 / 重做）。</summary>
    public bool MoveComponents(string mesh, IReadOnlyList<(int FromGid, int Source, int Comp)> comps, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MoveComponents(comps, toGid)) return false;
        Record(mesh, before, draft);
        PublishMesh();
        return true;
    }

    // ───────────────────────────── 步历史（底栏：修改 X 步 / 撤销 / 重做） ─────────────────────────────

    private void Record(string mesh, List<MeshGroupDraftGroup> before, MeshGroupDraft draft)
    {
        lock (_gate)
        {
            if (!_feUndo.TryGetValue(mesh, out var list))
            {
                list = [];
                _feUndo[mesh] = list;
            }
            list.Add(new FeHistoryStep(++_feSeq, before, draft.Snapshot()));
            _feRedo.Remove(mesh);              // 新动作把「重做」那条线截断
        }
    }

    private static IEnumerable<string> Norm(IEnumerable<string> meshes) =>
        meshes.Where(m => !string.IsNullOrEmpty(m)).Distinct(StringComparer.Ordinal);

    /// <summary>这一批网格里还没被撤销的改动步数（底栏「修改 X 步」）。</summary>
    public int MeshStepCount(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            var n = 0;
            foreach (var mesh in Norm(meshes))
                if (_feUndo.TryGetValue(mesh, out var list)) n += list.Count;
            return n;
        }
    }

    public bool MeshCanUndo(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            foreach (var mesh in Norm(meshes))
                if (_feUndo.TryGetValue(mesh, out var list) && list.Count > 0) return true;
            return false;
        }
    }

    public bool MeshCanRedo(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            foreach (var mesh in Norm(meshes))
                if (_feRedo.TryGetValue(mesh, out var list) && list.Count > 0) return true;
            return false;
        }
    }

    /// <summary>撤销这批网格里最近的一步（跨网格按时间先后）。</summary>
    public bool UndoLast(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            string? pickMesh = null;
            FeHistoryStep? pick = null;
            foreach (var mesh in Norm(meshes))
                if (_feUndo.TryGetValue(mesh, out var list) && list.Count > 0 && (pick == null || list[^1].Seq > pick.Seq))
                {
                    pick = list[^1];
                    pickMesh = mesh;
                }
            if (pick == null || pickMesh == null) return false;
            if (!_feDrafts.TryGetValue(pickMesh, out var draft)) return false;
            draft.Restore(pick.Before);
            var list2 = _feUndo[pickMesh];
            list2.RemoveAt(list2.Count - 1);
            if (list2.Count == 0) _feUndo.Remove(pickMesh);
            if (!_feRedo.TryGetValue(pickMesh, out var redo))
            {
                redo = [];
                _feRedo[pickMesh] = redo;
            }
            redo.Add(pick);
        }
        PublishMesh();
        return true;
    }

    /// <summary>重做这批网格里下一步被撤销的动作（按原先后顺序）。</summary>
    public bool RedoLast(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            string? pickMesh = null;
            FeHistoryStep? pick = null;
            foreach (var mesh in Norm(meshes))
                if (_feRedo.TryGetValue(mesh, out var list) && list.Count > 0 && (pick == null || list[^1].Seq < pick.Seq))
                {
                    pick = list[^1];
                    pickMesh = mesh;
                }
            if (pick == null || pickMesh == null) return false;
            if (!_feDrafts.TryGetValue(pickMesh, out var draft)) return false;
            draft.Restore(pick.After);
            var rlist = _feRedo[pickMesh];
            rlist.RemoveAt(rlist.Count - 1);
            if (rlist.Count == 0) _feRedo.Remove(pickMesh);
            if (!_feUndo.TryGetValue(pickMesh, out var undo))
            {
                undo = [];
                _feUndo[pickMesh] = undo;
            }
            undo.Add(pick);
        }
        PublishMesh();
        return true;
    }

    /// <summary>丢弃这份网格的草稿（回到原始结构），步历史一起清掉。</summary>
    public void Discard(string mesh)
    {
        bool removed;
        lock (_gate)
        {
            removed = _feDrafts.Remove(mesh);
            _feUndo.Remove(mesh);
            _feRedo.Remove(mesh);
        }
        if (removed) PublishMesh();
    }

    public bool IsDirty(string mesh)
    {
        var draft = DraftOf(mesh);
        return draft != null && draft.IsDirty;
    }

    // ───────────────────────────── 眼睛（逐项预览显隐，不落盘） ─────────────────────────────

    /// <summary>这一块（源 submesh + 连通块号）当前在预览里是否被眼睛关掉了。</summary>
    public bool IsHidden(string mesh, int source, int comp)
    {
        lock (_gate) return _feHidden.TryGetValue(mesh, out var set) && set.Contains((source, comp));
    }

    /// <summary>把一批连通块（组 / submesh / 单块 / 整网格的眼睛）设为隐藏或显示；只影响 3D 预览。</summary>
    public void SetHidden(string mesh, IEnumerable<(int Source, int Comp)> comps, bool hidden)
    {
        lock (_gate)
        {
            if (!_feHidden.TryGetValue(mesh, out var set))
            {
                if (!hidden) return;
                set = [];
                _feHidden[mesh] = set;
            }
            foreach (var comp in comps)
            {
                if (hidden) set.Add(comp);
                else set.Remove(comp);
            }
            if (set.Count == 0) _feHidden.Remove(mesh);
        }
        PublishMesh();
    }

    /// <summary>把眼睛的隐藏集合套进假人 payload：每个网格带一份「源 submesh → 隐藏的连通块号」。</summary>
    public MannequinPayload ApplyPreview(MannequinPayload payload)
    {
        lock (_gate)
        {
            if (_feHidden.Count == 0) return payload;
            var meshes = new List<MannequinMeshPayload>(payload.Meshes.Count);
            foreach (var mesh in payload.Meshes)
            {
                if (!_feHidden.TryGetValue(mesh.Name, out var set) || set.Count == 0)
                {
                    meshes.Add(mesh);
                    continue;
                }
                var map = new Dictionary<int, int[]>();
                foreach (var group in set.GroupBy(c => c.Source))
                    map[group.Key] = group.Select(c => c.Comp).Distinct().OrderBy(c => c).ToArray();
                meshes.Add(mesh with { HiddenComponents = map });
            }
            return payload with { Meshes = meshes };
        }
    }

    // ───────────────────────────── 应用（落盘） ─────────────────────────────

    /// <summary>
    /// 把这份网格的草稿落盘：手术（<see cref="MeshGroupSurgery.Apply"/>）→ 写进导入库（替换件或原地改）
    /// → 新建的 gid 自动补进这一部位（主件 / 子件）的掩码位（<paramref name="sub"/> 为 null = 从网格列表进来、不知道主 / 子件 → 不补掩码位）。
    /// 返回 null = 成功；否则错误码。
    /// </summary>
    public string? Apply(string mesh, string part, bool? sub)
    {
        MeshGroupDraft? draft;
        MeshTree? tree;
        lock (_gate)
        {
            _feDrafts.TryGetValue(mesh, out draft);
            _feTrees.TryGetValue(mesh, out tree);
        }
        if (draft == null || !draft.IsDirty) return null;
        tree ??= TreeOf(mesh);
        if (tree == null) return "mesh_not_found";

        var bytes = _feHost.Files.Read(mesh, "mesh");
        if (bytes == null) return "mesh_not_found";
        var entryPath = _feHost.Files.PathOf(mesh, "mesh") ?? mesh;

        var plan = draft.ToPlan();
        var result = MeshGroupSurgery.Apply(bytes, entryPath, plan);
        if (result.Error != null || result.Bytes == null)
        {
            AppPaths.Log($"file-edit apply failed {mesh}: {result.Error} [{string.Join("; ", result.Notes.Take(4))}]");
            return result.Error ?? "mesh_surgery_failed";
        }

        // 落盘收给事务（预检 → 写布局/清单/登记 → 掩码补位落盘 → 失败整体回滚 → 成功才清草稿/缓存）
        var error = MeshSurgeryTx.Run(_feHost, _feAssets, _workspace, new MeshSurgeryTxRequest(
            mesh, part, sub, tree.Groups.Select(g => g.Gid).ToList(), result), ForgetMesh);
        if (error != null)
        {
            if (error == "save_failed") PublishMesh();
            return error;
        }
        PublishMesh();
        return null;
    }

    /// <summary>
    /// 清掉这份网格的缓存态（草稿 / 树 / 眼睛 / 步历史）并让 3D 与「部位件」gid 缓存重取。
    /// 磁盘上这份网格的字节变了（手术落盘 / 替换件被还原）都走这一处。
    /// </summary>
    private void ForgetMesh(string mesh)
    {
        lock (_gate)
        {
            _feDrafts.Remove(mesh);
            _feDraftTargets.Remove(mesh);
            _feTrees.Remove(mesh);
            _feTreeSha.Remove(mesh);
            _feHidden.Remove(mesh);          // 结构变了，旧的连通块号作废
            _feUndo.Remove(mesh);            // 已落盘，步历史作废
            _feRedo.Remove(mesh);
        }
        _feAssembler.ClearGidCache();       // 新 gid 的可见性要靠重读网格才算得对
        _feLookup.Invalidate(mesh);         // 编辑页「部位件」的 gid 列表缓存（MeshLookup）要撤掉，不然新开的组显示不出来
        Interlocked.Increment(ref _feGeometryVersion);
    }

    /// <summary>
    /// 「网格管理」里把改组出来的替换件还原成原版之后调用：导入库那份没了，网格回到 pak 里原版那份，
    /// 这份网格的缓存与 3D 几何必须一起作废，否则树 / 3D 还停在改过的那份。
    /// </summary>
    public void InvalidateMesh(string mesh)
    {
        ForgetMesh(mesh);
        PublishMesh();
    }
    private void PublishMesh()
    {
        Commit(AppChange.MeshDoc, "MeshDoc");
    }

    private void DisposeMeshDoc()
    {
        if (_feHost != null) _feHost.DataChanged -= OnStylesChanged;
        if (_feAssets != null) _feAssets.MeshReverted -= OnMeshReverted;
    }

    public MeshDocSnapshot MeshDoc => BuildMeshDocSnapshot();

    private MeshDocSnapshot BuildMeshDocSnapshot()
    {
        lock (_gate)
        {
            var dirty = 0;
            foreach (var draft in _feDrafts.Values) if (draft.IsDirty) dirty++;
            return new MeshDocSnapshot(_feGeometryVersion, _feTrees.Count, _feDrafts.Count, dirty, _feHidden.Count, _feUndo.Count);
        }
    }
}
