using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 「NPC 套装」页会话态的**薄视图**（Phase 3A）：全部数据与逻辑已在 <see cref="AppState"/> 的 NpcDoc 切片
/// （AppState.NpcDoc.cs：草稿 / 已应用 / 头发 / 体型脸部 / 步历史 / 克隆 / 对照 / 落盘）。
/// 这里只转发公开 API；<see cref="Changed"/> 由 AppState 一次提交统一通知，<see cref="NpcChangesCleared"/> 由 NpcDoc 转发。
/// </summary>
public sealed class NpcPresetState : IDisposable
{
    private readonly AppState _app;
    private bool _disposed;

    public NpcPresetState(AppState app)
    {
        _app = app;
        _app.NpcPresetView = this;
    }

    public event Action? Changed;

    /// <summary>当前 NPC 的草稿被整体清掉（角色面板 取消 / 恢复）时发出：面板把体型草稿也清回该 NPC 原值。</summary>
    public event Action? NpcChangesCleared;

    internal void NotifyChanged() => Changed?.Invoke();

    internal void NotifyChangesCleared() => NpcChangesCleared?.Invoke();

    public string? SaveError => _app.SaveError;
    public int DraftRevision => _app.DraftRevision;
    public uint SelectedId => _app.SelectedId;
    public NpcEntry? Selected => _app.Selected;
    public int CostumeIndex => _app.CostumeIndex;
    public int SelectedAppearance => _app.SelectedAppearance;
    public string? SelectedDisplayName => _app.SelectedDisplayName;
    public IReadOnlyDictionary<string, string?> Slots => _app.Slots;
    public IReadOnlyDictionary<string, double> NpcBodyUi => _app.NpcBodyUi;
    public string? Hair => _app.Hair;
    public IReadOnlyDictionary<string, string?> DraftSlotsOf(uint npcId, int costumeIndex) => _app.DraftSlotsOf(npcId, costumeIndex);
    public IReadOnlyDictionary<string, NpcSlotState> SlotStates(uint npcId, int costumeIndex) => _app.SlotStates(npcId, costumeIndex);

    public void ClearClonePreview() => _app.ClearClonePreview();
    public uint CloneNpcId => _app.CloneNpcId;
    public int CloneCostumeIndex => _app.CloneCostumeIndex;
    public bool HasCloneSource => _app.HasCloneSource;
    public void SetCloneSource(uint npcId, int costumeIndex) => _app.SetCloneSource(npcId, costumeIndex);
    public uint CloneBodyNpcId => _app.CloneBodyNpcId;
    public string CloneBodyPreset => _app.CloneBodyPreset;
    public bool HasBodyCloneSource => _app.HasBodyCloneSource;
    public void SetCloneBodySource(uint npcId) => _app.SetCloneBodySource(npcId);
    public void SetCloneBodyPreset(string? name) => _app.SetCloneBodyPreset(name);
    public IReadOnlyDictionary<string, double>? CloneBodySourceUi => _app.CloneBodySourceUi;
    public bool ApplyBodyClonePreset(string? name) => _app.ApplyBodyClonePreset(name);
    public bool ApplyBodyClone(uint sourceNpcId) => _app.ApplyBodyClone(sourceNpcId);

    public void Select(uint npcId, int appearanceIndex = 0) => _app.Select(npcId, appearanceIndex);
    public void SelectCostume(int index) => _app.SelectCostume(index);
    public void SetHair(string? hairName) => _app.SetHair(hairName);
    public void SetSlot(string category, string? styleName) => _app.SetSlot(category, styleName);
    public void SetSlotAt(int costumeIndex, string category, string? styleName) => _app.SetSlotAt(costumeIndex, category, styleName);
    public IReadOnlyList<StyleRow> Candidates(string category) => _app.Candidates(category);
    public bool ApplyClone(uint sourceNpcId, int sourceCostumeIndex) => _app.ApplyClone(sourceNpcId, sourceCostumeIndex);

    public bool CurrentNpcHasDraft => _app.CurrentNpcHasDraft;
    public bool HasDraft(uint npcId) => _app.HasDraft(npcId);
    public IReadOnlySet<uint> DraftIds => _app.DraftIds;
    public bool CurrentNpcHasApplied => _app.CurrentNpcHasApplied;
    public bool CompareOriginal => _app.CompareOriginal;
    public void ToggleCompareOriginal() => _app.ToggleCompareOriginal();
    public bool ApplyCurrentNpc() => _app.ApplyCurrentNpc();
    public void CancelCurrentNpc() => _app.CancelCurrentNpc();
    public void RestoreCurrentNpc() => _app.RestoreCurrentNpc();
    public bool ApplyNpc(uint id) => _app.ApplyNpc(id);
    public bool CancelNpc(uint id) => _app.CancelNpc(id);
    public bool RestoreNpc(uint id) => _app.RestoreNpc(id);
    public bool RestoreNpcLeaves(uint id, IEnumerable<NpcLeafRef> leaves) => _app.RestoreNpcLeaves(id, leaves);
    public bool ApplyNpcDraftLeaves(uint id, IEnumerable<NpcLeafRef> leaves) => _app.ApplyNpcDraftLeaves(id, leaves);
    public bool CancelNpcDraftLeaves(uint id, IEnumerable<NpcLeafRef> leaves) => _app.CancelNpcDraftLeaves(id, leaves);
    public int RestoreAll() => _app.RestoreAll();
    public bool RetrySave() => _app.RetrySave();

    public int StepCount => _app.StepCount;
    public bool CanUndo => _app.CanUndo;
    public bool CanRedo => _app.CanRedo;
    public bool Undo() => _app.Undo();
    public bool Redo() => _app.Redo();
    public bool RecordBodyStep(IReadOnlyDictionary<string, double> before, IReadOnlyDictionary<string, double> after) =>
        _app.RecordBodyStep(before, after);

    public int EditedCount => _app.EditedCount;
    public bool IsEdited(uint npcId) => _app.IsEdited(npcId);
    public IReadOnlySet<uint> EditedIds => _app.EditedIds;
    public IReadOnlyList<NpcEditGroup> AppliedEditGroups() => _app.AppliedEditGroups();
    public IReadOnlyList<NpcEditGroup> DraftEditGroups() => _app.DraftEditGroups();
    public IReadOnlyList<NpcEdit> EditsFor(IEnumerable<NpcLeafRef> picks) => _app.EditsFor(picks);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(_app.NpcPresetView, this)) _app.NpcPresetView = null;
    }
}
