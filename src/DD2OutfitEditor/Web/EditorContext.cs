using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>活动编辑层（按优先级从高到低）：网格编辑 &gt; 样式编辑 &gt; NPC编辑 &gt; 模拟；批量单独一档。</summary>
public enum EditLayer { None, MeshEdit, StyleEdit, NpcEdit, Simulate, Batch }

/// <summary>中栏当前画哪一页。</summary>
public enum CenterPage { None, StyleEditor, MeshEditor, BatchPanel }

/// <summary>
/// 网格修改页的绑定目标：一张网格 + 它所在的部位（小写 key，如 am）、主 / 子件、性别、所属样式（样式只给 3D 预览找装备行）。
/// 从网格列表（左栏「网格列表」）点进来的没有主 / 子件和样式语境：`Sub = null` / `Style = null`
/// （「应用」不补掩码位；部位从网格名解析，部位段可为空串）。
/// </summary>
public sealed record MeshEditTarget(string Mesh, string Part, bool? Sub, string? Gender, string? Style);

/// <summary>状态检查器的只读快照：界面「现在在哪页 / 谁活动 / 假人开没开」，3D 分发与高亮优先级全查它。</summary>
public sealed record EditorSnapshot(
    LeftListKind LeftList,
    CenterPage Center,
    EditLayer ActiveEdit,
    bool MannequinVisible,
    CharacterPanelMode PanelMode,
    StyleRow? StyleRow,
    MeshEditTarget? MeshTarget,
    string? Part,
    bool BatchActive);

/// <summary>
/// 界面状态机的对外门面（状态与提交全在 <see cref="AppState"/>）：组件继续注入 EditorContext，
/// 读 <see cref="Snapshot"/>、订单一 <see cref="Changed"/>、调意图方法，内部全部转发给 AppState。
/// 假人显隐 / 穿戴已在 AppState 的假人切片（Phase 2A）；当前选中行 / 部位仍读 WorkspaceState（Phase 2B 再迁）。
/// </summary>
public sealed class EditorContext : IDisposable
{
    private readonly AppState _app;
    private bool _disposed;

    public EditorContext(AppState app)
    {
        _app = app;
        _app.Changed += OnAppChanged;
    }

    public event Action? Changed;
    /// <summary>带切片位的同一广播（换场景类型的订阅方用：ViewerPanel 忽略纯 Ui 提交）。</summary>
    public event Action<AppChange>? AppChanged;
    public AppChange LastChange { get; private set; }

    private void OnAppChanged(AppChange change)
    {
        LastChange = change;
        Changed?.Invoke();
        AppChanged?.Invoke(change);
    }

    // ── 快照 / 读数 ──────────────────────────────────────
    public EditorSnapshot Snapshot
    {
        get
        {
            var s = _app.Snapshot;
            return new EditorSnapshot(
                s.LeftList, s.Center, s.ActiveEdit, s.Mannequin.Visible, s.PanelMode,
                s.StyleRow, s.MeshTarget, s.Part, s.BatchActive);
        }
    }

    public LeftListKind LeftList => _app.LeftList;
    public CenterPage Center => _app.Center;
    public EditLayer ActiveEdit => _app.ActiveEdit;
    public bool MannequinVisible => _app.Mannequin.Visible;
    public CharacterPanelMode PanelMode => _app.PanelMode;
    public StyleRow? StyleRow => _app.Snapshot.StyleRow;
    public MeshEditTarget? MeshTarget => _app.MeshTarget;
    public string? Part => _app.Snapshot.Part;
    public bool BatchActive => _app.BatchActive;
    public bool IsMeshEditor => _app.IsMeshEditor;
    public bool IsStyleEditor => _app.IsStyleEditor;
    public bool IsNpcEquipOpen => _app.IsNpcEquipOpen;
    public StyleRow? NpcEquipTarget => _app.NpcEquipTarget;
    public bool IsNpcEquip(StyleRow row) => _app.IsNpcEquip(row);
    public StyleDocSnapshot StyleDoc => _app.StyleDoc;

    // ── Ui 切片（左栏三张列表查询 / 角色面板页签 / 字段面板筛选）────────────────
    public UiSnapshot Ui => _app.Ui;
    public void SetStyleListQuery(StyleListQuery query) => _app.SetStyleListQuery(query);
    public void SetMeshListQuery(MeshListQuery query) => _app.SetMeshListQuery(query);
    public void SetNpcListQuery(NpcListQuery query) => _app.SetNpcListQuery(query);
    public void SetMannequinTab(string tab) => _app.SetMannequinTab(tab);
    public void SetMannequinBodyTab(string tab) => _app.SetMannequinBodyTab(tab);
    public void SetMannequinBodyPreset(string? name) => _app.SetMannequinBodyPreset(name);
    public void SetFieldFilter(FieldFilterQuery query, bool sub) => _app.SetFieldFilter(query, sub);
    public void ResetFieldFilters() => _app.ResetFieldFilters();
    public void SetAnimSet(string set) => _app.SetAnimSet(set);
    public void SetAnimMotion(int index) => _app.SetAnimMotion(index);
    public void SetAnimRunning(bool running) => _app.SetAnimRunning(running);
    public void SetAnimLoading(bool loading) => _app.SetAnimLoading(loading);
    public void OpenDialog(DialogKind kind) => _app.OpenDialog(kind);
    public void CloseDialog() => _app.CloseDialog();

    // ── 意图（全部转发 AppState；只有假人显隐在这里配合 MannequinState）──
    public void SwitchLeftList(LeftListKind kind) => _app.SwitchLeftList(kind);
    public void OpenStyleEdit(StyleRow? row) => _app.OpenStyleEdit(row);
    public void OpenNpcEquip(StyleRow row) => _app.OpenNpcEquip(row);
    public void OpenNpcEquipFor(StyleRow row) => _app.OpenNpcEquipFor(row);
    public void CloseNpcEquip() => _app.CloseNpcEquip();
    public void CloseNpcEquipAndClear() => _app.CloseNpcEquipAndClear();
    public void OpenMeshEdit(MeshEditTarget target) => _app.OpenMeshEdit(target);
    public void EndBatch() => _app.EndBatch();
    public void SetBatchActive(bool active) => _app.SetBatchActive(active);
    public void EditFromMannequin(StyleRow row) => _app.EditFromMannequin(row);
    public void SetPanelMode(CharacterPanelMode mode) => _app.SetPanelMode(mode);
    /// <summary>角色面板「动作」按钮：进 / 出动作页的开关（已在动作页再点一次回模拟 / NPC编辑）。</summary>
    public void ToggleActionPanel() => _app.ToggleActionPanel();

    /// <summary>开/关假人（显示矩阵的另一半输入）：状态在 AppState 假人切片，一次提交广播。</summary>
    public void ToggleMannequin() => _app.ToggleMannequin();

    // ── StyleDoc 命令（Phase 2B）：静默调 WorkspaceState，由 AppState 一次提交广播 ──
    public void SelectStyleRow(StyleRow row) => _app.SelectStyleRow(row);
    public void OpenStyleRow(StyleRow row) => _app.OpenStyleRow(row);
    public void ClearStyleSelection() => _app.ClearStyleSelection();
    public void SelectPart(string part) => _app.SelectStylePart(part);
    public void ToggleOriginal() => _app.ToggleStyleOriginal();
    public void UndoDraft() => _app.UndoStyleDraft();
    public void RedoDraft() => _app.RedoStyleDraft();
    public void CommitDraft() => _app.CommitStyleDraft();
    public void CancelDraft() => _app.CancelStyleDraft();
    public IReadOnlyList<StyleRow> DraftStyleRows() => _app.DraftStyleRows();
    public IReadOnlyList<string> DraftStyleKeys() => _app.DraftStyleKeys();
    public int CommitStyleDraftRows(IEnumerable<string> keys) => _app.CommitStyleDraftRows(keys);
    public int CancelStyleDraftRows(IEnumerable<string> keys) => _app.CancelStyleDraftRows(keys);
    public void ResetSelected() => _app.ResetStyleSelected();
    public void ResetRows(IEnumerable<StyleRow> rows) => _app.ResetStyleRows(rows);
    public void ResetAll() => _app.ResetStyleAll();
    public bool SetSlot(string part, int slot, string? value) => _app.SetStyleSlot(part, slot, value);
    public bool SetMask(bool sub, ulong value) => _app.SetStyleMask(sub, value);
    public void SetMaskBits(IEnumerable<int> gids, bool on, bool sub) => _app.SetStyleMaskBits(gids, on, sub);
    public void ToggleMaskBit(int gid, bool on, bool sub) => _app.ToggleStyleMaskBit(gid, on, sub);
    public void ResetMask(bool sub) => _app.ResetStyleMask(sub);
    public void UnhidePart() => _app.UnhideStylePart();
    public void HideWholePart() => _app.HideStylePart();
    public bool SetExtra(string key, string? value) => _app.SetStyleExtra(key, value);
    public bool SetExtraMask(string key, ulong value) => _app.SetStyleExtraMask(key, value);
    public bool SetExtraEnum(string key, int value) => _app.SetStyleExtraEnum(key, value);
    public bool SetExtraBitHidden(ExtraField field, int gid, bool hidden) => _app.SetStyleExtraBitHidden(field, gid, hidden);
    public bool SetExtraMaskBits(ExtraField field, IEnumerable<int> gids, bool hidden) => _app.SetStyleExtraMaskBits(field, gids, hidden);
    public bool ResetExtra(string key) => _app.ResetStyleExtra(key);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _app.Changed -= OnAppChanged;
    }
}
