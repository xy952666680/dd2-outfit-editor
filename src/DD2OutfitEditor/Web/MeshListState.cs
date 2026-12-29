namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏网格列表的用户意图（共用字段在 <see cref="ListQueryState"/>）：分类 / 部位 / 性别 / 搜索词 / 编辑筛选 / 滚动位置。
/// Singleton，跨组件重建仍在；候选与过滤结果每次从网格目录重算。
/// </summary>
public sealed class MeshListState : ListQueryState
{
    public string Part { get; set; } = "";
}
