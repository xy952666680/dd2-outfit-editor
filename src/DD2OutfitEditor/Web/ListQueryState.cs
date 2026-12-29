using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏三张列表（样式 / 网格 / NPC）共用的查询状态基类：分类 / 性别 / 搜索词 / 编辑筛选 / 滚动位置。
/// 只存「用户选的」；可选分类、过滤结果、选中行等派生状态不进这里。
/// 三个列表 State 都是 Singleton（跨批量进出重建仍在）：<see cref="ListState"/> / <see cref="MeshListState"/>（+Part）/ <see cref="NpcListState"/>（+Species/SortText）。
/// </summary>
public abstract class ListQueryState
{
    public string Category { get; set; } = "";
    public string Gender { get; set; } = "";
    public string Search { get; set; } = "";
    public EditFilter EditFilter { get; set; }
    public double ScrollTop { get; set; }
}
