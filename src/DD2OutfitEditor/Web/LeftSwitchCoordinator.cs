using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏三颗列表按钮（网格列表 / 样式列表 / NPC 列表）的统一切换入口：
/// 一次点击同时决定 左栏列表 + 中栏页（先置空）+ 3D 模式，三处状态只有这一份配对表。
/// <list type="bullet">
/// <item>网格列表 → 中栏 = 网格编辑页（绑定已清 = `fileEdit.pickMesh` 空提示），3D = 模拟。</item>
/// <item>样式列表 → 中栏 = 装备修改页（选中已清 = `editor.empty` 空提示），3D = 模拟。</item>
/// <item>NPC 列表 → 中栏 = 置空（`EditorMode.Npc` 中栏空白），3D = NPC编辑。</item>
/// </list>
/// 每次切换都先置空中栏：清网格绑定 `MeshEditBinding`、关 NPC 装备行编辑态 `NpcEquipEditState`、
/// 清当前选中装备 `WorkspaceState.Select(null)`。
/// 角色面板的「NPC修改」只是状态显示（亮 = 3D 在 NPC编辑），点它不换左栏也不换中栏。
/// </summary>
public sealed class LeftSwitchCoordinator
{
    private readonly LeftListState _left;
    private readonly EditorModeState _center;
    private readonly CharacterPanelModeState _panel;
    private readonly MeshEditBinding _binding;
    private readonly WorkspaceState _workspace;
    private readonly NpcEquipEditState _npcEquip;

    public LeftSwitchCoordinator(
        LeftListState left,
        EditorModeState center,
        CharacterPanelModeState panel,
        MeshEditBinding binding,
        WorkspaceState workspace,
        NpcEquipEditState npcEquip)
    {
        _left = left;
        _center = center;
        _panel = panel;
        _binding = binding;
        _workspace = workspace;
        _npcEquip = npcEquip;
    }

    /// <summary>点左栏列表按钮：切左栏列表 + 中栏置空 + 3D 模式一起换（同一张列表再点一次也重新置空）。</summary>
    public void Switch(LeftListKind kind)
    {
        _left.Set(kind);
        _binding.Clear();
        _npcEquip.Close();
        _workspace.Select(null);
        switch (kind)
        {
            case LeftListKind.Mesh:
                _center.Switch(EditorMode.FileEdit);
                _panel.SetSimulate();
                break;
            case LeftListKind.Style:
                _center.Switch(EditorMode.Mme);
                _panel.SetSimulate();
                break;
            case LeftListKind.Npc:
                _center.Switch(EditorMode.Npc);
                _panel.SetNpcEdit();
                break;
        }
    }

    /// <summary>退出批量：按左栏当前那张列表把中栏模式换回去（不清选中 / 绑定，批量期间的状态照旧）。</summary>
    public void RestoreCenterAfterBatch()
    {
        _center.Switch(_left.Kind switch
        {
            LeftListKind.Npc => EditorMode.Npc,
            LeftListKind.Mesh => EditorMode.FileEdit,
            _ => EditorMode.Mme,
        });
    }

    /// <summary>
    /// 角色面板装备行「编辑」：把这一格的样式切成当前装备。
    /// 模拟 → 左栏切回样式列表 + 中栏装备修改页 + 3D 模拟，并选中这件；
    /// NPC编辑 → 中栏开这件的装备修改页（`NpcEquipEditState.Open`），左栏留在 NPC 列表（同点 NPC 展开区装备行）。
    /// </summary>
    public void EditFromMannequin(StyleRow row)
    {
        if (_panel.IsNpcEdit)
        {
            _workspace.Select(row);
            _npcEquip.Open(row);
            return;
        }
        _left.Set(LeftListKind.Style);
        _binding.Clear();
        _npcEquip.Close();
        _center.Switch(EditorMode.Mme);
        _panel.SetSimulate();
        _workspace.Select(row);
    }
}
