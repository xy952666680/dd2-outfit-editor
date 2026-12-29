using System.Security.Cryptography;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 「文件修改」页的会话态：网格分组草稿（先缓存、点「应用」才写盘）+ 眼睛的预览状态（不落盘、不进导出）。
/// <para>
/// 树数据按网格名 + 内容 sha 缓存；换数据（<see cref="AppHost.StylesChanged"/>）清缓存与草稿。
/// 眼睛只记 (网格, gid) → 显隐的覆盖值，由 <see cref="ApplyPreview"/> 塞进假人 payload 的 visibleByGid，
/// 不改样式行掩码、不写任何文件。
/// </para>
/// </summary>
public sealed class FileEditState : IDisposable
{
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly NewAssetState _assets;
    private readonly SceneAssembler _assembler;
    private readonly MeshLookup _lookup;
    private readonly object _gate = new();

    private readonly Dictionary<string, MeshTree> _trees = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _treeSha = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MeshGroupDraft> _drafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(int Source, int Comp)>> _hidden = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<HistoryStep>> _undo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<HistoryStep>> _redo = new(StringComparer.Ordinal);
    private long _seq;
    private long _geometryVersion;

    /// <summary>一步改动：Before → After 两份草稿快照（撤销 / 重做按步还原）。Seq 全局递增，多网格之间按时间先后走。</summary>
    private sealed record HistoryStep(long Seq, List<MeshGroupDraftGroup> Before, List<MeshGroupDraftGroup> After);

    public FileEditState(AppHost host, WorkspaceState workspace, NewAssetState assets, SceneAssembler assembler, MeshLookup lookup)
    {
        _host = host;
        _workspace = workspace;
        _assets = assets;
        _assembler = assembler;
        _lookup = lookup;
        _host.StylesChanged += OnStylesChanged;
        _assets.MeshReverted += OnMeshReverted;
    }

    /// <summary>替换件还原回原版：这份网格的树 / 草稿 / gid 缓存 / 3D 几何一起作废（所有还原入口共用，别靠调用方记得调）。</summary>
    private void OnMeshReverted(string mesh) => InvalidateMesh(mesh);

    public event Action? Changed;

    /// <summary>几何版本：写盘每成功一次 +1；3D 侧靠它清掉岛里按名字缓存的旧几何。</summary>
    public long GeometryVersion => Volatile.Read(ref _geometryVersion);

    private void OnStylesChanged()
    {
        lock (_gate)
        {
            _trees.Clear();
            _treeSha.Clear();
            _drafts.Clear();
            _hidden.Clear();
            _undo.Clear();
            _redo.Clear();
        }
        Changed?.Invoke();
    }

    // ───────────────────────────── 树 / 草稿 ─────────────────────────────

    /// <summary>读（或从缓存取）这份网格的 LOD0 分组树；读不到返回 null。</summary>
    public MeshTree? TreeOf(string? mesh)
    {
        var name = mesh?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var bytes = _host.Files.Read(name, "mesh");
        if (bytes == null) return null;
        var sha = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        lock (_gate)
        {
            if (_treeSha.TryGetValue(name, out var cachedSha) && cachedSha == sha &&
                _trees.TryGetValue(name, out var cached))
            {
                return cached;
            }
        }
        var entry = _host.Files.PathOf(name, "mesh") ?? name;
        var tree = MeshGroupSurgery.ReadTree(bytes, entry);
        if (tree == null) return null;
        lock (_gate)
        {
            _trees[name] = tree;
            _treeSha[name] = sha;
        }
        return tree;
    }

    /// <summary>当前草稿（没改过就是 null → 显示原始树）。</summary>
    public MeshGroupDraft? DraftOf(string mesh)
    {
        lock (_gate) return _drafts.GetValueOrDefault(mesh);
    }

    public MeshGroupDraft? EnsureDraft(string mesh)
    {
        lock (_gate)
        {
            if (_drafts.TryGetValue(mesh, out var existing)) return existing;
        }
        var tree = TreeOf(mesh);
        if (tree == null) return null;
        var draft = new MeshGroupDraft(tree);
        lock (_gate) _drafts[mesh] = draft;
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
        Changed?.Invoke();
        return true;
    }

    public bool MergeGroup(string mesh, int fromGid, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MergeGroup(fromGid, toGid)) return false;
        Record(mesh, before, draft);
        Changed?.Invoke();
        return true;
    }

    public bool MoveSubmesh(string mesh, int fromGid, int subIndex, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MoveSubmesh(fromGid, subIndex, toGid)) return false;
        Record(mesh, before, draft);
        Changed?.Invoke();
        return true;
    }

    public bool MoveComponent(string mesh, int fromGid, int subIndex, int componentId, int toGid)
    {
        var draft = EnsureDraft(mesh);
        if (draft == null) return false;
        var before = draft.Snapshot();
        if (!draft.MoveComponent(fromGid, subIndex, componentId, toGid)) return false;
        Record(mesh, before, draft);
        Changed?.Invoke();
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
        Changed?.Invoke();
        return true;
    }

    // ───────────────────────────── 步历史（底栏：修改 X 步 / 撤销 / 重做） ─────────────────────────────

    private void Record(string mesh, List<MeshGroupDraftGroup> before, MeshGroupDraft draft)
    {
        lock (_gate)
        {
            if (!_undo.TryGetValue(mesh, out var list))
            {
                list = [];
                _undo[mesh] = list;
            }
            list.Add(new HistoryStep(++_seq, before, draft.Snapshot()));
            _redo.Remove(mesh);              // 新动作把「重做」那条线截断
        }
    }

    private static IEnumerable<string> Norm(IEnumerable<string> meshes) =>
        meshes.Where(m => !string.IsNullOrEmpty(m)).Distinct(StringComparer.Ordinal);

    /// <summary>这一批网格里还没被撤销的改动步数（底栏「修改 X 步」）。</summary>
    public int StepCount(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            var n = 0;
            foreach (var mesh in Norm(meshes))
                if (_undo.TryGetValue(mesh, out var list)) n += list.Count;
            return n;
        }
    }

    public bool CanUndo(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            foreach (var mesh in Norm(meshes))
                if (_undo.TryGetValue(mesh, out var list) && list.Count > 0) return true;
            return false;
        }
    }

    public bool CanRedo(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            foreach (var mesh in Norm(meshes))
                if (_redo.TryGetValue(mesh, out var list) && list.Count > 0) return true;
            return false;
        }
    }

    /// <summary>撤销这批网格里最近的一步（跨网格按时间先后）。</summary>
    public bool UndoLast(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            string? pickMesh = null;
            HistoryStep? pick = null;
            foreach (var mesh in Norm(meshes))
                if (_undo.TryGetValue(mesh, out var list) && list.Count > 0 && (pick == null || list[^1].Seq > pick.Seq))
                {
                    pick = list[^1];
                    pickMesh = mesh;
                }
            if (pick == null || pickMesh == null) return false;
            if (!_drafts.TryGetValue(pickMesh, out var draft)) return false;
            draft.Restore(pick.Before);
            var list2 = _undo[pickMesh];
            list2.RemoveAt(list2.Count - 1);
            if (list2.Count == 0) _undo.Remove(pickMesh);
            if (!_redo.TryGetValue(pickMesh, out var redo))
            {
                redo = [];
                _redo[pickMesh] = redo;
            }
            redo.Add(pick);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>重做这批网格里下一步被撤销的动作（按原先后顺序）。</summary>
    public bool RedoLast(IEnumerable<string> meshes)
    {
        lock (_gate)
        {
            string? pickMesh = null;
            HistoryStep? pick = null;
            foreach (var mesh in Norm(meshes))
                if (_redo.TryGetValue(mesh, out var list) && list.Count > 0 && (pick == null || list[^1].Seq < pick.Seq))
                {
                    pick = list[^1];
                    pickMesh = mesh;
                }
            if (pick == null || pickMesh == null) return false;
            if (!_drafts.TryGetValue(pickMesh, out var draft)) return false;
            draft.Restore(pick.After);
            var rlist = _redo[pickMesh];
            rlist.RemoveAt(rlist.Count - 1);
            if (rlist.Count == 0) _redo.Remove(pickMesh);
            if (!_undo.TryGetValue(pickMesh, out var undo))
            {
                undo = [];
                _undo[pickMesh] = undo;
            }
            undo.Add(pick);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>丢弃这份网格的草稿（回到原始结构），步历史一起清掉。</summary>
    public void Discard(string mesh)
    {
        bool removed;
        lock (_gate)
        {
            removed = _drafts.Remove(mesh);
            _undo.Remove(mesh);
            _redo.Remove(mesh);
        }
        if (removed) Changed?.Invoke();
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
        lock (_gate) return _hidden.TryGetValue(mesh, out var set) && set.Contains((source, comp));
    }

    /// <summary>把一批连通块（组 / submesh / 单块 / 整网格的眼睛）设为隐藏或显示；只影响 3D 预览。</summary>
    public void SetHidden(string mesh, IEnumerable<(int Source, int Comp)> comps, bool hidden)
    {
        lock (_gate)
        {
            if (!_hidden.TryGetValue(mesh, out var set))
            {
                if (!hidden) return;
                set = [];
                _hidden[mesh] = set;
            }
            foreach (var comp in comps)
            {
                if (hidden) set.Add(comp);
                else set.Remove(comp);
            }
            if (set.Count == 0) _hidden.Remove(mesh);
        }
        Changed?.Invoke();
    }

    /// <summary>把眼睛的隐藏集合套进假人 payload：每个网格带一份「源 submesh → 隐藏的连通块号」。</summary>
    public MannequinPayload ApplyPreview(MannequinPayload payload)
    {
        lock (_gate)
        {
            if (_hidden.Count == 0) return payload;
            var meshes = new List<MannequinMeshPayload>(payload.Meshes.Count);
            foreach (var mesh in payload.Meshes)
            {
                if (!_hidden.TryGetValue(mesh.Name, out var set) || set.Count == 0)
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
            _drafts.TryGetValue(mesh, out draft);
            _trees.TryGetValue(mesh, out tree);
        }
        if (draft == null || !draft.IsDirty) return null;
        tree ??= TreeOf(mesh);
        if (tree == null) return "mesh_not_found";

        var bytes = _host.Files.Read(mesh, "mesh");
        if (bytes == null) return "mesh_not_found";
        var entryPath = _host.Files.PathOf(mesh, "mesh") ?? mesh;

        var plan = draft.ToPlan();
        var result = MeshGroupSurgery.Apply(bytes, entryPath, plan);
        if (result.Error != null || result.Bytes == null)
        {
            AppPaths.Log($"file-edit apply failed {mesh}: {result.Error} [{string.Join("; ", result.Notes.Take(4))}]");
            return result.Error ?? "mesh_surgery_failed";
        }

        var error = _assets.WriteMesh(mesh, result.Bytes, result.Gids.ToArray());
        if (error != null)
        {
            AppPaths.Log($"file-edit write failed {mesh}: {error}");
            return error;
        }

        // 新建的 gid 要自动把位补进这一部位（主件槽 4 / 子件槽 5）的掩码，否则游戏里新组默认不显示
        var before = new HashSet<int>(tree.Groups.Select(g => g.Gid));
        var created = result.Gids.Where(g => !before.Contains(g)).ToArray();
        if (created.Length > 0 && sub.HasValue && !string.IsNullOrEmpty(part) &&
            _workspace.SetPartMaskBits(part, sub.Value, created, on: true) == false)
        {
            // 网格已写盘、掩码已改内存但没落盘：保留草稿不清（不 ForgetMesh），把失败交还界面
            AppPaths.Log($"file-edit apply mask save failed {mesh}: {_workspace.SaveError}");
            Changed?.Invoke();
            return "save_failed";
        }

        ForgetMesh(mesh);
        AppPaths.Log($"file-edit apply ok {mesh}: gids={string.Join(",", result.Gids)} new={string.Join(",", created)} notes={string.Join("; ", result.Notes)}");
        Changed?.Invoke();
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
            _drafts.Remove(mesh);
            _trees.Remove(mesh);
            _treeSha.Remove(mesh);
            _hidden.Remove(mesh);          // 结构变了，旧的连通块号作废
            _undo.Remove(mesh);            // 已落盘，步历史作废
            _redo.Remove(mesh);
        }
        _assembler.ClearGidCache();       // 新 gid 的可见性要靠重读网格才算得对
        _lookup.Invalidate(mesh);         // 编辑页「部位件」的 gid 列表缓存（MeshLookup）要撤掉，不然新开的组显示不出来
        Interlocked.Increment(ref _geometryVersion);
    }

    /// <summary>
    /// 「网格管理」里把改组出来的替换件还原成原版之后调用：导入库那份没了，网格回到 pak 里原版那份，
    /// 这份网格的缓存与 3D 几何必须一起作废，否则树 / 3D 还停在改过的那份。
    /// </summary>
    public void InvalidateMesh(string mesh)
    {
        ForgetMesh(mesh);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _host.StylesChanged -= OnStylesChanged;
        _assets.MeshReverted -= OnMeshReverted;
    }
}
