using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 「NPC 套装」页的会话态（单例）：选中的 NPC、当前套装号、中栏草稿（五个槽位）、已应用的待导出改动、导出列表行。
/// <para>
/// 口径（用户定）：中栏一切改动先落**草稿**、不记录；点「应用」才把草稿记成**已应用改动**
/// （导出弹窗的 NPC 列表里就有这个 NPC、左下角修改计数 +1）；「取消」= 草稿回到上次「应用」后的状态
/// （没应用过就回原表）。克隆那块的「应用」**只把来源 NPC 所选那套的五格替换进草稿**（假人同步），
/// 不记录、不能取代中栏顶部的「应用」——要进导出列表还得再点顶部「应用」。
/// **背包、内衣两槽不显示、不克隆、不改**。3D 假人五槽跟着草稿走（每次变化都经 <see cref="MannequinState.ApplyNpcPreset"/> 同步）。
/// </para>
/// </summary>
public sealed class NpcPresetState : IDisposable
{
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly MannequinState _mannequin;
    private readonly object _gate = new();

    public NpcPresetState(AppHost host, WorkspaceState workspace, MannequinState mannequin)
    {
        _host = host;
        _workspace = workspace;
        _mannequin = mannequin;
        _host.Npcs.Loaded += OnTableLoaded;
    }

    public event Action? Changed;

    private uint _selectedId;       // 0 = 没选
    private int _costumeIndex;      // 0 起
    private Dictionary<string, string?>? _draft;   // 当前 NPC 当前套的草稿（5 个分类；null = 不穿）

    // 已应用改动：npcId → 套下标 → 分类 → 样式名（null = 不穿）；只存与原表不同的格
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, string?>>> _applied = new();

    // 克隆区选中的来源（NPC id + 套下标，0 / -1 = 没选）与「切换预览」开关
    private uint _cloneNpcId;
    private int _cloneCostume;
    private bool _previewSource;

    public uint SelectedId { get { lock (_gate) return _selectedId; } }

    /// <summary>当前选中的 NPC（没选 / 表里找不到回 null）。</summary>
    public NpcEntry? Selected
    {
        get
        {
            uint id;
            lock (_gate) id = _selectedId;
            return id == 0 ? null : _host.Npcs.Entries.FirstOrDefault(e => e.Id == id);
        }
    }

    /// <summary>当前套装号（0 起；没选 / 没套时当 0）。</summary>
    public int CostumeIndex { get { lock (_gate) return _costumeIndex; } }

    /// <summary>当前中栏草稿（五个分类的样式名；null = 不穿）。没选 NPC 时是空表。</summary>
    public IReadOnlyDictionary<string, string?> Slots
    {
        get
        {
            lock (_gate)
                return _draft == null
                    ? new Dictionary<string, string?>(StringComparer.Ordinal)
                    : new Dictionary<string, string?>(_draft, StringComparer.Ordinal);
        }
    }

    /// <summary>克隆区选的来源 NPC（0 = 没选）。</summary>
    public uint CloneNpcId { get { lock (_gate) return _cloneNpcId; } }

    /// <summary>克隆区选的来源套下标（0 起）。</summary>
    public int CloneCostumeIndex { get { lock (_gate) return _cloneCostume; } }

    /// <summary>选了来源 NPC（「切换预览」可点）。</summary>
    public bool HasCloneSource
    {
        get
        {
            uint id;
            lock (_gate) id = _cloneNpcId;
            return id != 0 && _host.Npcs.Entries.Any(e => e.Id == id);
        }
    }

    /// <summary>「切换预览」按下状态：假人穿克隆来源 NPC 的外观；弹起 = 穿当前 NPC 的外观（草稿）。</summary>
    public bool PreviewSource
    {
        get { lock (_gate) return _previewSource && _cloneNpcId != 0; }
    }

    /// <summary>克隆区换了来源 NPC / 来源套：记下来并重新同步假人（预览按下时立刻换上来源外观）。</summary>
    public void SetCloneSource(uint npcId, int costumeIndex)
    {
        var entry = npcId == 0 ? null : _host.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
        lock (_gate)
        {
            _cloneNpcId = entry?.Id ?? 0;
            _cloneCostume = entry == null || entry.Costumes.Count == 0 ? 0 : Math.Clamp(costumeIndex, 0, entry.Costumes.Count - 1);
            if (_cloneNpcId == 0) _previewSource = false;   // 来源被清掉：预览自动弹起
        }
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>「切换预览」：按下 → 假人穿来源 NPC 的外观；弹起 → 回当前 NPC 的外观（草稿）。没选来源时点不动。</summary>
    public void TogglePreviewSource()
    {
        if (!HasCloneSource) return;
        lock (_gate) _previewSource = !_previewSource;
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>草稿与「上次应用后」的状态不同（「应用」可点）。</summary>
    public bool HasDraftChanges
    {
        get
        {
            uint id; int idx; Dictionary<string, string?>? draft;
            lock (_gate) { id = _selectedId; idx = _costumeIndex; draft = _draft; }
            if (id == 0 || draft == null) return false;
            var baseline = Baseline(id, idx, withApplied: true);
            foreach (var c in MannequinState.NpcPresetCategories)
                if (!string.Equals(draft.GetValueOrDefault(c), baseline.GetValueOrDefault(c), StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>选中一个 NPC（0 / 表里没有 = 不选）：套号回第 1 套，草稿 = 已应用/原表，假人同步。</summary>
    public void Select(uint npcId)
    {
        lock (_gate)
        {
            if (_selectedId == npcId) return;
            _selectedId = npcId;
            _costumeIndex = 0;
        }
        ReloadDraftFromBaseline();
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>切换当前编辑的套装（0 起，自动夹到范围内）；草稿重新载入，假人同步。</summary>
    public void SelectCostume(int index)
    {
        var npc = Selected;
        if (npc == null || npc.Costumes.Count == 0) return;
        index = Math.Clamp(index, 0, npc.Costumes.Count - 1);
        lock (_gate)
        {
            if (_costumeIndex == index) return;
            _costumeIndex = index;
        }
        ReloadDraftFromBaseline();
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>改草稿里的一个槽（空串 / null = 不穿）。只认 <see cref="MannequinState.NpcPresetCategories"/> 里的五个分类。</summary>
    public void SetSlot(string category, string? styleName)
    {
        if (!MannequinState.NpcPresetCategories.Contains(category, StringComparer.Ordinal)) return;
        var name = string.IsNullOrWhiteSpace(styleName) ? null : styleName!.Trim();
        lock (_gate)
        {
            if (_selectedId == 0 || _draft == null) return;
            _draft[category] = name;
        }
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>某个分类的候选样式（只列当前 NPC 性别的那一套，按编号排）。</summary>
    public IReadOnlyList<StyleRow> Candidates(string category)
    {
        var gender = MannequinState.GenderCode(Selected?.Gender);
        if (gender == null) return [];
        return _workspace.WorkingRows
            .Where(row => string.Equals(row.Category, category, StringComparison.Ordinal) &&
                          string.Equals(row.Gender, gender, StringComparison.Ordinal))
            .OrderBy(row => row.Number)
            .ThenBy(row => row.Style, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>「应用」：把草稿里与原表不同的格记成已应用改动（草稿没改动回 false、什么都不记）。</summary>
    public bool Apply()
    {
        uint id; int idx; Dictionary<string, string?>? draft;
        lock (_gate) { id = _selectedId; idx = _costumeIndex; draft = _draft == null ? null : new Dictionary<string, string?>(_draft, StringComparer.Ordinal); }
        if (id == 0 || draft == null) return false;
        var original = Baseline(id, idx, withApplied: false);
        var changed = false;
        lock (_gate)
        {
            if (!_applied.TryGetValue(id, out var bySet)) _applied[id] = bySet = new();
            if (!bySet.TryGetValue(idx, out var over)) bySet[idx] = over = new(StringComparer.Ordinal);
            foreach (var c in MannequinState.NpcPresetCategories)
            {
                var value = draft.GetValueOrDefault(c);
                if (string.Equals(value, original.GetValueOrDefault(c), StringComparison.Ordinal))
                {
                    if (over.Remove(c)) changed = true;
                }
                else if (!over.TryGetValue(c, out var cur) || !string.Equals(cur, value, StringComparison.Ordinal))
                {
                    over[c] = value;
                    changed = true;
                }
            }
            if (over.Count == 0) bySet.Remove(idx);
            if (bySet.Count == 0) _applied.Remove(id);
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>「取消」：草稿回到上次「应用」后的状态（没应用过回原表）；已应用的改动不动。假人同步。</summary>
    public void Cancel()
    {
        ReloadDraftFromBaseline();
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>
    /// 克隆（克隆那块的「应用」）：把来源 NPC 的第 <paramref name="sourceCostumeIndex"/> 套（0 起）五个槽
    /// 替换进当前 NPC 当前套的**草稿**（假人同步）。**不记录、不调 <see cref="Apply"/>**——
    /// 操作要进导出列表，还得再点中栏顶部的「应用」。
    /// </summary>
    public bool ApplyClone(uint sourceNpcId, int sourceCostumeIndex)
    {
        var target = Selected;
        if (target == null) return false;
        int targetIdx;
        lock (_gate) targetIdx = _costumeIndex;
        if (targetIdx < 0 || targetIdx >= target.Costumes.Count) return false;
        var source = _host.Npcs.Entries.FirstOrDefault(e => e.Id == sourceNpcId);
        if (source == null || sourceCostumeIndex < 0 || sourceCostumeIndex >= source.Costumes.Count) return false;
        if (!TryResolveCostume(source, sourceCostumeIndex, out var map)) return false;

        lock (_gate)
        {
            if (_selectedId != target.Id || _draft == null) return false;
            foreach (var (category, name) in map) _draft[category] = name;
        }
        SyncMannequin();
        Changed?.Invoke();
        return true;
    }

    // ── 已应用改动的计数 / 导出 ──────────────────────────────────────────────

    /// <summary>有已应用改动的 NPC 个数（左下角修改计数 + 导出按钮的可用判据）。</summary>
    public int EditedCount { get { lock (_gate) return _applied.Count; } }

    public bool IsEdited(uint npcId) { lock (_gate) return _applied.ContainsKey(npcId); }

    /// <summary>导出弹窗 NPC 列的候选行（每个已修改 NPC 一行，按整表顺序）。</summary>
    public IReadOnlyList<NpcExportRow> ExportRows()
    {
        HashSet<uint> ids;
        lock (_gate) ids = _applied.Keys.ToHashSet();
        if (ids.Count == 0) return [];
        return _host.Npcs.Entries
            .Where(e => ids.Contains(e.Id))
            .Select(e => new NpcExportRow(e.Id, e.Name, MannequinState.GenderCode(e.Gender), e.Costumes.Count))
            .ToArray();
    }

    /// <summary>把选中的 NPC id 集合翻成 <see cref="NpcPresetEdit.Apply"/> 吃的改动表（套号 1 起）。</summary>
    public IReadOnlyList<NpcEdit> EditsFor(IEnumerable<uint> npcIds)
    {
        var list = new List<NpcEdit>();
        lock (_gate)
        {
            foreach (var id in npcIds.Distinct())
            {
                if (!_applied.TryGetValue(id, out var bySet)) continue;
                foreach (var (idx, over) in bySet.OrderBy(kv => kv.Key))
                    if (over.Count > 0)
                        list.Add(new NpcEdit(id, idx + 1, over.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)));
            }
        }
        return list;
    }

    // ── 内部 ─────────────────────────────────────────────────────────────────

    /// <summary>某 NPC 某套的解析值（样式名；解不出来的格为 null）。失败回 false。</summary>
    private bool TryResolveCostume(NpcEntry npc, int costumeIndex, out Dictionary<string, string?> map)
    {
        map = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var c in MannequinState.NpcPresetCategories) map[c] = null;
        if (costumeIndex < 0 || costumeIndex >= npc.Costumes.Count) return false;
        var gender = MannequinState.GenderCode(npc.Gender);
        if (gender == null) return true;
        var resolved = NpcCostumeMap.Resolve(_workspace.WorkingRows, gender, npc.Costumes[costumeIndex]);
        foreach (var c in MannequinState.NpcPresetCategories)
            if (resolved.TryGetValue(c, out var name)) map[c] = name;
        return true;
    }

    /// <summary>基线值：<paramref name="withApplied"/> 为真 = 原表 + 已应用改动；为假 = 原表。</summary>
    private Dictionary<string, string?> Baseline(uint npcId, int costumeIndex, bool withApplied)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var c in MannequinState.NpcPresetCategories) map[c] = null;
        var npc = _host.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
        if (npc == null) return map;
        if (!TryResolveCostume(npc, costumeIndex, out var original)) return map;
        map = original;
        if (!withApplied) return map;
        lock (_gate)
        {
            if (_applied.TryGetValue(npcId, out var bySet) && bySet.TryGetValue(costumeIndex, out var over))
                foreach (var (c, value) in over)
                    if (map.ContainsKey(c)) map[c] = value;
        }
        return map;
    }

    private void ReloadDraftFromBaseline()
    {
        uint id; int idx;
        lock (_gate) { id = _selectedId; idx = _costumeIndex; }
        var fresh = id == 0 ? null : Baseline(id, idx, withApplied: true);
        lock (_gate) _draft = fresh;
    }

    /// <summary>把假人五槽（+ 性别 + 发型）同步成中栏草稿；「切换预览」按下时改穿克隆来源 NPC 的外观。</summary>
    private void SyncMannequin()
    {
        var npc = Selected;
        if (npc == null) return;
        uint srcId; int srcIdx; bool preview;
        lock (_gate) { srcId = _cloneNpcId; srcIdx = _cloneCostume; preview = _previewSource; }
        if (preview && srcId != 0)
        {
            var source = _host.Npcs.Entries.FirstOrDefault(e => e.Id == srcId);
            if (source != null && TryResolveCostume(source, srcIdx, out var sourceMap))
            {
                _mannequin.ApplyNpcPreset(MannequinState.GenderCode(source.Gender), source.Hair, sourceMap);
                return;
            }
        }
        _mannequin.ApplyNpcPreset(MannequinState.GenderCode(npc.Gender), npc.Hair, Slots);
    }

    private void OnTableLoaded()
    {
        uint id;
        lock (_gate) id = _selectedId;
        if (id != 0 && _host.Npcs.Entries.All(e => e.Id != id))
        {
            lock (_gate) { _selectedId = 0; _costumeIndex = 0; _draft = null; }
        }
        else
        {
            ReloadDraftFromBaseline();
            SyncMannequin();
        }
        Changed?.Invoke();
    }

    public void Dispose() => _host.Npcs.Loaded -= OnTableLoaded;
}

/// <summary>导出弹窗 NPC 列的一行：已修改的 NPC（<see cref="GenderCode"/> 是假人性别码 "F"/"M"/null，用于男女筛选）。</summary>
public sealed record NpcExportRow(uint NpcId, string Name, string? GenderCode, int CostumeCount);
