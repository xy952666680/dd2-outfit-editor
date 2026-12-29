namespace DD2OutfitEditor.Web;

/// <summary>
/// 样式列表的用户意图（共用字段在 <see cref="ListQueryState"/>）：分类 / 性别 / 搜索词 / 编辑筛选 / 滚动位置。
/// Singleton，组件只读它、只写它；批量模式进出把 ListPanel 换掉后筛选不丢。
/// </summary>
public sealed class ListState : ListQueryState
{
}
