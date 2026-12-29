namespace DD2OutfitEditor.Web;

/// <summary>
/// 三张左栏列表共用的搜索防抖（250ms）：连续输入只跑最后一次；Enter / blur 用 Cancel 立即提交。
/// </summary>
public sealed class ListSearchDebounce : IDisposable
{
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public void Restart(Func<Task> fire)
    {
        if (_disposed) return;
        var previous = _cts;
        var cts = new CancellationTokenSource();
        _cts = cts;
        previous?.Cancel();
        previous?.Dispose();
        _ = RunAsync(cts, fire);
    }

    private async Task RunAsync(CancellationTokenSource cts, Func<Task> fire)
    {
        try
        {
            await Task.Delay(250, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_disposed || !ReferenceEquals(_cts, cts)) return;
        _cts = null;
        cts.Dispose();
        await fire();
    }

    public void Cancel()
    {
        var cts = _cts;
        _cts = null;
        if (cts == null) return;
        cts.Cancel();
        cts.Dispose();
    }

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }
}
