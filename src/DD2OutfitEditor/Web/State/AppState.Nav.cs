using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 的 Nav/Focus/Panel 切片命令（第8批搬运自 AppState.cs）：左栏/中间页/编辑目标/批量进出/角色面板模式。</summary>
public sealed partial class AppState
{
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
        using (_workspace.Silence()) _workspace.Select(null);
        var change = AppChange.All;
        if (panelChanged && _npcHost != null)
        {
            ApplyNpcPanelModeChangeNoPublish();
            change |= AppChange.NpcDoc;
        }
        Commit(change, nameof(SwitchLeftList), leftChanged, panelChanged);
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
        using (_workspace.Silence()) _workspace.Select(row);
        Commit(AppChange.Focus | AppChange.StyleDoc, nameof(OpenNpcEquipFor));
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
        using (_workspace.Silence()) _workspace.Select(null);
        Commit(AppChange.Focus | AppChange.StyleDoc, nameof(CloseNpcEquipAndClear));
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
        RememberMeshTarget(target);   // 草稿页「保存」按同一部位 / 主副语境落盘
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
        using (_workspace.Silence()) _workspace.Select(row);
        var change = AppChange.All;
        if (panelChanged && _npcHost != null)
        {
            ApplyNpcPanelModeChangeNoPublish();
            change |= AppChange.NpcDoc;
        }
        Commit(change, nameof(EditFromMannequin), leftChanged, panelChanged);
    }

    /// <summary>切角色面板模式（模拟 / NPC编辑 / 动作）。进动作页时记住来时的模式（供「动作」按钮再点退出）。</summary>
    public void SetPanelMode(CharacterPanelMode mode)
    {
        bool panelChanged;
        lock (_gate)
        {
            panelChanged = _panelMode != mode;
            if (panelChanged && mode == CharacterPanelMode.Action) _panelBeforeAction = _panelMode;
            _panelMode = mode;
        }
        if (panelChanged && _npcHost != null) ApplyNpcPanelModeChangeNoPublish();
        var change = AppChange.Panel | (panelChanged ? AppChange.Man : AppChange.None);
        if (panelChanged && _npcHost != null) change |= AppChange.NpcDoc;
        Commit(change, nameof(SetPanelMode), panelChanged: panelChanged);
    }

    /// <summary>角色面板「动作」按钮 = 开关：不在动作页 → 进动作页（记下来时模式）；已在动作页 → 退出，回模拟 / NPC编辑。</summary>
    public void ToggleActionPanel()
    {
        lock (_gate)
        {
            if (_panelMode == CharacterPanelMode.Action)
                _panelMode = _panelBeforeAction == CharacterPanelMode.Action
                    ? CharacterPanelMode.Simulate
                    : _panelBeforeAction;
            else
            {
                _panelBeforeAction = _panelMode;
                _panelMode = CharacterPanelMode.Action;
            }
        }
        if (_npcHost != null) ApplyNpcPanelModeChangeNoPublish();
        var change = AppChange.Panel | AppChange.Man;
        if (_npcHost != null) change |= AppChange.NpcDoc;
        Commit(change, nameof(ToggleActionPanel), panelChanged: true);
    }
}
