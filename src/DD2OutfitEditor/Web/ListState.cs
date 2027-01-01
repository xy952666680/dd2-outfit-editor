using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 样式列表的用户意图的**薄视图**：筛选 / 搜索 / 状态筛选读 <see cref="AppState.StyleListQuery"/>，
/// 写入转发 <see cref="AppState.SetStyleListQuery"/>（一次 Ui 提交）；滚动位置是组件本地瞬时态（基类）。
/// </summary>
public sealed class ListState : ListQueryState
{
    private readonly AppState _app;

    public ListState(AppState app) => _app = app;

    private StyleListQuery Q => _app.StyleListQuery;

    public string Category
    {
        get => Q.Category;
        set => _app.SetStyleListQuery(Q with { Category = value });
    }

    public string Gender
    {
        get => Q.Gender;
        set => _app.SetStyleListQuery(Q with { Gender = value });
    }

    public string Search
    {
        get => Q.Search;
        set => _app.SetStyleListQuery(Q with { Search = value });
    }

    public EditFilter EditFilter
    {
        get => Q.EditFilter;
        set => _app.SetStyleListQuery(Q with { EditFilter = value });
    }
}
