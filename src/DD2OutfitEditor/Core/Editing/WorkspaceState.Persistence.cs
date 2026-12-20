namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    private const int SaveDelayMilliseconds = 800;

    private readonly EditStore _edits;

    private readonly object _writeGate = new();

    private int _writeVersion;

    private System.Threading.Timer? _saveTimer;
    private bool _dirty;
    private bool _discard;

    private volatile string? _saveError;

    /// <summary>最近一次落盘失败的原因；null = 最新改动已在磁盘上。</summary>
    public string? SaveError => _saveError;

    /// <summary>启动读盘告警：`newer_version`（未载入，已备份）/ `migrated`（已升级）/ null。</summary>
    public string? EditsWarning => _edits.LoadWarning;

    /// <summary>读盘时留下的备份路径（有告警时才有）。</summary>
    public string? EditsBackupPath => _edits.LastBackupPath;

    /// <summary>
    /// 改动后按「自动保存」设置落盘：0 = 仅关闭时保存（只标脏），N = N 分钟后写一次。
    /// 真正的写盘在 Threading.Timer 的后台线程执行；顶栏「保存」走 FlushEdits()。
    /// </summary>
    public void SaveEdits()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _dirty = true;
            var minutes = _host.Settings.SaveInterval;
            if (minutes <= 0) return;          // 仅关闭时保存：不排定时器
            _saveTimer ??= new System.Threading.Timer(
                _ => WriteEdits(),
                null,
                Timeout.Infinite,
                Timeout.Infinite);
            _saveTimer.Change(minutes * 60_000, Timeout.Infinite);
        }
    }

    /// <summary>设置里改了保存间隔：重新排一次定时器（只影响还没落盘的改动）。</summary>
    public void OnSaveIntervalChanged()
    {
        lock (_gate)
        {
            if (_disposed || _saveTimer == null) return;
            var minutes = _host.Settings.SaveInterval;
            if (minutes <= 0 || !_dirty) { _saveTimer.Change(Timeout.Infinite, Timeout.Infinite); return; }
            _saveTimer.Change(minutes * 60_000, Timeout.Infinite);
        }
    }

    /// <summary>同步立即写，供关窗等兜底路径调用。返回 true = 最新快照已落盘；false = 写失败（原因见 <see cref="SaveError"/> / <c>edits.LastError</c>）。</summary>
    public bool FlushEdits()
    {
        // 被更新的写抢到前面就重取快照再来；连续被抢占说明有并发写者，兜底返回。
        for (var attempt = 0; attempt < 16; attempt++)
        {
            EditsPayload payload;
            int version;
            lock (_gate)
            {
                _saveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                payload = CollectEditsLocked();
                version = Interlocked.Increment(ref _writeVersion);
            }

            var outcome = TryWriteEdits(payload, version);
            if (outcome == WriteOutcome.Failed) return false;

            lock (_gate)
            {
                if (version == Volatile.Read(ref _writeVersion)) _dirty = false;
            }

            if (outcome == WriteOutcome.Ok) return true;
        }

        // 连续被抢占说明有并发写者一直在写：此时「最新快照已落盘」不成立（写进去的是别人的版本），
        // 返回 false——关窗路径会据此提示，别把没写进去当成功。
        AppPaths.Log("FlushEdits: superseded 16 times, giving up");
        return false;
    }

    /// <summary>关窗时用户选择「否」：丢弃未落盘的改动，Dispose 不再兜底写盘。</summary>
    public void DiscardPendingEdits()
    {
        lock (_gate) { _discard = true; _dirty = false; }
    }
}
