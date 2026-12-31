using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>云端版本检查的共享状态：标题栏「可更新」徽标（UpdateBadge）与设置弹窗「云端版本」行共用这一份结果，不各查一遍。</summary>
/// <remarks>
/// 检查在后台跑（<see cref="ReleaseChecker"/>：单次 10s 超时、最多 5 次请求），组件在 OnInitialized 里调 <see cref="EnsureStarted"/>；
/// 完成 / 变化发 <see cref="Changed"/>（线程池线程上触发，订阅方要 <c>InvokeAsync(StateHasChanged)</c>）。
/// 失败（超时）不留缓存：再调 EnsureStarted 会重开一轮（例如重开设置弹窗）。
/// </remarks>
public sealed class UpdateState
{
    private static readonly UpdateInfo FailedInfo = new(false, null, false);

    private readonly object _gate = new();
    private bool _running;
    private bool _ok;
    private bool _failed;
    private string? _latest;
    private bool _hasUpdate;

    public event Action? Changed;

    /// <summary>检查中（还没结果）。</summary>
    public bool Checking { get { lock (_gate) return _running && !_ok && !_failed; } }

    /// <summary>整轮失败 / 超时。</summary>
    public bool Failed { get { lock (_gate) return _failed; } }

    /// <summary>云端有比当前更新的版本。</summary>
    public bool HasUpdate { get { lock (_gate) return _hasUpdate; } }

    /// <summary>云端最新版本号（成功时才有值）。</summary>
    public string? Latest { get { lock (_gate) return _latest; } }

    /// <summary>正在跑或已成功 → 什么都不做；还没跑 / 上次失败 → 起一轮检查。</summary>
    public void EnsureStarted()
    {
        lock (_gate)
        {
            if (_running || _ok) return;
            _running = true;
            _failed = false;
        }
        _ = Task.Run(async () =>
        {
            UpdateInfo info;
            try
            {
                var ver = typeof(AppHost).Assembly.GetName().Version;
                var current = ver == null ? "" : $"{ver.Major}.{ver.Minor}.{ver.Build}";
                info = await ReleaseChecker.CheckAsync(current);
            }
            catch
            {
                info = FailedInfo;
            }
            lock (_gate)
            {
                _running = false;
                _ok = info.Ok;
                _failed = !info.Ok;
                _latest = info.Ok ? info.Latest : null;
                _hasUpdate = info.Ok && info.HasUpdate;
            }
            Changed?.Invoke();
        });
    }
}
