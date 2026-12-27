using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>界面状态。四者互斥且各自独立：MME 编辑 / 批量组件替换 / 文件修改（网格分组）/ NPC 模式。</summary>
public enum EditorMode { Mme, Batch, FileEdit, Npc }

/// <summary>
/// 当前界面状态的唯一持有者（决定栏2 中栏画哪页：`Mme` → 装备修改页、`FileEdit` → 网格修改页、`Npc` → 空白、`Batch` → 批量；
/// `NpcEquipEditState.IsOpen` 时优先装备修改页，见 `Home`）。
/// 左栏画哪张列表不在这一步 —— 那是 <see cref="LeftListState"/>；两边的配对与置空走 <see cref="LeftSwitchCoordinator"/>。
///
/// 模型（用户定）：**假人穿什么是假人自己的状态，跨状态共享** —— 切编辑页 / 批量页不重置穿着，
/// 也不各存一份。底层数据同源，3D 只服务「当前」状态。
/// （早期版本按状态各存一份快照、首次进入贴「空穿着」，结果一进批量身上就全脱了。）
/// </summary>
public sealed class EditorModeState
{
    public EditorModeState(MannequinState mannequin) => _ = mannequin;

    public event Action? Changed;

    public EditorMode Mode { get; private set; } = EditorMode.Mme;

    /// <summary>切到指定状态：只换标，不动假人穿着（穿着是假人自己的状态，跨状态共享）。</summary>
    public void Switch(EditorMode mode)
    {
        if (Mode == mode) return;
        Mode = mode;
        Changed?.Invoke();
    }
}
