using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏 NPC 列表的用户意图的**薄视图**：性别 / 种族 / 排序 / 搜索 / 状态筛选读 <see cref="AppState.NpcListQuery"/>，
/// 写入转发 <see cref="AppState.SetNpcListQuery"/>（一次 Ui 提交）；滚动位置是组件本地瞬时态（基类）。
/// </summary>
public sealed class NpcListState : ListQueryState
{
    private readonly AppState _app;

    public NpcListState(AppState app) => _app = app;

    private NpcListQuery Q => _app.NpcListQuery;

    public string Gender
    {
        get => Q.Gender;
        set => _app.SetNpcListQuery(Q with { Gender = value });
    }

    public string Species
    {
        get => Q.Species;
        set => _app.SetNpcListQuery(Q with { Species = value });
    }

    /// <summary>排序下拉当前值（"" = 置空占位；"Default" / "Name" 走 NpcSort）。</summary>
    public string SortText
    {
        get => Q.SortText;
        set => _app.SetNpcListQuery(Q with { SortText = value });
    }

    public string Search
    {
        get => Q.Search;
        set => _app.SetNpcListQuery(Q with { Search = value });
    }

    public EditFilter EditFilter
    {
        get => Q.EditFilter;
        set => _app.SetNpcListQuery(Q with { EditFilter = value });
    }
}
