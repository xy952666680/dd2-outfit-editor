using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>样式列表面板的查询状态（跨组件重建仍保留；真值在 AppState Ui 切片）。</summary>
public sealed record StyleListQuery(string Category, string Gender, string Search, EditFilter EditFilter);

/// <summary>网格列表面板的查询状态。</summary>
public sealed record MeshListQuery(string Category, string Part, string Gender, string Search, EditFilter EditFilter);

/// <summary>NPC 列表面板的查询状态（SortText："" = 占位；"Default" / "Name"）。</summary>
public sealed record NpcListQuery(string Gender, string Species, string SortText, string Search, EditFilter EditFilter);

/// <summary>字段面板一行筛选（null = 跟随当前件 / 当前部位）。</summary>
public sealed record FieldFilterQuery(string? Category, string? Part);

/// <summary>界面态切片快照：左栏三张列表查询 + 角色面板页签 + 字段面板主/子两行筛选。</summary>
public sealed record UiSnapshot(
    StyleListQuery StyleList,
    MeshListQuery MeshList,
    NpcListQuery NpcList,
    string MannequinTab,
    string MannequinBodyTab,
    FieldFilterQuery FieldFilter,
    FieldFilterQuery SubFieldFilter);

/// <summary>
/// AppState 的界面态切片：三张左栏列表的筛选/搜索/排序/状态筛选、角色面板页签（装备/体型/克隆、体型二级页签）、
/// 字段面板主/子两行筛选。滚动像素位置、展开/折叠、拖拽中状态、未提交的搜索框文字不进这里（组件瞬时态）。
/// 每次改动走一次 <see cref="AppChange.Ui"/> 提交。
/// </summary>
public sealed partial class AppState
{
    private StyleListQuery _styleListQuery = new("", "", "", EditFilter.None);
    private MeshListQuery _meshListQuery = new("", "", "", "", EditFilter.None);
    private NpcListQuery _npcListQuery = new("", "", "", "", EditFilter.None);
    private string _mannequinTab = "gear";
    private string _mannequinBodyTab = "body";
    private FieldFilterQuery _fieldFilter = new(null, null);
    private FieldFilterQuery _subFieldFilter = new(null, null);

    public StyleListQuery StyleListQuery { get { lock (_gate) return _styleListQuery; } }
    public MeshListQuery MeshListQuery { get { lock (_gate) return _meshListQuery; } }
    public NpcListQuery NpcListQuery { get { lock (_gate) return _npcListQuery; } }

    public UiSnapshot Ui
    {
        get
        {
            lock (_gate)
                return new UiSnapshot(_styleListQuery, _meshListQuery, _npcListQuery,
                    _mannequinTab, _mannequinBodyTab, _fieldFilter, _subFieldFilter);
        }
    }

    public void SetStyleListQuery(StyleListQuery query)
    {
        bool changed;
        lock (_gate)
        {
            changed = _styleListQuery != query;
            if (changed) _styleListQuery = query;
        }
        if (changed) Commit(AppChange.Ui, nameof(SetStyleListQuery));
    }

    public void SetMeshListQuery(MeshListQuery query)
    {
        bool changed;
        lock (_gate)
        {
            changed = _meshListQuery != query;
            if (changed) _meshListQuery = query;
        }
        if (changed) Commit(AppChange.Ui, nameof(SetMeshListQuery));
    }

    public void SetNpcListQuery(NpcListQuery query)
    {
        bool changed;
        lock (_gate)
        {
            changed = _npcListQuery != query;
            if (changed) _npcListQuery = query;
        }
        if (changed) Commit(AppChange.Ui, nameof(SetNpcListQuery));
    }

    /// <summary>角色面板主 tab：「gear」/「body」/「clone」；clone 只在 NPC编辑 面板可用（其余模式不认）。</summary>
    public void SetMannequinTab(string tab)
    {
        if (tab is not ("gear" or "body" or "clone")) return;
        bool changed;
        lock (_gate)
        {
            if (tab == "clone" && _panelMode != CharacterPanelMode.NpcEdit) return;
            changed = !string.Equals(_mannequinTab, tab, StringComparison.Ordinal);
            if (changed) _mannequinTab = tab;
        }
        if (changed) Commit(AppChange.Ui, nameof(SetMannequinTab));
    }

    /// <summary>体型页二级页签（BodySliderCatalog.Categories 的 Id）。</summary>
    public void SetMannequinBodyTab(string tab)
    {
        if (BodySliderCatalog.Categories.All(c => !string.Equals(c.Id, tab, StringComparison.Ordinal))) return;
        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(_mannequinBodyTab, tab, StringComparison.Ordinal);
            if (changed) _mannequinBodyTab = tab;
        }
        if (changed) Commit(AppChange.Ui, nameof(SetMannequinBodyTab));
    }

    /// <summary>字段面板筛选：sub = true 改子网格行那份，false 改网格行那份。</summary>
    public void SetFieldFilter(FieldFilterQuery query, bool sub)
    {
        bool changed;
        lock (_gate)
        {
            if (sub) { changed = _subFieldFilter != query; if (changed) _subFieldFilter = query; }
            else { changed = _fieldFilter != query; if (changed) _fieldFilter = query; }
        }
        if (changed) Commit(AppChange.Ui, nameof(SetFieldFilter));
    }

    /// <summary>换选样式行 / 重新锁上跨装备锁定：字段面板主/子两行筛选都回「跟随当前件」。</summary>
    public void ResetFieldFilters()
    {
        var empty = new FieldFilterQuery(null, null);
        bool changed;
        lock (_gate)
        {
            changed = _fieldFilter != empty || _subFieldFilter != empty;
            _fieldFilter = empty;
            _subFieldFilter = empty;
        }
        if (changed) Commit(AppChange.Ui, nameof(ResetFieldFilters));
    }
}
