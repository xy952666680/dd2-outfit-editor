using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏网格列表的用户意图：分类 / 部位 / 性别 / 搜索词 / 编辑筛选 / 滚动位置。
/// 与 <see cref="ListState"/> 同口径：Singleton、只存用户选的，候选与过滤结果每次从网格目录重算。
/// 进批量（左栏整个换成 BatchPanel）再出来，组件重建后筛选不丢。
/// </summary>
public sealed class MeshListState
{
    public string Category { get; set; } = "";
    public string Part { get; set; } = "";
    public string Gender { get; set; } = "";
    public string Search { get; set; } = "";

    /// <summary>编辑筛选（左栏第二行第三格的下拉）：不筛选 / 已修改（已落盘替换件） / 编辑中（未应用草稿）。</summary>
    public EditFilter EditFilter { get; set; }

    /// <summary>列表滚动位置（px）。由 JS 滚动监听回写，组件重建后恢复。</summary>
    public double ScrollTop { get; set; }
}
