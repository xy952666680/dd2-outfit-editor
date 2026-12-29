using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 一次提交改了哪些切片（订阅方按位判断是否需要重绘）。</summary>
[Flags]
public enum AppChange
{
    None = 0,
    /// <summary>左栏列表 / 中栏页 / 批量开关。</summary>
    Nav = 1,
    /// <summary>焦点：样式行 / 网格绑定 / NPC 装备行。</summary>
    Focus = 2,
    /// <summary>角色面板模式 / 假人显示相关。</summary>
    Panel = 4,
    All = Nav | Focus | Panel,
}

/// <summary>AppState 的只读快照（不含假人显隐：那仍归 MannequinState，EditorContext.Snapshot 聚合）。</summary>
public sealed record AppSnapshot(
    LeftListKind LeftList,
    CenterPage Center,
    EditLayer ActiveEdit,
    CharacterPanelMode PanelMode,
    StyleRow? StyleRow,
    MeshEditTarget? MeshTarget,
    string? Part,
    bool BatchActive,
    StyleRow? NpcEquipTarget);

/// <summary>
/// 界面状态机（Phase 1）：统一持有 **Nav（左栏列表 / 中栏页 / 批量）+ Focus（网格绑定 / NPC 装备行）+ Panel（角色面板模式）**。
/// <para>
/// 一次意图 = 一把锁内把相关切片全改完 → **一次提交**（版本号自增 + 一次 <see cref="Changed"/>），
/// 订阅方只看到最终状态（不再出现左栏改了、中栏没改的中间态）。
/// 旧的 <see cref="LeftListState"/> / <see cref="CharacterPanelModeState"/> 变成薄视图（读这里的状态、由这里的提交统一通知），
/// <see cref="EditorContext"/> 是对外门面（兼容既有组件调用）。
/// </para>
/// <para>假人装备 / 样式工作副本 / NPC 与网格草稿 / 体型值仍归各自文档 store（Phase 2/3 再迁）。</para>
/// </summary>
public sealed class AppState : IDisposable
{
    private readonly WorkspaceState _workspace;
    private readonly object _gate = new();

    private LeftListKind _left = LeftListKind.Style;
    private CenterPage _center = CenterPage.StyleEditor;
    private MeshEditTarget? _mesh;
    private StyleRow? _npcEquip;
    private bool _batch;
    private CharacterPanelMode _panelMode = CharacterPanelMode.Simulate;

    private long _navVersion;
    private long _focusVersion;
    private long _panelVersion;
    private bool _disposed;

    internal LeftListState? LeftView;
    internal CharacterPanelModeState? PanelView;

    public AppState(WorkspaceState workspace) => _workspace = workspace;

    /// <summary>一次提交后发一次；参数是本次改动的切片位。</summary>
    public event Action<AppChange>? Changed;

    public long NavVersion { get { lock (_gate) return _navVersion; } }
    public long FocusVersion { get { lock (_gate) return _focusVersion; } }
    public long PanelVersion { get { lock (_gate) return _panelVersion; } }

    public LeftListKind LeftList { get { lock (_gate) return _left; } }
    public CenterPage Center { get { lock (_gate) return _batch ? CenterPage.BatchPanel : _center; } }
    public CharacterPanelMode PanelMode { get { lock (_gate) return _panelMode; } }
    public bool BatchActive { get { lock (_gate) return _batch; } }
    public MeshEditTarget? MeshTarget { get { lock (_gate) return _mesh; } }
    public StyleRow? NpcEquipTarget { get { lock (_gate) return _npcEquip; } }
    public bool IsMeshEditor { get { lock (_gate) return _center == CenterPage.MeshEditor; } }
    public bool IsStyleEditor { get { lock (_gate) return _center == CenterPage.StyleEditor; } }
    public bool IsNpcEquipOpen { get { lock (_gate) return _npcEquip != null; } }

    public bool IsNpcEquip(StyleRow row)
    {
        StyleRow? target;
        lock (_gate) target = _npcEquip;
        return target != null &&
               string.Equals(target.Style, row.Style, StringComparison.Ordinal) &&
               string.Equals(target.Gender, row.Gender, StringComparison.Ordinal);
    }

    public EditLayer ActiveEdit
    {
        get
        {
            lock (_gate)
            {
                if (_batch) return EditLayer.Batch;
                return _center switch
                {
                    CenterPage.MeshEditor => EditLayer.MeshEdit,
                    CenterPage.StyleEditor => EditLayer.StyleEdit,
                    _ => _panelMode == CharacterPanelMode.NpcEdit ? EditLayer.NpcEdit : EditLayer.Simulate,
                };
            }
        }
    }

    public AppSnapshot Snapshot
    {
        get
        {
            lock (_gate)
                return new AppSnapshot(
                    _left,
                    _batch ? CenterPage.BatchPanel : _center,
                    ActiveEditNoLock(),
                    _panelMode,
                    _workspace.Selected,
                    _mesh,
                    _workspace.Part,
                    _batch,
                    _npcEquip);
        }
    }

    private EditLayer ActiveEditNoLock()
    {
        if (_batch) return EditLayer.Batch;
        return _center switch
        {
            CenterPage.MeshEditor => EditLayer.MeshEdit,
            CenterPage.StyleEditor => EditLayer.StyleEdit,
            _ => _panelMode == CharacterPanelMode.NpcEdit ? EditLayer.NpcEdit : EditLayer.Simulate,
        };
    }

    // ── 意图（全部走 Commit：改完一次性提交）──────────────────────────

    /// <summary>只换左栏列表（内部 / 测试用）：不改中栏与模式。</summary>
    public void SetLeftListKind(LeftListKind kind)
    {
        bool leftChanged;
        lock (_gate)
        {
            leftChanged = _left != kind;
            _left = kind;
        }
        Commit(AppChange.Nav, nameof(SetLeftListKind), leftChanged: leftChanged);
    }

    /// <summary>点左栏列表按钮：左栏列表 + 中栏页 + 角色面板模式一次换完。</summary>
    public void SwitchLeftList(LeftListKind kind)
    {
        bool leftChanged, panelChanged;
        lock (_gate)
        {
            leftChanged = _left != kind;
            _left = kind;
            _mesh = null;
            _npcEquip = null;
            switch (kind)
            {
                case LeftListKind.Mesh:
                    _center = CenterPage.MeshEditor;
                    panelChanged = _panelMode != CharacterPanelMode.Simulate;
                    _panelMode = CharacterPanelMode.Simulate;
                    break;
                case LeftListKind.Style:
                    _center = CenterPage.StyleEditor;
                    panelChanged = _panelMode != CharacterPanelMode.Simulate;
                    _panelMode = CharacterPanelMode.Simulate;
                    break;
                default:
                    _center = CenterPage.None;
                    panelChanged = _panelMode != CharacterPanelMode.NpcEdit;
                    _panelMode = CharacterPanelMode.NpcEdit;
                    break;
            }
        }
        _workspace.Select(null);
        Commit(AppChange.All, nameof(SwitchLeftList), leftChanged, panelChanged);
    }

    /// <summary>样式列表里点/选装备行：中栏回装备修改页（选中/穿着由调用方做）。</summary>
    public void OpenStyleEdit(StyleRow? row)
    {
        _ = row;
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = null;
            _center = CenterPage.StyleEditor;
        }
        Commit(AppChange.Focus, nameof(OpenStyleEdit));
    }

    /// <summary>NPC 列表里点装备行：中栏进装备修改页，左栏留在 NPC 列表（选中/穿着由调用方做）。</summary>
    public void OpenNpcEquip(StyleRow row)
    {
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = row;
            _center = CenterPage.StyleEditor;
        }
        Commit(AppChange.Focus, nameof(OpenNpcEquip));
    }

    /// <summary>NPC 列表点装备行的一步入口：选中行 + 打开这件的装备修改页（一次提交）。</summary>
    public void OpenNpcEquipFor(StyleRow row)
    {
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = row;
            _center = CenterPage.StyleEditor;
        }
        _workspace.Select(row);
        Commit(AppChange.Focus, nameof(OpenNpcEquipFor));
    }

    /// <summary>回 NPC 套装页（点 NPC 行）：关掉装备编辑态，中栏回空。</summary>
    public void CloseNpcEquip()
    {
        bool changed;
        lock (_gate)
        {
            if (_npcEquip == null && !(_left == LeftListKind.Npc && _center == CenterPage.StyleEditor)) return;
            _npcEquip = null;
            if (_left == LeftListKind.Npc) _center = CenterPage.None;
            changed = true;
        }
        if (changed) Commit(AppChange.Focus, nameof(CloseNpcEquip));
    }

    /// <summary>关 NPC 装备页并清掉当前选中行（一次提交；换槽后跟着假人槽走时用）。</summary>
    public void CloseNpcEquipAndClear()
    {
        lock (_gate)
        {
            _npcEquip = null;
            if (_left == LeftListKind.Npc) _center = CenterPage.None;
        }
        _workspace.Select(null);
        Commit(AppChange.Focus, nameof(CloseNpcEquipAndClear));
    }

    /// <summary>进网格修改页并绑定这张网格：显式关掉 NPC 装备页，不再依赖模式变化事件。</summary>
    public void OpenMeshEdit(MeshEditTarget target)
    {
        bool changed;
        lock (_gate)
        {
            changed = !Equals(_mesh, target) || _center != CenterPage.MeshEditor || _npcEquip != null;
            _mesh = target;
            _npcEquip = null;
            _center = CenterPage.MeshEditor;
        }
        if (changed) Commit(AppChange.Focus, nameof(OpenMeshEdit));
    }

    /// <summary>退出批量：按左栏当前那张列表把中栏模式换回去（不清选中 / 绑定，批量期间的状态照旧）。</summary>
    public void EndBatch()
    {
        lock (_gate)
        {
            _batch = false;
            _center = _left switch
            {
                LeftListKind.Npc => CenterPage.None,
                LeftListKind.Mesh => CenterPage.MeshEditor,
                _ => CenterPage.StyleEditor,
            };
        }
        Commit(AppChange.Nav, nameof(EndBatch));
    }

    /// <summary>批量会话进入/退出（批量页盖住中栏；底层中栏模式记在 [_center]）。</summary>
    public void SetBatchActive(bool active)
    {
        lock (_gate)
        {
            if (_batch == active) return;
            _batch = active;
        }
        Commit(AppChange.Nav, nameof(SetBatchActive));
    }

    /// <summary>
    /// 角色面板装备行「编辑」：模拟 → 左栏切回样式列表 + 中栏装备修改页 + 3D 模拟并选中这件；
    /// NPC编辑 → 中栏开这件的装备修改页，左栏留在 NPC 列表。
    /// </summary>
    public void EditFromMannequin(StyleRow row)
    {
        bool leftChanged, panelChanged;
        lock (_gate)
        {
            if (_panelMode == CharacterPanelMode.NpcEdit)
            {
                _mesh = null;
                _npcEquip = row;
                _center = CenterPage.StyleEditor;
                leftChanged = false;
                panelChanged = false;
            }
            else
            {
                leftChanged = _left != LeftListKind.Style;
                _left = LeftListKind.Style;
                _mesh = null;
                _npcEquip = null;
                _center = CenterPage.StyleEditor;
                panelChanged = _panelMode != CharacterPanelMode.Simulate;
                _panelMode = CharacterPanelMode.Simulate;
            }
        }
        _workspace.Select(row);
        Commit(AppChange.All, nameof(EditFromMannequin), leftChanged, panelChanged);
    }

    /// <summary>切角色面板模式（模拟 / NPC编辑 / 动作）。</summary>
    public void SetPanelMode(CharacterPanelMode mode)
    {
        bool panelChanged;
        lock (_gate)
        {
            panelChanged = _panelMode != mode;
            _panelMode = mode;
        }
        Commit(AppChange.Panel, nameof(SetPanelMode), panelChanged: panelChanged);
    }

    /// <summary>假人显隐由 MannequinState 存；切完让上下文再广播一次（面板/3D 重画）。</summary>
    public void NotifyVisibleChanged() => Commit(AppChange.Panel, "ToggleMannequin");

    private void Commit(AppChange change, string intent, bool leftChanged = false, bool panelChanged = false)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if ((change & AppChange.Nav) != 0) _navVersion++;
            if ((change & AppChange.Focus) != 0) _focusVersion++;
            if ((change & AppChange.Panel) != 0) _panelVersion++;
        }
        // 薄视图事件（旧消费方）与 AppState.Changed 都在最终状态就位后发；每个订阅方只收自己订的那一路
        if (leftChanged) LeftView?.NotifyChanged();
        if (panelChanged) PanelView?.NotifyChanged();

        var s = Snapshot;
        AppPaths.Log($"[ctx] {intent} ActiveEdit={s.ActiveEdit} Center={s.Center} Left={s.LeftList} " +
                     $"Panel={s.PanelMode} Row={s.StyleRow?.Style ?? "-"} " +
                     $"Mesh={s.MeshTarget?.Mesh ?? "-"} Part={s.Part ?? "-"} Batch={(s.BatchActive ? 1 : 0)}");
        Changed?.Invoke(change);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Changed = null;
    }
}
