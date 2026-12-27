namespace DD2OutfitEditor.Web;

/// <summary>左栏当前显示哪张列表。</summary>
public enum LeftListKind
{
    Style,
    Npc,
    Mesh,
}

/// <summary>
/// 左栏列表种类（样式 / NPC / 网格）：只存左栏画哪张列表，不改别的状态。
/// 列表 → 中栏 / 3D 的配对和置空全在 <see cref="LeftSwitchCoordinator.Switch"/>（LeftListBar 只调它）。
/// 各列表自己的筛选 / 搜索状态仍在各自的 ListState / NpcList / MeshListState。
/// </summary>
public sealed class LeftListState
{
    public event Action? Changed;

    public LeftListKind Kind { get; private set; } = LeftListKind.Style;

    /// <summary>只换左栏列表（中栏 / 3D 由 <see cref="LeftSwitchCoordinator"/> 一起安排）。</summary>
    public void Set(LeftListKind kind)
    {
        if (Kind == kind) return;
        Kind = kind;
        Changed?.Invoke();
    }
}
