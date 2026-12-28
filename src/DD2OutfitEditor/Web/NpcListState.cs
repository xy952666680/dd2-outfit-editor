namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏 NPC 列表的滚动位置（px）：Singleton，组件重建（批量进出）后恢复。
/// 筛选 / 排序 / 搜索沿用 `NpcListPanel` 自己现有的字段语义，不在这里重复存。
/// </summary>
public sealed class NpcListState
{
    /// <summary>列表滚动位置（px）。由 JS 滚动监听回写，组件重建后恢复。</summary>
    public double ScrollTop { get; set; }
}
