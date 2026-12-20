namespace DD2OutfitEditor.Core;

/// <summary>不可变样式快照；渲染线程只读取完整数组与字典引用。</summary>
public sealed record StyleSnapshot(StyleRow[] Rows, Dictionary<string, int[]> Present)
{
    public static readonly StyleSnapshot Empty = new([], new());
}

/// <summary>不经 HTTP 的样式数据通道，AppHost 更新后通知 Blazor 组件。</summary>
public sealed class StyleFeed
{
    private readonly AppHost _host;

    public StyleFeed(AppHost host)
    {
        _host = host;
        _host.StylesChanged += NotifyChanged;
    }

    public StyleSnapshot Current => _host.Snapshot;

    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();
}
