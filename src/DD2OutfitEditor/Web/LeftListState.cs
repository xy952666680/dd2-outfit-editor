namespace DD2OutfitEditor.Web;

/// <summary>左栏当前显示哪张列表。</summary>
public enum LeftListKind
{
    Style,
    Npc,
    Mesh,
}

/// <summary>
/// 左栏列表种类（样式 / NPC / 网格）的薄视图：状态归 <see cref="AppState"/>，这里只读 + 由 AppState 的提交统一通知
/// （只存在一个状态机；旧消费方可继续订这个 Changed）。
/// </summary>
public sealed class LeftListState
{
    private readonly AppState _app;

    public LeftListState(AppState app)
    {
        _app = app;
        _app.LeftView = this;
    }

    public event Action? Changed;

    public LeftListKind Kind => _app.LeftList;

    /// <summary>只换左栏列表（不改中栏 / 模式；菜单/左栏切换主入口是 EditorContext.SwitchLeftList）。</summary>
    public void Set(LeftListKind kind) => _app.SetLeftListKind(kind);

    internal void NotifyChanged() => Changed?.Invoke();
}
