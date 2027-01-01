using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏网格列表的用户意图的**薄视图**：筛选 / 搜索 / 状态筛选读 <see cref="AppState.MeshListQuery"/>，
/// 写入转发 <see cref="AppState.SetMeshListQuery"/>（一次 Ui 提交）；滚动位置是组件本地瞬时态（基类）。
/// </summary>
public sealed class MeshListState : ListQueryState
{
    private readonly AppState _app;

    public MeshListState(AppState app) => _app = app;

    private MeshListQuery Q => _app.MeshListQuery;

    public string Category
    {
        get => Q.Category;
        set => _app.SetMeshListQuery(Q with { Category = value });
    }

    public string Part
    {
        get => Q.Part;
        set => _app.SetMeshListQuery(Q with { Part = value });
    }

    public string Gender
    {
        get => Q.Gender;
        set => _app.SetMeshListQuery(Q with { Gender = value });
    }

    public string Search
    {
        get => Q.Search;
        set => _app.SetMeshListQuery(Q with { Search = value });
    }

    public EditFilter EditFilter
    {
        get => Q.EditFilter;
        set => _app.SetMeshListQuery(Q with { EditFilter = value });
    }
}
