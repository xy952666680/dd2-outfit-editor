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
/// 假人显隐仍归 MannequinState（Snapshot 里聚合出来）；当前选中行 / 部位仍读 WorkspaceState（Phase 2 再迁）。
/// </summary>
public sealed class EditorContext : IDisposable
{
    private readonly AppState _app;
    private readonly MannequinState _mannequin;
    private bool _disposed;

    public EditorContext(AppState app, MannequinState mannequin)
    {
        _app = app;
        _mannequin = mannequin;
        _app.Changed += OnAppChanged;
    }

    public event Action? Changed;

    private void OnAppChanged(AppChange _) => Changed?.Invoke();

    // ── 快照 / 读数 ──────────────────────────────────────
    public EditorSnapshot Snapshot
    {
        get
        {
            var s = _app.Snapshot;
            return new EditorSnapshot(
                s.LeftList, s.Center, s.ActiveEdit, _mannequin.Visible, s.PanelMode,
                s.StyleRow, s.MeshTarget, s.Part, s.BatchActive);
        }
    }

    public LeftListKind LeftList => _app.LeftList;
    public CenterPage Center => _app.Center;
    public EditLayer ActiveEdit => _app.ActiveEdit;
    public bool MannequinVisible => _mannequin.Visible;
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

    /// <summary>开/关假人（显示矩阵的另一半输入）：值在 MannequinState，切完让上下文再广播一次。</summary>
    public void ToggleMannequin()
    {
        _mannequin.ToggleVisible();
        _app.NotifyVisibleChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _app.Changed -= OnAppChanged;
    }
}
