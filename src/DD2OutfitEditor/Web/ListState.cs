using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 列表的「用户意图」：分类 / 性别 / 搜索词 / 编辑筛选 / 滚动位置。
///
/// 必须活过组件销毁重建：批量模式进出会把 ListPanel 整个换掉，
/// 状态放组件字段就一定丢。所以放 Singleton，组件只读它、只写它。
///
/// 只存「用户选的」；可选分类、过滤结果、选中行这些从快照/工作副本算出来的东西不进来
/// （那是派生状态，存进来就会和快照打架）。
/// </summary>
public sealed class ListState
{
    public string Category { get; set; } = "";
    public string Gender { get; set; } = "";
    public string Search { get; set; } = "";

    /// <summary>编辑筛选（左栏第二行第三格的下拉）：不筛选 / 已修改（已落盘） / 编辑中（未保存草稿）。</summary>
    public EditFilter EditFilter { get; set; }

    /// <summary>列表滚动位置（px）。由 JS 滚动监听回写，组件重建后恢复。</summary>
    public double ScrollTop { get; set; }
}
