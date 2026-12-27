namespace DD2OutfitEditor.Web;

/// <summary>左栏当前显示哪张列表。</summary>
public enum LeftListKind
{
    Style,
    Npc,
    Mesh,
}

/// <summary>
/// 左栏列表种类（样式 / NPC / 网格）：左栏顶栏第二行三颗按钮切换。
/// 只管左栏画哪张列表 —— 不改选中的装备、不改假人穿着、不清三张列表各自的筛选状态（状态各在各的 ListState / NpcList / MeshListState）。
/// <para>
/// 与 <see cref="EditorModeState"/> 的配对只有 NPC 这一边：`LeftList.Npc` ⇔ `EditorMode.Npc`
/// （中栏空 / NPC 装备修改页、3D 只画假人）；切进 NPC 就切 Npc 模式，切走（样式 / 网格）就切回 Mme。
/// 样式 ↔ 网格 之间不动中栏：在网格修改页就还是网格修改页。
/// </para>
/// </summary>
public sealed class LeftListState
{
    private readonly EditorModeState _modes;

    public LeftListState(EditorModeState modes)
    {
        _modes = modes;
    }

    public event Action? Changed;

    public LeftListKind Kind { get; private set; } = LeftListKind.Style;

    public void Switch(LeftListKind kind)
    {
        if (Kind == kind) return;
        Kind = kind;
        if (kind == LeftListKind.Npc)
        {
            if (_modes.Mode != EditorMode.Npc) _modes.Switch(EditorMode.Npc);
        }
        else if (_modes.Mode == EditorMode.Npc)
        {
            _modes.Switch(EditorMode.Mme);
        }
        Changed?.Invoke();
    }
}
