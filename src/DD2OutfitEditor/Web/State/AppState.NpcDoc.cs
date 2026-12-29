using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// AppState 的 NpcDoc 切片（Phase 3A）：原 NpcPresetState 的全部会话数据（选中 NPC/外观/套、按 (NPC,套) 草稿、
/// 已应用改动、头发/体型脸部草稿与已应用、步历史、克隆来源、对照）与逻辑都归状态机。
/// 写操作仍经 NpcDoc 命令入口（NpcPresetState 薄视图转发），每次改动走 <see cref="PublishNpc"/> 一次提交
/// （AppChange.NpcDoc，若同步了假人则同一次提交带 Man）。
/// </summary>
public sealed partial class AppState
{
    private AppHost _npcHost = null!;
    private NpcEditStore _npcStore = null!;
    private BodyShapeState _npcBody = null!;
    private volatile bool _pendingNpcManChanged;

    private volatile string? _saveError;

    /// <summary>最近一次 npc-edits.json 落盘失败原因；null = 已落盘。</summary>
    public string? SaveError => _saveError;

    private uint _selectedId;       // 0 = 没选
    private int _costumeIndex;      // 0 起
    private int _appearanceIndex;   // 0 起（界面 `·p{N}` = N − 1）

    // 草稿：npcId → 套下标 → 五分类样式名（null = 不穿）。按 (NPC, 套) 各存一份，切 NPC / 切套都不丢。
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, string?>>> _drafts = new();

    // 已应用改动：npcId → 套下标 → 分类 → 样式名（null = 不穿）；只存与原表不同的格
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, string?>>> _applied = new();

    // 头发草稿（外观级）：npcId → 外观下标 → 发型网格名（null = 无发型）；有键 = 用户改过，缺键 = 基线
    private readonly Dictionary<uint, Dictionary<int, string?>> _hairDrafts = new();

    // 已应用的头发改动（同形）：有键 = 应用过（值可 null = 无发型）
    private readonly Dictionary<uint, Dictionary<int, string?>> _hairApplied = new();

    // 体型 / 脸部草稿（外观级）：npcId → 外观下标 → 滑块 key → UI 值（有键 = 用户改过；缺键 = 基线）
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, double>>> _npcBodyDrafts = new();

    // 已应用的体型 / 脸部改动（同形；只在和原表不同时保留）
    private readonly Dictionary<uint, Dictionary<int, Dictionary<string, double>>> _npcBodyApplied = new();

    // NPC编辑 模式的草稿步历史：按 (NPC, 套) 各存一份 undo / redo（纯内存，关软件即丢；模拟不记步）
    private readonly NpcDraftHistory _history = new();

    // 克隆区选中的来源（NPC id + 套下标，0 / -1 = 没选）：选中即预览来源套，没有预览开关
    private uint _cloneNpcId;
    private int _cloneCostume;
    // 体型克隆区选中的来源 NPC（0 = 没选）：选中即预览来源体型
    private uint _cloneBodyNpcId;

    // 「对照」按下状态：假人显示当前 NPC 的原表外观（原始七槽 + 原始发型）；只影响 3D
    private bool _compareOriginal;

    // 草稿版本号：每次 SyncMannequin（任何草稿 / 选择 / 套 / 来源变化都会走）自增；只读方（NPC 列表展开区）靠它知道要重算
    private int _draftRev;

    /// <summary>草稿版本（<see cref="SyncMannequin"/> 每跑一次 +1）：草稿槽值变了但 DraftIds 集合没变的场合靠它触发重算。</summary>
    public int DraftRevision { get { lock (_gate) return _draftRev; } }

    public uint SelectedId { get { lock (_gate) return _selectedId; } }

    /// <summary>当前选中的 NPC（没选 / 表里找不到回 null）。</summary>
    public NpcEntry? Selected
    {
        get
        {
            uint id;
            lock (_gate) id = _selectedId;
            return id == 0 ? null : _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == id);
        }
    }

    /// <summary>当前套装号（0 起；没选 / 没套时当 0）。</summary>
    public int CostumeIndex { get { lock (_gate) return _costumeIndex; } }

    /// <summary>当前选中的外观下标（0 起；界面 `·p{N}` = N − 1；没选时 0）。</summary>
    public int SelectedAppearance { get { lock (_gate) return _appearanceIndex; } }

    /// <summary>当前选中 NPC 外观的显示名（同 <see cref="NpcRow.DisplayName"/>：有真名用真名，没真名 `{代号}·p{N}`）；没选回 null。</summary>
    public string? SelectedDisplayName
    {
        get
        {
            lock (_gate)
            {
                if (_selectedId == 0) return null;
                var npc = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == _selectedId);
                if (npc == null || npc.AllAppearances.Count == 0) return null;
                var ai = Math.Clamp(_appearanceIndex, 0, npc.AllAppearances.Count - 1);
                return new NpcRow(npc, npc.AllAppearances[ai]).DisplayName;
            }
        }
    }

    /// <summary>当前草稿（七个分类的样式名；null = 不穿）。没选 NPC 时是空表。</summary>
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

    /// <summary>当前 NPC 当前外观的体型滑块 UI 值（草稿 → 已应用 → 原表外观；所有滑块键齐全；没选 NPC 回空表）。</summary>
    public IReadOnlyDictionary<string, double> NpcBodyUi
    {
        get
        {
            lock (_gate)
            {
                if (_selectedId == 0) return new Dictionary<string, double>(StringComparer.Ordinal);
                return BodyViewLocked(_selectedId, _appearanceIndex);
            }
        }
    }

    /// <summary>当前选中外观的头发（草稿 → 已应用 → 原表；null = 无发型；没选 NPC 回 null）。</summary>
    public string? Hair
    {
        get { lock (_gate) return _selectedId == 0 ? null : HairLocked(_selectedId, _appearanceIndex); }
    }

    /// <summary>
    /// 某 (NPC, 套) 的草稿槽（草稿 → 已应用 → 原表；**不建草稿条目**）。只读场合（NPC 列表展开区）用：
    /// 展开区列的就是当前草稿穿的，跟角色面板下拉同源，不再读原表旧件。
    /// </summary>
    public IReadOnlyDictionary<string, string?> DraftSlotsOf(uint npcId, int costumeIndex)
    {
        if (npcId == 0) return new Dictionary<string, string?>(StringComparer.Ordinal);
        lock (_gate)
        {
            if (_drafts.TryGetValue(npcId, out var bySet) && bySet.TryGetValue(costumeIndex, out var draft))
                return new Dictionary<string, string?>(draft, StringComparer.Ordinal);
            return Baseline(npcId, costumeIndex, withApplied: true);
        }
    }

    /// <summary>
    /// 丢弃克隆预览（套装来源 + 体型来源一起清；两个都没选时什么都不做）。
    /// 克隆页签「选中即预览」只在克隆页内有效：离开克隆页 / 切出 NPC编辑 / 换或取消 NPC 都调这个，
    /// 假人立刻还原成当前 NPC 的草稿外观。
    /// </summary>
    public void ClearClonePreview()
    {
        bool hadNpc, hadBody;
        lock (_gate)
        {
            hadNpc = _cloneNpcId != 0;
            hadBody = _cloneBodyNpcId != 0;
            _cloneNpcId = 0;
            _cloneCostume = 0;
            _cloneBodyNpcId = 0;
        }
        if (!hadNpc && !hadBody) return;
        if (hadBody) _npcBody.RequestPreviewRefresh();
        SyncMannequin();
        PublishNpc();
    }

    /// <summary>克隆区选的来源 NPC（0 = 没选）。</summary>
    public uint CloneNpcId { get { lock (_gate) return _cloneNpcId; } }

    /// <summary>克隆区选的来源套下标（0 起）。</summary>
    public int CloneCostumeIndex { get { lock (_gate) return _cloneCostume; } }

    /// <summary>选了来源 NPC（真假人预览跟着来源走）。</summary>
    public bool HasCloneSource
    {
        get
        {
            uint id;
            lock (_gate) id = _cloneNpcId;
            return id != 0 && _npcHost.Npcs.Entries.Any(e => e.Id == id);
        }
    }

    /// <summary>克隆区换了来源 NPC / 来源套：记下来并重新同步假人（只要选了来源，假人就直接预览来源外观）。</summary>
    public void SetCloneSource(uint npcId, int costumeIndex)
    {
        var entry = npcId == 0 ? null : _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
        lock (_gate)
        {
            _cloneNpcId = entry?.Id ?? 0;
            _cloneCostume = entry == null || entry.Costumes.Count == 0 ? 0 : Math.Clamp(costumeIndex, 0, entry.Costumes.Count - 1);
        }
        SyncMannequin();
        PublishNpc();
    }

    /// <summary>体型克隆区选的来源 NPC（0 = 没选）。</summary>
    public uint CloneBodyNpcId { get { lock (_gate) return _cloneBodyNpcId; } }

    /// <summary>体型克隆区选了来源 NPC（假人预览跟着来源体型走）。</summary>
    public bool HasBodyCloneSource
    {
        get
        {
            uint id;
            lock (_gate) id = _cloneBodyNpcId;
            return id != 0 && _npcHost.Npcs.Entries.Any(e => e.Id == id);
        }
    }

    /// <summary>体型克隆区换了来源 NPC：记下来并让 3D 预览推一帧（选中即预览，没有预览开关）。</summary>
    public void SetCloneBodySource(uint npcId)
    {
        var exists = npcId != 0 && _npcHost.Npcs.Entries.Any(e => e.Id == npcId);
        lock (_gate)
        {
            var next = exists ? npcId : 0;
            if (_cloneBodyNpcId == next) return;
            _cloneBodyNpcId = next;
        }
        _npcBody.RequestPreviewRefresh();
        PublishNpc();
    }

    /// <summary>体型克隆预览：来源 NPC 的体型 UI 值（草稿 → 已应用 → 原表；体型按角色一份，不分外观）；没选回 null。</summary>
    public IReadOnlyDictionary<string, double>? CloneBodySourceUi
    {
        get
        {
            lock (_gate)
            {
                if (_cloneBodyNpcId == 0 || _npcHost.Npcs.Entries.All(e => e.Id != _cloneBodyNpcId)) return null;
                return EffectiveBodyUiLocked(_cloneBodyNpcId);
            }
        }
    }

    /// <summary>
    /// 体型克隆的「应用」：把来源 NPC 的体型整份写进**当前 NPC 当前外观的体型草稿**（记一步、可撤销，不落盘；
    /// 顶部「保存」才进 npc-edits.json）。来源 = 当前 NPC / 没选 → false。
    /// </summary>
    public bool ApplyBodyClone(uint sourceNpcId)
    {
        if (sourceNpcId == 0) return false;
        Dictionary<string, double> sourceUi;
        lock (_gate)
        {
            if (_selectedId == 0 || _selectedId == sourceNpcId) return false;
            if (_npcHost.Npcs.Entries.All(e => e.Id != sourceNpcId)) return false;
            sourceUi = EffectiveBodyUiLocked(sourceNpcId);
            var before = BodyViewLocked(_selectedId, _appearanceIndex);
            if (BodyEqual(before, sourceUi)) return false;
            if (!_history.RecordBody(_selectedId, _costumeIndex, before, sourceUi)) return false;
            if (!_npcBodyDrafts.TryGetValue(_selectedId, out var byApp)) _npcBodyDrafts[_selectedId] = byApp = new();
            byApp[_appearanceIndex] = CopyBody(sourceUi);
        }
        _npcBody.ApplyNpcBodyDraft(_selectedId, _appearanceIndex, sourceUi);
        SyncMannequin();
        PublishNpc();
        return true;
    }

    /// <summary>某 NPC 的体型 UI 值（体型按角色一份：有草稿 / 已应用的那份外观优先，否则第 1 份外观）。调用方须持锁。</summary>
    private Dictionary<string, double> EffectiveBodyUiLocked(uint npcId)
    {
        var appIdx = 0;
        if (_npcBodyDrafts.TryGetValue(npcId, out var drafts) && drafts.Count > 0) appIdx = drafts.Keys.Min();
        else if (_npcBodyApplied.TryGetValue(npcId, out var applied) && applied.Count > 0) appIdx = applied.Keys.Min();
        return BodyViewLocked(npcId, appIdx);
    }

    /// <summary>
    /// 选中一个 NPC 的一份外观（0 / 表里没有 = 不选；外观下标夹到该 NPC 的外观数内）：**换 NPC** 时套号回第 1 套、
    /// 切到它自己的草稿（不丢别的 NPC 的暂存）；同一 NPC 换外观只改选中的那一行（套号 / 草稿不动）。假人同步。
    /// </summary>
    public void Select(uint npcId, int appearanceIndex = 0)
    {
        var npc = npcId == 0 ? null : _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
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
            _compareOriginal = false;   // 换 NPC / 换外观：对照弹起
            if (!sameNpc)
            {
                _costumeIndex = 0;
                _cloneNpcId = 0;        // 换 / 取消 NPC：克隆预览的来源作废（预览只属于原来那个 NPC 的编辑现场）
                _cloneCostume = 0;
                _cloneBodyNpcId = 0;
            }
            if (exists && !sameNpc) DraftLocked(npcId, 0);
        }
        SyncMannequin();
        PublishNpc();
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
        PublishNpc();
    }

    /// <summary>选当前外观的头发（外观级；空串 / null = 无发型）：写头发草稿、记一步步历史（挂当前 (NPC, 套) 的栈）、同步假人。</summary>
    public void SetHair(string? hairName)
    {
        var name = string.IsNullOrWhiteSpace(hairName) ? null : hairName!.Trim();
        lock (_gate)
        {
            if (_selectedId == 0) return;
            var before = HairLocked(_selectedId, _appearanceIndex);
            if (string.Equals(before, name, StringComparison.Ordinal)) return;
            if (!_hairDrafts.TryGetValue(_selectedId, out var byApp)) _hairDrafts[_selectedId] = byApp = new();
            byApp[_appearanceIndex] = name;
            _history.RecordHair(_selectedId, _costumeIndex, before, name);
        }
        SyncMannequin();
        PublishNpc();
    }

    /// <summary>改当前草稿里的一个槽（空串 / null = 不穿）。只认 <see cref="MannequinState.NpcPresetCategories"/> 里的七个分类。</summary>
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
        PublishNpc();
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

    /// <summary>
    /// 克隆（克隆那块的「套用」）：把来源 NPC 的第 <paramref name="sourceCostumeIndex"/> 套（0 起）五个槽
    /// 替换进当前 NPC 当前套的**草稿**（假人同步）。**不改已应用改动**——操作要进导出列表，还得再点角色面板的「应用」。
    /// </summary>
    public bool ApplyClone(uint sourceNpcId, int sourceCostumeIndex)
    {
        var target = Selected;
        if (target == null) return false;
        int targetIdx;
        lock (_gate) targetIdx = _costumeIndex;
        if (targetIdx < 0 || targetIdx >= target.Costumes.Count) return false;
        var source = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == sourceNpcId);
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
        PublishNpc();
        return true;
    }

    // ── 角色面板四按钮（只当前 NPC：应用 / 取消 / 恢复 / 对照） ──────────────────

    /// <summary>当前 NPC 有草稿改动（任一槽位草稿或头发草稿 ≠ 上次应用后）。</summary>
    public bool CurrentNpcHasDraft
    {
        get
        {
            lock (_gate) return _selectedId != 0 && HasDraftLocked(_selectedId);
        }
    }

    /// <summary>该 NPC 有没有未保存的草稿改动（槽位 / 头发 / 体型任一 ≠ 上次应用后）——左栏 NPC 行上的绿色「编辑中」徽标。</summary>
    public bool HasDraft(uint npcId)
    {
        lock (_gate) return HasDraftLocked(npcId);
    }

    /// <summary>
    /// 有未保存草稿的 NPC（左栏 NPC 列表「编辑中」徽标同一口径 = <see cref="HasDraft"/>）：
    /// 槽位 / 头发 / 体型任一草稿偏离已应用那份。左栏「编辑筛选 · 编辑中」吃它。
    /// </summary>
    public IReadOnlySet<uint> DraftIds
    {
        get
        {
            lock (_gate)
            {
                var ids = new HashSet<uint>();
                foreach (var id in _drafts.Keys) if (HasDraftLocked(id)) ids.Add(id);
                foreach (var id in _hairDrafts.Keys) if (HasDraftLocked(id)) ids.Add(id);
                foreach (var id in _npcBodyDrafts.Keys) if (HasDraftLocked(id)) ids.Add(id);
                return ids;
            }
        }
    }

    /// <summary>某 NPC 的草稿有没有偏离已应用那份。调用方须持锁。</summary>
    private bool HasDraftLocked(uint id)
    {
        if (id == 0) return false;
        if (_drafts.TryGetValue(id, out var bySet))
            foreach (var (idx, draft) in bySet)
            {
                var baseline = Baseline(id, idx, withApplied: true);
                foreach (var c in MannequinState.NpcPresetCategories)
                    if (!string.Equals(draft.GetValueOrDefault(c), baseline.GetValueOrDefault(c), StringComparison.Ordinal))
                        return true;
            }
        if (_hairDrafts.TryGetValue(id, out var byApp))
            foreach (var (app, value) in byApp)
                if (!string.Equals(value, HairBaselineLocked(id, app, withApplied: true), StringComparison.Ordinal))
                    return true;
        if (_npcBodyDrafts.TryGetValue(id, out var bodyByApp))
            foreach (var (app, draft) in bodyByApp)
                if (!BodyEqual(draft, BodyBaselineLocked(id, app, withApplied: true)))
                    return true;
        return false;
    }

    /// <summary>当前 NPC 有已应用改动（任一已应用的套或头发）。</summary>
    public bool CurrentNpcHasApplied
    {
        get
        {
            lock (_gate)
                return _selectedId != 0 && (_applied.ContainsKey(_selectedId) || _hairApplied.ContainsKey(_selectedId) || _npcBodyApplied.ContainsKey(_selectedId));
        }
    }

    /// <summary>「对照」按下状态：假人显示当前 NPC 的**原表**外观（原始七槽 + 原始发型），只影响 3D。</summary>
    public bool CompareOriginal
    {
        get { lock (_gate) return _compareOriginal; }
    }

    /// <summary>切换「对照原始外观」：按下时假人换原表外观，弹起回草稿；当前 NPC 没改动时点不动。</summary>
    public void ToggleCompareOriginal()
    {
        lock (_gate)
        {
            if (_selectedId == 0) return;
            if (!_compareOriginal && !CurrentNpcHasDraft && !CurrentNpcHasApplied) return;
            _compareOriginal = !_compareOriginal;
        }
        SyncMannequin();
        PublishNpc();
    }

    /// <summary>角色面板「应用」：只把**当前 NPC** 的各套草稿 + 该 NPC 的头发草稿提交进已应用；别的 NPC 草稿不动。清当前 NPC 的步历史。
    /// 落盘失败时**草稿 / 步历史保留**（内存已应用照旧，顶栏红点 + 重试保存），不报成功。</summary>
    public bool ApplyCurrentNpc()
    {
        bool changed, hadDraft;
        uint id;
        lock (_gate)
        {
            if (_selectedId == 0) return false;
            id = _selectedId;
            hadDraft = HasDraftLocked(id);
            changed = CommitDraftsLocked(id);
        }
        var saved = true;
        if (changed || (_saveError != null && hadDraft)) saved = SaveApplied();
        if (!saved)
        {
            SyncMannequin();
            PublishNpc();
            return false;
        }
        lock (_gate)
        {
            _drafts.Remove(id);
            _hairDrafts.Remove(id);
            _npcBodyDrafts.Remove(id);
            _history.ClearNpc(id);
        }
        SyncMannequin();
        if (changed) PublishNpc();
        return changed;
    }

    /// <summary>角色面板「取消」：当前 NPC 全部草稿（各套槽位 + 头发）回上次应用后、步历史清空、对照弹起；别的 NPC 不动。</summary>
    public void CancelCurrentNpc()
    {
        lock (_gate)
        {
            if (_selectedId == 0) return;
            var id = _selectedId;
            _drafts.Remove(id);
            _hairDrafts.Remove(id);
            _npcBodyDrafts.Remove(id);
            _history.ClearNpc(id);
            _compareOriginal = false;
        }
        NpcPresetView?.NotifyChangesCleared();   // 面板把体型显示重新载入（清掉草稿后 = 已应用 / 原值）
        SyncMannequin();
        PublishNpc();
    }

    /// <summary>角色面板「恢复」：删掉当前 NPC 的全部已应用改动（各套 + 头发）回原表、立即落盘、草稿与步历史一并清掉、对照弹起。</summary>
    public void RestoreCurrentNpc()
    {
        var removed = false;
        lock (_gate)
        {
            if (_selectedId == 0) return;
            var id = _selectedId;
            removed = _applied.Remove(id) | _hairApplied.Remove(id) | _npcBodyApplied.Remove(id);
            _drafts.Remove(id);
            _hairDrafts.Remove(id);
            _npcBodyDrafts.Remove(id);
            _history.ClearNpc(id);
            _compareOriginal = false;
        }
        if (removed) SaveApplied();
        NpcPresetView?.NotifyChangesCleared();
        SyncMannequin();
        PublishNpc();
    }

    /// <summary>
    /// 恢复指定 NPC（修改管理多选用）：删掉它的全部已应用改动（各套 + 头发 + 体型）回原表、草稿与步历史一并清掉、
    /// 立即落盘 <c>data/npc-edits.json</c>。它是当前选中的 NPC 时同时清「对照」并通知面板/假人。
    /// 返回是否真的删了东西（没改过 = false，不写盘）。
    /// </summary>
    public bool RestoreNpc(uint id)
    {
        if (id == 0) return false;
        var removed = false;
        var isSelected = false;
        lock (_gate)
        {
            isSelected = _selectedId == id;
            removed = _applied.Remove(id) | _hairApplied.Remove(id) | _npcBodyApplied.Remove(id);
            var hadDraft = _drafts.Remove(id) | _hairDrafts.Remove(id) | _npcBodyDrafts.Remove(id);
            _history.ClearNpc(id);
            if (isSelected) _compareOriginal = false;
            if (!removed && !hadDraft && !isSelected) return false;
        }
        if (removed) SaveApplied();
        if (isSelected)
        {
            NpcPresetView?.NotifyChangesCleared();
            SyncMannequin();
        }
        PublishNpc();
        return true;
    }

    /// <summary>
    /// 恢复全部 NPC（修改管理的「全部恢复」）：三张已应用表 + 全部草稿 + 步历史清空、立即落盘一次；
    /// 返回清掉的已改 NPC 个数（按 NPC 去重）。
    /// </summary>
    public int RestoreAll()
    {
        int count;
        lock (_gate)
        {
            var ids = new HashSet<uint>();
            foreach (var id in _applied.Keys) ids.Add(id);
            foreach (var id in _hairApplied.Keys) ids.Add(id);
            foreach (var id in _npcBodyApplied.Keys) ids.Add(id);
            count = ids.Count;

            _applied.Clear();
            _hairApplied.Clear();
            _npcBodyApplied.Clear();
            _drafts.Clear();
            _hairDrafts.Clear();
            _npcBodyDrafts.Clear();
            _history.ClearAll();
            _compareOriginal = false;
        }
        if (count > 0) SaveApplied();
        NpcPresetView?.NotifyChangesCleared();
        SyncMannequin();
        PublishNpc();
        return count;
    }

    /// <summary>重试落盘当前已应用改动（顶栏「重试保存」用）；返回是否成功（成功 / 失败都发 Changed 刷新顶栏）。</summary>
    public bool RetrySave()
    {
        var ok = SaveApplied();
        PublishNpc();
        return ok;
    }

    /// <summary>把点「应用」后的已应用集合写进 data/npc-edits.json（点应用 / 恢复时立即调用）。</summary>
    private bool SaveApplied()
    {
        NpcEditsPayload payload;
        lock (_gate) payload = BuildAppliedPayloadLocked();
        var ok = _npcStore.Save(payload);
        _saveError = ok ? null : (_npcStore.LastError ?? "save_failed");
        return ok;
    }

    /// <summary>把三张已应用表拷成一份落盘载荷（调用方须持锁）。</summary>
    private NpcEditsPayload BuildAppliedPayloadLocked()
    {
        var payload = new NpcEditsPayload();
        foreach (var (id, bySet) in _applied)
        {
            var copy = new Dictionary<int, Dictionary<string, string?>>();
            foreach (var (idx, over) in bySet) copy[idx] = new Dictionary<string, string?>(over, StringComparer.Ordinal);
            payload.Costumes[id] = copy;
        }
        foreach (var (id, byApp) in _hairApplied)
            payload.Hair[id] = new Dictionary<int, string?>(byApp);
        foreach (var (id, byApp) in _npcBodyApplied)
        {
            var copy = new Dictionary<int, Dictionary<string, double>>();
            foreach (var (app, map) in byApp) copy[app] = CopyBody(map);
            payload.Body[id] = copy;
        }
        return payload;
    }

    /// <summary>启动时把 data/npc-edits.json 里的已应用改动载回内存（重启后「已改」/ 导出候选 / 恢复都在）。</summary>
    private void LoadApplied()
    {
        var saved = _npcStore.Load();
        if (saved == null) return;
        lock (_gate)
        {
            foreach (var (id, bySet) in saved.Costumes)
            {
                if (id == 0 || bySet == null) continue;
                var kept = new Dictionary<int, Dictionary<string, string?>>();
                foreach (var (idx, over) in bySet)
                {
                    if (idx < 0 || over == null || over.Count == 0) continue;
                    kept[idx] = new Dictionary<string, string?>(over, StringComparer.Ordinal);
                }
                if (kept.Count > 0) _applied[id] = kept;
            }
            foreach (var (id, byApp) in saved.Hair)
            {
                if (id == 0 || byApp == null) continue;
                var kept = new Dictionary<int, string?>();
                foreach (var (app, hair) in byApp) if (app >= 0) kept[app] = hair;
                if (kept.Count > 0) _hairApplied[id] = kept;
            }
            foreach (var (id, byApp) in saved.Body)
            {
                if (id == 0 || byApp == null) continue;
                var kept = new Dictionary<int, Dictionary<string, double>>();
                foreach (var (app, map) in byApp)
                {
                    if (app < 0 || map == null || map.Count == 0) continue;
                    kept[app] = CopyBody(map);
                }
                if (kept.Count > 0) _npcBodyApplied[id] = kept;
            }
        }
        AppPaths.Log($"npc-edits.json loaded: {_applied.Count} npc costumes / {_hairApplied.Count} hair / {_npcBodyApplied.Count} body");
    }

    /// <summary>把某个 NPC 的草稿（各套槽位 + 头发）提交进已应用；返回是否真的有变化。调用方须持锁。</summary>
    private bool CommitDraftsLocked(uint id)
    {
        var changed = false;
        if (_drafts.TryGetValue(id, out var byDraft))
        {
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
        if (_hairDrafts.TryGetValue(id, out var hairByApp))
        {
            foreach (var app in hairByApp.Keys.ToArray())
            {
                var value = hairByApp[app];
                var original = HairBaselineLocked(id, app, withApplied: false);
                if (string.Equals(value, original, StringComparison.Ordinal))
                {
                    if (_hairApplied.TryGetValue(id, out var applied) && applied.Remove(app))
                    {
                        changed = true;
                        if (applied.Count == 0) _hairApplied.Remove(id);
                    }
                }
                else
                {
                    if (!_hairApplied.TryGetValue(id, out var applied)) _hairApplied[id] = applied = new();
                    if (!applied.TryGetValue(app, out var cur) || !string.Equals(cur, value, StringComparison.Ordinal))
                    {
                        applied[app] = value;
                        changed = true;
                    }
                }
            }
        }
        if (_npcBodyDrafts.TryGetValue(id, out var bodyByApp))
        {
            foreach (var app in bodyByApp.Keys.ToArray())
            {
                var draft = bodyByApp[app];
                var original = BodyBaselineLocked(id, app, withApplied: false);
                if (BodyEqual(draft, original))
                {
                    if (_npcBodyApplied.TryGetValue(id, out var applied) && applied.Remove(app))
                    {
                        changed = true;
                        if (applied.Count == 0) _npcBodyApplied.Remove(id);
                    }
                }
                else
                {
                    if (!_npcBodyApplied.TryGetValue(id, out var applied)) _npcBodyApplied[id] = applied = new();
                    if (!applied.TryGetValue(app, out var cur) || !BodyEqual(cur, draft))
                    {
                        applied[app] = CopyBody(draft);
                        changed = true;
                    }
                }
            }
        }
        return changed;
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

    /// <summary>体型 / 脸部滑块一步（只在 NPC编辑 模式、选了 NPC 时记；before / after = 当前外观的整份 UI 值）：
    /// 记进步历史，同时把 after 存成当前外观的体型草稿（应用 / 导出 / 按钮状态都看它）。</summary>
    public bool RecordBodyStep(IReadOnlyDictionary<string, double> before, IReadOnlyDictionary<string, double> after)
    {
        bool recorded;
        lock (_gate)
        {
            if (_selectedId == 0) return false;
            recorded = _history.RecordBody(_selectedId, _costumeIndex, before, after);
            if (!recorded) return false;
            if (!_npcBodyDrafts.TryGetValue(_selectedId, out var byApp)) _npcBodyDrafts[_selectedId] = byApp = new();
            byApp[_appearanceIndex] = CopyBody(after);
        }
        if (recorded) PublishNpc();   // 底栏步数 / 四按钮跟着变
        return recorded;
    }

    /// <summary>撤销 / 重做当前 (NPC, 套) 最近一步：槽位 / 头发快照写回草稿、体型快照直接写进 <see cref="BodyShapeState"/>（NPC 那套）+ 假人同步。</summary>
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
            if (restored.HairChanged)
            {
                if (!_hairDrafts.TryGetValue(_selectedId, out var byApp)) _hairDrafts[_selectedId] = byApp = new();
                byApp[_appearanceIndex] = restored.Hair;
            }
            if (restored.Body != null)
            {
                if (!_npcBodyDrafts.TryGetValue(_selectedId, out var bodyByApp)) _npcBodyDrafts[_selectedId] = bodyByApp = new();
                bodyByApp[_appearanceIndex] = CopyBody(restored.Body);
            }
            if (_compareOriginal && !CurrentNpcHasDraft && !CurrentNpcHasApplied) _compareOriginal = false;   // 改动没了自动弹起
        }
        var selectedId = _selectedId;
        var appearanceIndex = _appearanceIndex;
        if (restored.Body != null) _npcBody.ApplyNpcBodyDraft(selectedId, appearanceIndex, restored.Body);
        SyncMannequin();
        PublishNpc();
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
                foreach (var id in _hairApplied.Keys.Concat(_npcBodyApplied.Keys).Distinct())
                    if (!_applied.ContainsKey(id)) n++;   // 只有外观改动（头发 / 体型）的 NPC 也算 1
                return n;
            }
        }
    }

    /// <summary>这个 NPC 有任意一套已应用改动 / 已应用头发改动（左栏行上的「已改」徽标）。</summary>
    public bool IsEdited(uint npcId) { lock (_gate) return _applied.ContainsKey(npcId) || _hairApplied.ContainsKey(npcId) || _npcBodyApplied.ContainsKey(npcId); }

    /// <summary>已改的 NPC id 集合（左栏「已改」开关筛选用，喂 NpcFilter.Apply 的 editedIds）。</summary>
    public IReadOnlySet<uint> EditedIds { get { lock (_gate) return _applied.Keys.Concat(_hairApplied.Keys).Concat(_npcBodyApplied.Keys).ToHashSet(); } }

    /// <summary>导出弹窗 NPC 列的候选行（每个已应用改动的 (NPC, 套) 一行，按整表顺序 + 套号；只有头发改动（外观级）的 NPC 补一行 套1）。</summary>
    public IReadOnlyList<NpcExportRow> ExportRows()
    {
        lock (_gate)
        {
            if (_applied.Count == 0 && _hairApplied.Count == 0 && _npcBodyApplied.Count == 0) return [];
            var list = new List<NpcExportRow>();
            foreach (var entry in _npcHost.Npcs.Entries)
            {
                var gender = MannequinState.GenderCode(entry.Gender);
                if (_applied.TryGetValue(entry.Id, out var bySet) && bySet.Count > 0)
                {
                    foreach (var idx in bySet.Keys.OrderBy(k => k))
                        list.Add(new NpcExportRow(entry.Id, idx, entry.Name, gender, entry.AllAppearances.Count));
                }
                else if (_hairApplied.ContainsKey(entry.Id) || _npcBodyApplied.ContainsKey(entry.Id))
                {
                    list.Add(new NpcExportRow(entry.Id, 0, entry.Name, gender, entry.AllAppearances.Count));
                }
            }
            return list;
        }
    }

    /// <summary>把导出弹窗里勾选的 (NPC, 套) 行走翻成 <see cref="NpcPresetEdit.Apply"/> 吃的改动表（套号 1 起；带该 NPC 的已应用头发改动）。</summary>
    public IReadOnlyList<NpcEdit> EditsFor(IEnumerable<NpcExportRow> picks)
    {
        var list = new List<NpcEdit>();
        lock (_gate)
        {
            foreach (var pick in picks.Distinct())
            {
                IReadOnlyDictionary<string, string?>? over = null;
                if (_applied.TryGetValue(pick.NpcId, out var bySet) && bySet.TryGetValue(pick.CostumeIndex, out var found) && found.Count > 0)
                    over = found;
                List<NpcHairEdit>? hairs = null;
                if (_hairApplied.TryGetValue(pick.NpcId, out var byApp) && byApp.Count > 0)
                {
                    hairs = new List<NpcHairEdit>();
                    foreach (var app in byApp.Keys.OrderBy(k => k)) hairs.Add(new NpcHairEdit(app, byApp[app]));
                }
                List<NpcAppearanceEdit>? appEdits = null;
                if (_npcBodyApplied.TryGetValue(pick.NpcId, out var bodyByApp) && bodyByApp.Count > 0)
                {
                    var npc = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == pick.NpcId);
                    if (npc != null)
                    {
                        appEdits = new List<NpcAppearanceEdit>();
                        foreach (var app in bodyByApp.Keys.OrderBy(k => k))
                        {
                            if (app < 0 || app >= npc.AllAppearances.Count) continue;
                            var appData = npc.AllAppearances[app];
                            var gender = MannequinState.GenderCode(appData.Gender);
                            if (gender == null) continue;
                            var baseUi = NpcBodyValues.ToUi(appData, gender, BodySliderCatalog.Sliders);
                            var curUi = bodyByApp[app];
                            var bodyVals = new Dictionary<uint, int>();
                            var faceVals = new Dictionary<uint, int>();
                            foreach (var s in BodySliderCatalog.Sliders)
                            {
                                if (s.Hash == 0) continue;
                                var baseV = baseUi.TryGetValue(s.Key, out var bv) ? bv : s.Neutral;
                                var curV = curUi.TryGetValue(s.Key, out var cv) ? cv : s.Neutral;
                                if (Math.Abs(curV - baseV) <= 1e-6) continue;
                                var internalVal = (int)Math.Round(BodySliderMath.UiToInternal(s, gender, curV));
                                if (s.Hash == BodySliderCatalog.FacePositionHash) faceVals[s.Hash] = internalVal;
                                else bodyVals[s.Hash] = internalVal;
                            }
                            if (bodyVals.Count > 0)
                                appEdits.Add(new NpcAppearanceEdit(app, NpcTable.BodyEditField, bodyVals.Select(kv => new NpcValueEdit(kv.Key, kv.Value)).ToList()));
                            if (faceVals.Count > 0)
                                appEdits.Add(new NpcAppearanceEdit(app, NpcTable.FaceEditField, faceVals.Select(kv => new NpcValueEdit(kv.Key, kv.Value)).ToList()));
                        }
                        if (appEdits.Count == 0) appEdits = null;
                    }
                }
                if (over == null && hairs == null && appEdits == null) continue;
                list.Add(new NpcEdit(
                    pick.NpcId, pick.CostumeIndex + 1,
                    over?.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal) ?? new Dictionary<string, string?>(),
                    hairs, appEdits));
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
        var npc = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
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

    /// <summary>某 NPC 某外观的体型 UI 值：草稿 → 已应用 → 原表外观（所有滑块键齐全）。调用方须持锁。</summary>
    private Dictionary<string, double> BodyViewLocked(uint npcId, int appearanceIndex)
    {
        if (_npcBodyDrafts.TryGetValue(npcId, out var byApp) && byApp.TryGetValue(appearanceIndex, out var draft))
            return CopyBody(draft);
        return BodyBaselineLocked(npcId, appearanceIndex, withApplied: true);
    }

    /// <summary>体型基线：withApplied 为真 = 原表 + 已应用；假 = 原表外观。调用方须持锁。</summary>
    private Dictionary<string, double> BodyBaselineLocked(uint npcId, int appearanceIndex, bool withApplied)
    {
        if (withApplied && _npcBodyApplied.TryGetValue(npcId, out var byApp) && byApp.TryGetValue(appearanceIndex, out var applied))
            return CopyBody(applied);
        var npc = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
        return BodyUiOf(npc, appearanceIndex);
    }

    /// <summary>某 NPC 某外观的原表体型 UI 值（缺键 = neutral）。</summary>
    private static Dictionary<string, double> BodyUiOf(NpcEntry? npc, int appearanceIndex)
    {
        if (npc != null && appearanceIndex >= 0 && appearanceIndex < npc.AllAppearances.Count)
        {
            var app = npc.AllAppearances[appearanceIndex];
            var gender = MannequinState.GenderCode(app.Gender);
            if (gender != null) return NpcBodyValues.ToUi(app, gender, BodySliderCatalog.Sliders);
        }
        var all = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in BodySliderCatalog.Sliders) all[s.Key] = s.Neutral;
        return all;
    }

    /// <summary>整份 UI 值拷贝（补齐所有滑块键，缺的填 neutral）。</summary>
    private static Dictionary<string, double> CopyBody(IReadOnlyDictionary<string, double> src)
    {
        var copy = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in BodySliderCatalog.Sliders)
            copy[s.Key] = src.TryGetValue(s.Key, out var v) ? v : s.Neutral;
        return copy;
    }

    /// <summary>两份体型 UI 值是否等价（逐滑块，容差 1e-6）。</summary>
    private static bool BodyEqual(IReadOnlyDictionary<string, double> a, IReadOnlyDictionary<string, double> b)
    {
        foreach (var s in BodySliderCatalog.Sliders)
        {
            var av = a.TryGetValue(s.Key, out var v1) ? v1 : s.Neutral;
            var bv = b.TryGetValue(s.Key, out var v2) ? v2 : s.Neutral;
            if (Math.Abs(av - bv) > 1e-6) return false;
        }
        return true;
    }

    /// <summary>某 NPC 某外观的头发值：草稿有键看草稿，否则看已应用，否则看原表外观的 `_HairStyle`。调用方须持锁。</summary>
    private string? HairLocked(uint npcId, int appearanceIndex)
    {
        if (_hairDrafts.TryGetValue(npcId, out var byDraft) && byDraft.TryGetValue(appearanceIndex, out var draft)) return draft;
        return HairBaselineLocked(npcId, appearanceIndex, withApplied: true);
    }

    /// <summary>头发基线：withApplied 为真 = 原表 + 已应用；假 = 原表（外观自己的发型网格名，没配 = null）。调用方须持锁。</summary>
    private string? HairBaselineLocked(uint npcId, int appearanceIndex, bool withApplied)
    {
        if (withApplied && _hairApplied.TryGetValue(npcId, out var byApp) && byApp.TryGetValue(appearanceIndex, out var applied))
            return applied;
        var npc = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == npcId);
        if (npc == null) return null;
        var apps = npc.AllAppearances;
        if (appearanceIndex < 0 || appearanceIndex >= apps.Count) return null;
        return apps[appearanceIndex].Hair;
    }

    /// <summary>把假人七槽（+ 性别 + 草稿发型）同步成当前草稿；选了克隆来源时改穿来源 NPC 的外观（选中即预览）；
    /// 「对照」按下时改成该 NPC 的原表外观（原始七槽 + 原始发型）。</summary>
    private void SyncMannequin()
    {
        var npc = Selected;
        if (npc == null)
        {
            // 没选 NPC：清掉 NPC 预览（上一个 NPC 的七槽 + 发型），别挂在假人身上
            ClearNpcPreviewFromNpcDoc();
            return;
        }
        uint srcId; int srcIdx; string? draftHair; Dictionary<string, string?> slots;
        lock (_gate)
        {
            srcId = _cloneNpcId; srcIdx = _cloneCostume;
            var compare = _compareOriginal && _selectedId != 0;
            draftHair = compare
                ? HairBaselineLocked(_selectedId, _appearanceIndex, withApplied: false)
                : HairLocked(_selectedId, _appearanceIndex);
            slots = compare
                ? Baseline(_selectedId, _costumeIndex, withApplied: false)
                : new Dictionary<string, string?>(DraftLocked(_selectedId, _costumeIndex), StringComparer.Ordinal);
            _draftRev++;
        }
        if (srcId != 0)
        {
            var source = _npcHost.Npcs.Entries.FirstOrDefault(e => e.Id == srcId);
            if (source != null && TryResolveCostume(source, srcIdx, out var sourceMap))
            {
                ApplyNpcPresetFromNpcDoc(MannequinState.GenderCode(source.Gender), source.Hair, sourceMap);
                return;
            }
        }
        ApplyNpcPresetFromNpcDoc(MannequinState.GenderCode(npc.Gender), draftHair, slots);
    }

    private void OnTableLoaded()
    {
        bool bodyPreviewReset;
        lock (_gate)
        {
            var selectedGone = _selectedId != 0 && _npcHost.Npcs.Entries.All(e => e.Id != _selectedId);
            if (selectedGone)
            {
                _selectedId = 0;
                _costumeIndex = 0;
                _appearanceIndex = 0;
            }
            else if (_selectedId != 0)
            {
                var npc = _npcHost.Npcs.Entries.First(e => e.Id == _selectedId);
                var maxApp = Math.Max(npc.AllAppearances.Count - 1, 0);
                if (_appearanceIndex > maxApp) _appearanceIndex = maxApp;
            }
            // 表重载：选中被移除 / 来源 NPC 已不在新表 → 克隆来源（套装 + 体型）一并作废，不留上一个 NPC 的来源
            var hadBodySource = _cloneBodyNpcId != 0;
            if (_selectedId == 0 ||
                (_cloneNpcId != 0 && _npcHost.Npcs.Entries.All(e => e.Id != _cloneNpcId)))
            {
                _cloneNpcId = 0;
                _cloneCostume = 0;
            }
            if (_selectedId == 0 ||
                (_cloneBodyNpcId != 0 && _npcHost.Npcs.Entries.All(e => e.Id != _cloneBodyNpcId)))
                _cloneBodyNpcId = 0;
            bodyPreviewReset = hadBodySource && _cloneBodyNpcId == 0;
            _drafts.Clear();   // 表重读：草稿按新基线重建（已应用的那些格保留）
            _hairDrafts.Clear();
            _npcBodyDrafts.Clear();
            _history.ClearAll();
            _compareOriginal = false;
        }
        // 表换了：体型滑块的同 (npcId, appearance) 缓存要失效（重读当前 NPC 身形 / 空选清掉 NPC 体型）
        NpcPresetView?.NotifyChangesCleared();
        if (bodyPreviewReset) _npcBody.RequestPreviewRefresh();
        SyncMannequin();
        PublishNpc();
    }
    /// <summary>NpcDoc 命令收尾：一次提交 NpcDoc（同步过假人时带 Man 并由 Commit 通知假人视图）。</summary>
    private void PublishNpc()
    {
        Commit(AppChange.NpcDoc, "NpcDoc");
    }

    private bool ApplyNpcPresetFromNpcDoc(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        var changed = ApplyNpcPresetNoCommit(gender, hair, slots);
        if (changed) _pendingNpcManChanged = true;
        return changed;
    }

    private void ClearNpcPreviewFromNpcDoc()
    {
        if (ClearNpcPreviewNoCommit()) _pendingNpcManChanged = true;
    }

    /// <summary>切面板模式时由 AppState 在提交前调用（对齐原 NpcPresetState 订阅 modes.Changed 的行为）。</summary>
    private void ApplyNpcPanelModeChangeNoPublish()
    {
        if (_npcHost == null) return;
        if (PanelMode != CharacterPanelMode.NpcEdit)
        {
            ClearClonePreviewNoPublish();
            return;
        }
        SyncMannequin();
    }

    private void ClearClonePreviewNoPublish()
    {
        bool hadNpc, hadBody;
        lock (_gate)
        {
            hadNpc = _cloneNpcId != 0;
            hadBody = _cloneBodyNpcId != 0;
            _cloneNpcId = 0;
            _cloneCostume = 0;
            _cloneBodyNpcId = 0;
        }
        if (!hadNpc && !hadBody) return;
        if (hadBody) _npcBody.RequestPreviewRefresh();
        SyncMannequin();
    }

    private void DisposeNpcDoc()
    {
        if (_npcHost != null) _npcHost.Npcs.Loaded -= OnTableLoaded;
    }

    private bool NpcDocReady => _npcHost != null;

    public NpcDocSnapshot NpcDoc => BuildNpcDocSnapshot();

    private NpcDocSnapshot BuildNpcDocSnapshot()
    {
        lock (_gate)
        {
            return new NpcDocSnapshot(_selectedId, _appearanceIndex, _costumeIndex, _draftRev,
                _compareOriginal, CurrentNpcHasDraft, CurrentNpcHasApplied, StepCount, _saveError);
        }
    }
}
