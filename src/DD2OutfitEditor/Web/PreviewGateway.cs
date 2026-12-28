namespace DD2OutfitEditor.Web;

/// <summary>
/// 预览「网关」（进程内、唯一推 3D 的调度口）：把来自 UI 的一堆 Changed 合并成一次推送。
/// 职责：90ms 去抖（拖动滑块 / 连点合并）→ single-flight（同一时刻只有一个 push）→ latest-wins
/// （push 进行中再有改动只记一个 pending，当前这次结束后按最新状态最多补推一次；同 key 由 PushOnceAsync 跳过）。
/// 纯调度，不含任何 Blazor / 3D 知识，可单测（DD2OutfitEditor.Tests/Program.PreviewGateway.cs）。
/// </summary>
public sealed class PreviewGateway : IDisposable
{
    private readonly Func<int, Task> _run;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    private CancellationTokenSource? _delay;
    private bool _running;
    private bool _pending;
    private bool _disposed;
    private int _version;

    /// <summary>正在跑 / 最近一次跑的那一轮编号（从 1 起；每开始一轮 +1）。</summary>
    public int CurrentVersion => Volatile.Read(ref _version);

    /// <param name="run">真正执行一次推送的回调（参数 = 这一轮的版本号；调用方负责切回 UI 线程）。</param>
    /// <param name="debounce">去抖时长：静默这么久才推第一轮。</param>
    public PreviewGateway(Func<int, Task> run, TimeSpan debounce)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _debounce = debounce < TimeSpan.Zero ? TimeSpan.Zero : debounce;
    }

    /// <summary>请求一次推送（去抖）：空闲时重新计时；正在推时只置 pending（latest-wins，不排队多轮）。</summary>
    public void Schedule()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_running)
            {
                _pending = true;
                return;
            }
            CancelDelayLocked();
            var cts = new CancellationTokenSource();
            _delay = cts;
            _ = DelayThenRunAsync(cts);
        }
    }

    /// <summary>立即推送（不走去抖；语言切换 / 初始化用）。正在推时同样只置 pending。</summary>
    public void RequestNow()
    {
        lock (_gate)
        {
            if (_disposed) return;
            CancelDelayLocked();
            if (_running)
            {
                _pending = true;
                return;
            }
            _running = true;
        }
        _ = RunLoopAsync();
    }

    /// <summary>这一轮是否还是当前轮（被更新的 push 取代 / 网关已释放 → false）。</summary>
    public bool IsCurrent(int version) => !_disposed && version == Volatile.Read(ref _version);

    private void CancelDelayLocked()
    {
        var delay = _delay;
        _delay = null;
        if (delay == null) return;
        try { delay.Cancel(); } catch (ObjectDisposedException) { }
        delay.Dispose();
    }

    private async Task DelayThenRunAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_debounce, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;                       // 被后一次改值合并掉了
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed) return;
            if (!ReferenceEquals(_delay, cts)) return;   // 已经被新的计时替换
            _delay = null;
            if (_running)
            {
                _pending = true;
                return;
            }
            _running = true;
        }
        cts.Dispose();
        await RunLoopAsync();
    }

    /// <summary>single-flight：一次只跑一轮；跑完如果期间有 pending → 按最新状态再跑一轮（最多一轮）。</summary>
    private async Task RunLoopAsync()
    {
        while (true)
        {
            int version;
            lock (_gate) version = ++_version;
            try
            {
                await _run(version);
            }
            catch (Exception)
            {
                // 实际推送回调自己会 catch 并记日志；这里兜底，网关循环不能因为一次异常停摆
            }

            lock (_gate)
            {
                if (_disposed || !_pending)
                {
                    _running = false;
                    return;
                }
                _pending = false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pending = false;
            CancelDelayLocked();
        }
    }
}
