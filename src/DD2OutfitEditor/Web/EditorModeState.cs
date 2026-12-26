using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>界面状态。四者互斥且各自独立：MME 编辑 / 批量组件替换 / 文件修改（网格分组）/ NPC 套装（预设编辑）。</summary>
public enum EditorMode { Mme, Batch, FileEdit, Npc }

/// <summary>
/// 当前界面状态的唯一持有者。
///
/// 模型（用户定）：**假人穿什么是假人自己的状态，跨状态共享** —— 切编辑页 / 批量页不重置穿着，
/// 也不各存一份。三个状态只是不同的入口，底层数据同源，3D 只服务「当前」状态。
/// （早期版本按状态各存一份快照、首次进入贴「空穿着」，结果一进批量身上就全脱了。）
///
/// 动画不在这里：动画状态在 JS 岛里，切状态照常跑。
/// </summary>
public sealed class EditorModeState
{
    public EditorModeState(MannequinState mannequin) => _ = mannequin;

    public event Action? Changed;

    public EditorMode Mode { get; private set; } = EditorMode.Mme;

    private EditorMode _beforeNpc = EditorMode.Mme;

    /// <summary>切到指定状态：只换标，不动假人穿着（穿着是假人自己的状态，跨状态共享）。</summary>
    public void Switch(EditorMode mode)
    {
        if (Mode == mode) return;
        Mode = mode;
        Changed?.Invoke();
    }

    /// <summary>左栏「NPC/样式」按钮：样式列表 ↔ NPC 列表；从 NPC 切回来回到切去之前的模式（网格修改 / 装备编辑）。</summary>
    public void ToggleNpcList()
    {
        if (Mode == EditorMode.Npc)
        {
            Mode = _beforeNpc == EditorMode.Npc ? EditorMode.Mme : _beforeNpc;
        }
        else
        {
            _beforeNpc = Mode;
            Mode = EditorMode.Npc;
        }
        Changed?.Invoke();
    }
}
