namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏三张列表（样式 / 网格 / NPC）共用视图基类。
/// 筛选 / 搜索 / 排序 / 状态筛选的真值在 <see cref="AppState"/> 的 Ui 切片；这里只剩**组件本地瞬时态**滚动位置
/// （跨批量进出重建恢复用，不进状态机）。
/// </summary>
public abstract class ListQueryState
{
    public double ScrollTop { get; set; }
}
