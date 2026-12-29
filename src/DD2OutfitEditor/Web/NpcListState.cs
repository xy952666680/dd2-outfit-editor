namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏 NPC 列表的用户意图（共用字段在 <see cref="ListQueryState"/>）：性别 / 种族 / 排序 / 搜索词 / 编辑筛选 / 滚动位置。
/// Singleton，跨组件重建（批量进出）仍在。
/// </summary>
public sealed class NpcListState : ListQueryState
{
    public string Species { get; set; } = "";
    /// <summary>排序下拉当前值（"" = 置空占位；"Default" / "Name" 走 NpcSort）。</summary>
    public string SortText { get; set; } = "";
}
