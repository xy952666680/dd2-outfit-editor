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
/// 界面上下文的**唯一状态机**（替代旧的 EditorModeState / NpcEquipEditState / MeshEditBinding 三颗）：
/// 谁中栏开着什么页、网格绑定了哪张、NPC 列表里改的是哪件装备、批量是否激活。
/// <para>
/// 对外只有三样：<see cref="Snapshot"/>（只读）、单一 <see cref="Changed"/>、意图方法
/// （<see cref="SwitchLeftList"/> / <see cref="OpenStyleEdit"/> / <see cref="OpenNpcEquip"/> /
/// <see cref="OpenMeshEdit"/> / <see cref="CloseNpcEquip"/> / <see cref="RestoreCenterAfterBatch"/> /
/// <see cref="EditFromMannequin"/> / <see cref="ToggleMannequin"/> / <see cref="SetPanelMode"/> / <see cref="SetBatchActive"/>）。
/// </para>
/// <para>
/// 假人显示隐藏（<see cref="MannequinState.Visible"/>）、角色面板模式（<see cref="CharacterPanelModeState.Mode"/>）、
/// 当前选中行 / 部位（<see cref="WorkspaceState.Selected"/> / <see cref="WorkspaceState.Part"/>）
/// 的值仍归各自 store 存，快照只是聚合读数；入口按钮统一走这里的意图。
/// </para>
/// </summary>
public sealed class EditorContext : IDisposable
{
    private readonly LeftListState _left;
    private readonly CharacterPanelModeState _panel;
    private readonly MannequinState _mannequin;
    private readonly WorkspaceState _workspace;

    private CenterPage _center = CenterPage.StyleEditor;
    private MeshEditTarget? _mesh;
    private StyleRow? _npcEquip;
    private bool _batch;
    private bool _disposed;

    public EditorContext(
        LeftListState left,
        CharacterPanelModeState panel,
        MannequinState mannequin,
        WorkspaceState workspace)
    {
        _left = left;
        _panel = panel;
        _mannequin = mannequin;
        _workspace = workspace;
    }

    public event Action? Changed;

    // ── 快照 ──────────────────────────────────────────────
    public EditorSnapshot Snapshot
    {
        get
        {
            var center = _batch ? CenterPage.BatchPanel : _center;
            return new EditorSnapshot(
                _left.Kind,
                center,
                ActiveEditOf(center),
                _mannequin.Visible,
                _panel.Mode,
                _workspace.Selected,
                _mesh,
                _workspace.Part,
                _batch);
        }
    }

    private EditLayer ActiveEditOf(CenterPage center)
    {
        if (_batch) return EditLayer.Batch;
        return center switch
        {
            CenterPage.MeshEditor => EditLayer.MeshEdit,
            CenterPage.StyleEditor => EditLayer.StyleEdit,
            _ => _panel.Mode == CharacterPanelMode.NpcEdit ? EditLayer.NpcEdit : EditLayer.Simulate,
        };
    }

    public LeftListKind LeftList => _left.Kind;
    public CenterPage Center => _batch ? CenterPage.BatchPanel : _center;
    public EditLayer ActiveEdit => ActiveEditOf(_batch ? CenterPage.BatchPanel : _center);
    public bool MannequinVisible => _mannequin.Visible;
    public CharacterPanelMode PanelMode => _panel.Mode;
    public StyleRow? StyleRow => _workspace.Selected;
    public MeshEditTarget? MeshTarget => _mesh;
    public string? Part => _workspace.Part;
    public bool BatchActive => _batch;

    /// <summary>网格修改页是否在活动中（看<see cref="CenterPage.MeshEditor"/>）。</summary>
    public bool IsMeshEditor => _center == CenterPage.MeshEditor;

    /// <summary>装备修改页是否在活动中（样式列表的 Mme 或 NPC 列表的装备行）。</summary>
    public bool IsStyleEditor => _center == CenterPage.StyleEditor;

    /// <summary>NPC 列表里正开着装备修改页？</summary>
    public bool IsNpcEquipOpen => _npcEquip != null;

    public StyleRow? NpcEquipTarget => _npcEquip;

    /// <summary>这张装备行是不是 NPC 列表里当前在中栏改的那件（同 样式 + 性别 即同一行）。</summary>
    public bool IsNpcEquip(StyleRow row) =>
        _npcEquip != null &&
        string.Equals(_npcEquip.Style, row.Style, StringComparison.Ordinal) &&
        string.Equals(_npcEquip.Gender, row.Gender, StringComparison.Ordinal);

    // ── 意图 ──────────────────────────────────────────────
    /// <summary>点左栏列表按钮：切左栏列表 + 中栏置空 + 3D 模式一起换（同一张列表再点一次也重新置空）。</summary>
    public void SwitchLeftList(LeftListKind kind)
    {
        _left.Set(kind);
        _workspace.Select(null);
        _mesh = null;
        _npcEquip = null;
        switch (kind)
        {
            case LeftListKind.Mesh:
                _center = CenterPage.MeshEditor;
                _panel.SetSimulate();
                break;
            case LeftListKind.Style:
                _center = CenterPage.StyleEditor;
                _panel.SetSimulate();
                break;
            case LeftListKind.Npc:
                _center = CenterPage.None;
                _panel.SetNpcEdit();
                break;
        }
        Fire(nameof(SwitchLeftList));
    }

    /// <summary>样式列表里点/选装备行：中栏回装备修改页（选中/穿着由调用方做）。</summary>
    public void OpenStyleEdit(StyleRow? row)
    {
        _ = row;
        _mesh = null;
        _npcEquip = null;
        _center = CenterPage.StyleEditor;
        Fire(nameof(OpenStyleEdit));
    }

    /// <summary>NPC 列表里点装备行：中栏进装备修改页，左栏留在 NPC 列表（选中/穿着由调用方做）。</summary>
    public void OpenNpcEquip(StyleRow row)
    {
        _mesh = null;
        _npcEquip = row;
        _center = CenterPage.StyleEditor;
        Fire(nameof(OpenNpcEquip));
    }

    /// <summary>回 NPC 套装页（点 NPC 行）：关掉装备编辑态，中栏回空。</summary>
    public void CloseNpcEquip()
    {
        if (_npcEquip == null && !(_left.Kind == LeftListKind.Npc && _center == CenterPage.StyleEditor)) return;
        _npcEquip = null;
        if (_left.Kind == LeftListKind.Npc) _center = CenterPage.None;
        Fire(nameof(CloseNpcEquip));
    }

    /// <summary>进网格修改页并绑定这张网格：显式关掉 NPC 装备页，不再依赖模式变化事件。</summary>
    public void OpenMeshEdit(MeshEditTarget target)
    {
        var changed = !Equals(_mesh, target) || _center != CenterPage.MeshEditor || _npcEquip != null;
        _mesh = target;
        _npcEquip = null;
        _center = CenterPage.MeshEditor;
        if (changed) Fire(nameof(OpenMeshEdit));
    }

    /// <summary>退出批量：按左栏当前那张列表把中栏模式换回去（不清选中 / 绑定，批量期间的状态照旧）。</summary>
    public void RestoreCenterAfterBatch()
    {
        _batch = false;
        _center = _left.Kind switch
        {
            LeftListKind.Npc => CenterPage.None,
            LeftListKind.Mesh => CenterPage.MeshEditor,
            _ => CenterPage.StyleEditor,
        };
        Fire(nameof(RestoreCenterAfterBatch));
    }

    /// <summary>批量会话进入/退出（批量页盖住中栏；底层中栏模式记在 [_center]）。</summary>
    public void SetBatchActive(bool active)
    {
        if (_batch == active) return;
        _batch = active;
        Fire(nameof(SetBatchActive));
    }

    /// <summary>
    /// 角色面板装备行「编辑」：把这一格的样式切成当前装备。
    /// 模拟 → 左栏切回样式列表 + 中栏装备修改页 + 3D 模拟，并选中这件；
    /// NPC编辑 → 中栏开这件的装备修改页，左栏留在 NPC 列表（同点 NPC 展开区装备行）。
    /// </summary>
    public void EditFromMannequin(StyleRow row)
    {
        if (_panel.IsNpcEdit)
        {
            _workspace.Select(row);
            OpenNpcEquip(row);
            return;
        }
        _left.Set(LeftListKind.Style);
        _mesh = null;
        _npcEquip = null;
        _center = CenterPage.StyleEditor;
        _panel.SetSimulate();
        _workspace.Select(row);
        Fire(nameof(EditFromMannequin));
    }

    /// <summary>开/关假人（显示矩阵的另一半输入）。</summary>
    public void ToggleMannequin()
    {
        _mannequin.ToggleVisible();
        Fire(nameof(ToggleMannequin));
    }

    /// <summary>切角色面板模式（模拟 / NPC编辑 / 动作）。</summary>
    public void SetPanelMode(CharacterPanelMode mode)
    {
        switch (mode)
        {
            case CharacterPanelMode.Simulate: _panel.SetSimulate(); break;
            case CharacterPanelMode.NpcEdit: _panel.SetNpcEdit(); break;
            case CharacterPanelMode.Action: _panel.SetAction(); break;
        }
        Fire(nameof(SetPanelMode));
    }

    private void Fire(string intent)
    {
        var s = Snapshot;
        AppPaths.Log($"[ctx] {intent} ActiveEdit={s.ActiveEdit} Center={s.Center} Left={s.LeftList} " +
                     $"Vis={(s.MannequinVisible ? 1 : 0)} Panel={s.PanelMode} Row={s.StyleRow?.Style ?? "-"} " +
                     $"Mesh={s.MeshTarget?.Mesh ?? "-"} Part={s.Part ?? "-"} Batch={(s.BatchActive ? 1 : 0)}");
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }
}
