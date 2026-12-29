using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 的 NpcDoc 切片（内部）：基线解析 / 草稿与已应用计算 / 落盘读写 / 假人同步 / 表载入与克隆预览清理。公开 API 在 AppState.NpcDoc.cs。</summary>
public sealed partial class AppState
{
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
        if (bodyPreviewReset) RequestPreviewRefreshFromNpcDoc();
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
        if (hadBody) RequestPreviewRefreshFromNpcDoc();
        SyncMannequin();
    }

    private void DisposeNpcDoc()
    {
        if (_npcHost != null) _npcHost.DataChanged -= OnTableLoaded;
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
