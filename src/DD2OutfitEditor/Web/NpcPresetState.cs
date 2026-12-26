using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 「NPC 套装」页的会话态（单例）：选中的 NPC、当前套装号、按 (NPC, 套) 存的草稿、已应用的待导出改动、导出列表行。
/// <para>
/// 口径（用户定）：进这一页后所有改动都**暂存**（草稿按 NPC + 套各存一份），切换 NPC / 切换套装不丢操作；
/// 点「应用」把**全部**草稿一次性记成**已应用改动**（导出弹窗里每个改过的套一行、左下角「已改 N 套」+1）；
/// 「取消」= 只把**当前这套**草稿回到上次「应用」后的状态（别的 NPC / 套的草稿不动）。
/// 克隆那块的「套用」**只把来源 NPC 所选那套的五格替换进当前草稿**（假人同步），
/// 不记录、不能取代中栏顶部的「应用」——要进导出列表还得再点顶部「应用」。
/// **背包、内衣两槽不显示、不克隆、不改**。3D 假人五槽跟着当前草稿走（每次变化都经 <see cref="MannequinState.ApplyNpcPreset"/> 同步）。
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

    /// <summary>撤销 / 重做还原到「体型滑块值」那一步时发出（载体 = 要写回面板 `_bodyValues` 的整份值）。</summary>
    public event Action<IReadOnlyDictionary<string, double>>? BodyRestored;

    private uint _selectedId;       // 0 = 没选
    private int _costumeIndex;      // 0 起
    private int _appearanceIndex;   // 0 起（界面 `·p{N}` = N − 1）

    // 草稿：npcId → 套下标 → 五分类样式名（null = 不穿）。按 (NPC, 套) 各存一份，切 NPC / 切套都不丢。
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, string?>>> _drafts = new();

    // 已应用改动：npcId → 套下标 → 分类 → 样式名（null = 不穿）；只存与原表不同的格
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, string?>>> _applied = new();

    // NPC编辑 模式的草稿步历史：按 (NPC, 套) 各存一份 undo / redo（纯内存，关软件即丢；模拟不记步）
    private readonly NpcDraftHistory _history = new();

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

    /// <summary>当前选中的外观下标（0 起；界面 `·p{N}` = N − 1；没选时 0）。</summary>
    public int SelectedAppearance { get { lock (_gate) return _appearanceIndex; } }

    /// <summary>当前中栏草稿（五个分类的样式名；null = 不穿）。没选 NPC 时是空表。</summary>
    public IReadOnlyDictionary<string, string?> Slots
    {
        get
        {
            lock (_gate)
            {
                if (_selectedId == 0) return new Dictionary<string, string?>(StringComparer.Ordinal);
                return new Dictionary<string, string?>(DraftLocked(_selectedId, _costumeIndex), StringComparer.Ordinal);
            }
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

    /// <summary>任意 NPC / 任意套有未应用改动（「应用」可点）。</summary>
    public bool HasDraftChanges
    {
        get
        {
            lock (_gate)
            {
                foreach (var (id, bySet) in _drafts)
                    foreach (var (idx, draft) in bySet)
                    {
                        var baseline = Baseline(id, idx, withApplied: true);
                        foreach (var c in MannequinState.NpcPresetCategories)
                            if (!string.Equals(draft.GetValueOrDefault(c), baseline.GetValueOrDefault(c), StringComparison.Ordinal))
                                return true;
                    }
                return false;
            }
        }
    }

    /// <summary>
    /// 选中一个 NPC 的一份外观（0 / 表里没有 = 不选；外观下标夹到该 NPC 的外观数内）：**换 NPC** 时套号回第 1 套、
    /// 切到它自己的草稿（不丢别的 NPC 的暂存）；同一 NPC 换外观只改选中的那一行（套号 / 草稿不动）。假人同步。
    /// </summary>
    public void Select(uint npcId, int appearanceIndex = 0)
    {
        var npc = npcId == 0 ? null : _host.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
        var exists = npc != null;
        var nextApp = exists
            ? Math.Clamp(appearanceIndex, 0, Math.Max(npc!.AllAppearances.Count - 1, 0))
            : 0;
        lock (_gate)
        {
            if (_selectedId == npcId && _appearanceIndex == nextApp) return;
            var sameNpc = _selectedId == npcId;
            _selectedId = npcId;
            _appearanceIndex = nextApp;
            if (!sameNpc) _costumeIndex = 0;
            if (exists && !sameNpc) DraftLocked(npcId, 0);
        }
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>切换当前编辑的套装（0 起，自动夹到范围内）：切到那一套自己的草稿（不丢别的套的暂存），假人同步。</summary>
    public void SelectCostume(int index)
    {
        var npc = Selected;
        if (npc == null || npc.Costumes.Count == 0) return;
        index = Math.Clamp(index, 0, npc.Costumes.Count - 1);
        lock (_gate)
        {
            if (_costumeIndex == index) return;
            _costumeIndex = index;
            DraftLocked(npc.Id, index);
        }
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>改当前草稿里的一个槽（空串 / null = 不穿）。只认 <see cref="MannequinState.NpcPresetCategories"/> 里的五个分类。</summary>
    public void SetSlot(string category, string? styleName)
    {
        if (!MannequinState.NpcPresetCategories.Contains(category, StringComparer.Ordinal)) return;
        var name = string.IsNullOrWhiteSpace(styleName) ? null : styleName!.Trim();
        lock (_gate)
        {
            if (_selectedId == 0) return;
            var draft = DraftLocked(_selectedId, _costumeIndex);
            var before = new Dictionary<string, string?>(draft, StringComparer.Ordinal);
            draft[category] = name;
            _history.RecordSlots(_selectedId, _costumeIndex, before, draft);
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

    /// <summary>「应用」：把**全部** (NPC, 套) 的草稿一次性提交进已应用改动（草稿没改动回 false、什么都不记）。
    /// 提交后草稿清空（重新选该套时按「原表 + 已应用」起）。</summary>
    public bool Apply()
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var id in _drafts.Keys.ToArray())
            {
                var byDraft = _drafts[id];
                foreach (var idx in byDraft.Keys.ToArray())
                {
                    var draft = byDraft[idx];
                    var original = Baseline(id, idx, withApplied: false);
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
            }
            _drafts.Clear();
            if (_selectedId != 0) _history.Clear(_selectedId, _costumeIndex);   // 应用只清当前这套的历史
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>「取消」：只把**当前这套**的草稿回到上次「应用」后的状态（没应用过回原表）；别的 NPC / 套的草稿与已应用改动都不动。</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            if (_selectedId != 0 && _drafts.TryGetValue(_selectedId, out var bySet))
            {
                bySet.Remove(_costumeIndex);
                if (bySet.Count == 0) _drafts.Remove(_selectedId);
                _history.Clear(_selectedId, _costumeIndex);   // 取消只清当前这套的历史
            }
        }
        SyncMannequin();
        Changed?.Invoke();
    }

    /// <summary>
    /// 克隆（克隆那块的「套用」）：把来源 NPC 的第 <paramref name="sourceCostumeIndex"/> 套（0 起）五个槽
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
            if (_selectedId != target.Id) return false;
            var draft = DraftLocked(target.Id, targetIdx);
            var before = new Dictionary<string, string?>(draft, StringComparer.Ordinal);
            foreach (var (category, name) in map) draft[category] = name;
            _history.RecordSlots(target.Id, targetIdx, before, draft);   // 一次克隆套用算一步
        }
        SyncMannequin();
        Changed?.Invoke();
        return true;
    }

    // ── NPC编辑 草稿步历史（底栏：修改 X 步 / 撤销 / 重做） ────────────────────

    /// <summary>当前选中的 (NPC, 套) 还没撤销的步数（底栏「修改 N 步」；只数槽位 / 克隆 / 体型滑块，redo 不计数）。</summary>
    public int StepCount
    {
        get { lock (_gate) return _selectedId == 0 ? 0 : _history.StepCount(_selectedId, _costumeIndex); }
    }

    public bool CanUndo
    {
        get { lock (_gate) return _selectedId != 0 && _history.CanUndo(_selectedId, _costumeIndex); }
    }

    public bool CanRedo
    {
        get { lock (_gate) return _selectedId != 0 && _history.CanRedo(_selectedId, _costumeIndex); }
    }

    public bool Undo() => StepHistory(undo: true);

    public bool Redo() => StepHistory(undo: false);

    /// <summary>体型滑块一步（只在 NPC编辑 模式、选了 NPC 时记；before / after = 当前性别那套的整份值）。</summary>
    public bool RecordBodyStep(IReadOnlyDictionary<string, double> before, IReadOnlyDictionary<string, double> after)
    {
        bool recorded;
        lock (_gate)
        {
            if (_selectedId == 0) return false;
            recorded = _history.RecordBody(_selectedId, _costumeIndex, before, after);
        }
        if (recorded) Changed?.Invoke();   // 底栏步数跟着变
        return recorded;
    }

    /// <summary>撤销 / 重做当前 (NPC, 套) 最近一步：槽位快照写回草稿、体型快照经 <see cref="BodyRestored"/> 交给面板，假人同步。</summary>
    private bool StepHistory(bool undo)
    {
        NpcDraftSnapshot? restored;
        lock (_gate)
        {
            if (_selectedId == 0) return false;
            var ok = undo
                ? _history.TryUndo(_selectedId, _costumeIndex, out restored)
                : _history.TryRedo(_selectedId, _costumeIndex, out restored);
            if (!ok || restored == null) return false;
            if (restored.Slots != null)
            {
                var draft = DraftLocked(_selectedId, _costumeIndex);
                foreach (var c in MannequinState.NpcPresetCategories)
                    draft[c] = restored.Slots.TryGetValue(c, out var value) ? value : null;
            }
        }
        if (restored.Body != null) BodyRestored?.Invoke(restored.Body);
        SyncMannequin();
        Changed?.Invoke();
        return true;
    }

    // ── 已应用改动的计数 / 导出 ──────────────────────────────────────────────

    /// <summary>已改的套数（按 (NPC, 套) 计：左下角「已改 N 套」+ 导出按钮的可用判据）。</summary>
    public int EditedCount
    {
        get
        {
            lock (_gate)
            {
                var n = 0;
                foreach (var bySet in _applied.Values) n += bySet.Count;
                return n;
            }
        }
    }

    /// <summary>这个 NPC 有任意一套已应用改动（左栏行上的「已改」徽标）。</summary>
    public bool IsEdited(uint npcId) { lock (_gate) return _applied.ContainsKey(npcId); }

    /// <summary>已改的 NPC id 集合（左栏「已改」开关筛选用，喂 NpcFilter.Apply 的 editedIds）。</summary>
    public IReadOnlySet<uint> EditedIds { get { lock (_gate) return _applied.Keys.ToHashSet(); } }

    /// <summary>导出弹窗 NPC 列的候选行（每个已应用改动的 (NPC, 套) 一行，按整表顺序 + 套号）。</summary>
    public IReadOnlyList<NpcExportRow> ExportRows()
    {
        lock (_gate)
        {
            if (_applied.Count == 0) return [];
            var list = new List<NpcExportRow>();
            foreach (var entry in _host.Npcs.Entries)
            {
                if (!_applied.TryGetValue(entry.Id, out var bySet)) continue;
                var gender = MannequinState.GenderCode(entry.Gender);
                foreach (var idx in bySet.Keys.OrderBy(k => k))
                    list.Add(new NpcExportRow(entry.Id, idx, entry.Name, gender));
            }
            return list;
        }
    }

    /// <summary>把导出弹窗里勾选的 (NPC, 套) 行走翻成 <see cref="NpcPresetEdit.Apply"/> 吃的改动表（套号 1 起）。</summary>
    public IReadOnlyList<NpcEdit> EditsFor(IEnumerable<NpcExportRow> picks)
    {
        var list = new List<NpcEdit>();
        lock (_gate)
        {
            foreach (var pick in picks.Distinct())
            {
                if (!_applied.TryGetValue(pick.NpcId, out var bySet)) continue;
                if (!bySet.TryGetValue(pick.CostumeIndex, out var over) || over.Count == 0) continue;
                list.Add(new NpcEdit(pick.NpcId, pick.CostumeIndex + 1, over.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)));
            }
        }
        return list;
    }

    // ── 内部 ─────────────────────────────────────────────────────────────────

    /// <summary>某 (NPC, 套) 的草稿（没有就按「原表 + 已应用」起一份）。调用方须持锁（内部会再入 <see cref="_gate"/>，Monitor 可重入）。</summary>
    private Dictionary<string, string?> DraftLocked(uint npcId, int costumeIndex)
    {
        if (!_drafts.TryGetValue(npcId, out var bySet)) _drafts[npcId] = bySet = new();
        if (!bySet.TryGetValue(costumeIndex, out var draft))
        {
            draft = Baseline(npcId, costumeIndex, withApplied: true);
            bySet[costumeIndex] = draft;
        }
        return draft;
    }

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
        lock (_gate)
        {
            if (_selectedId != 0 && _host.Npcs.Entries.All(e => e.Id != _selectedId))
            {
                _selectedId = 0;
                _costumeIndex = 0;
                _appearanceIndex = 0;
            }
            else if (_selectedId != 0)
            {
                var npc = _host.Npcs.Entries.First(e => e.Id == _selectedId);
                var maxApp = Math.Max(npc.AllAppearances.Count - 1, 0);
                if (_appearanceIndex > maxApp) _appearanceIndex = maxApp;
            }
            _drafts.Clear();   // 表重读：草稿按新基线重建（已应用的那些格保留）
            _history.ClearAll();
        }
        SyncMannequin();
        Changed?.Invoke();
    }

    public void Dispose() => _host.Npcs.Loaded -= OnTableLoaded;
}

/// <summary>导出弹窗 NPC 列的一行：某个已修改 NPC 的某一套（<see cref="GenderCode"/> 是假人性别码 "F"/"M"/null，用于男女筛选）。</summary>
public sealed record NpcExportRow(uint NpcId, int CostumeIndex, string Name, string? GenderCode);
