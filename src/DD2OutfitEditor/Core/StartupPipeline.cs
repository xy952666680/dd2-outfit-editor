namespace DD2OutfitEditor.Core;

/// <summary>
/// 启动流水线：一次只跑一个阶段，前一个完成才进下一个。
///
/// 之前是三个互不相干的 `Task.Run`（路径清单自检、兼容表确保、各自轮询等数据），
/// 谁先跑完看运气，还会出现「pak 还没挂上就去扫表 → 扫出 0 条」这种时序 bug。
/// 现在统一成一条链，阶段顺序和闸门的判定顺序一致：
///
///   1. probe     没数据就补装探针（有数据什么都不做；删 lua 由导入成功后决定）
///   2. data      等游戏数据就绪（文件索引 + T-pose 骨名表都能读到）
///   3. compat    动作集兼容表（有表就读，没表就扫一份存盘）
///   4. ready     就绪
///
/// 不做任何联网更新：路径清单与类型库都随包带一份（见 `res/paths`、`res/rsz`）。
///
/// 每个阶段记一条英文日志；界面可以订阅 <see cref="Changed"/> 读 <see cref="Stage"/> / <see cref="Detail"/>。
/// </summary>
public sealed class StartupPipeline
{
    public enum Stage { Idle, Probe, Data, Compat, Ready, Failed }

    private readonly object _lock = new();
    private Stage _stage = Stage.Idle;
    private string _detail = "";
    private int _done, _total;

    public Stage Current { get { lock (_lock) return _stage; } }
    public string Detail { get { lock (_lock) return _detail; } }
    public int Done { get { lock (_lock) return _done; } }
    public int Total { get { lock (_lock) return _total; } }

    /// <summary>阶段推进（界面刷新用）。</summary>
    public event Action? Changed;

    public void Start(AppHost host)
    {
        _ = Task.Run(() => Run(host));
    }

    private async Task Run(AppHost host)
    {
        // ── 1. 探针：没数据就补装（判据只在 AppHost.PrepareProbe）────────
        Set(Stage.Probe, "", 0, 0);
        AppPaths.Log("[startup] 1/3 probe");
        try
        {
            var (installed, reason) = AppHost.PrepareProbe(host.Settings.GameDir, AppPaths.Log);
            AppPaths.Log($"[startup] probe: {reason}{(installed ? " (script written)" : "")}");
        }
        catch (Exception e)
        {
            AppPaths.Log("[startup] probe failed: " + e.Message);
        }

        // ── 2. 等游戏数据就绪 ────────────────────────────────────────
        Set(Stage.Data, "", 0, 0);
        AppPaths.Log("[startup] 2/3 waiting for game data");
        if (!await WaitForDataAsync(host))
        {
            Set(Stage.Failed, "game data not ready", 0, 0);
            AppPaths.Log("[startup] game data not ready, stop here");
            return;
        }
        AppPaths.Log($"[startup] data ready: {host.Files.FileCount} files");

        // ── 3. 动作集兼容表（有表读，没表扫） ─────────────────────────
        Set(Stage.Compat, "", 0, 0);
        AppPaths.Log("[startup] 3/3 motlist compat");
        try
        {
            MotlistCompat.Ensure(host, (done, total) => Set(Stage.Compat, "scan", done, total));
        }
        catch (Exception e)
        {
            AppPaths.Log("[startup] compat failed: " + e.Message);
        }

        Set(Stage.Ready, "", 0, 0);
        AppPaths.Log("[startup] ready");

    }

    /// <summary>
    /// 等文件索引、样式表和材质索引都可用：pak 挂载/清单载入、StylesBuilder、Materials.Build
    /// 全在 AppHost.LoadGame 里跑，`Phase` 变 Ready 才算完（判据只在 `AppHost.Usable`）。
    /// 闸门（GateOverlay）跟着同一个判据走，否则会「闸门已经消失、列表还空着几秒」——用户以为程序卡住。
    /// </summary>
    private async Task<bool> WaitForDataAsync(AppHost host, int timeoutSeconds = 300)
    {
        var started = Environment.TickCount64;
        while ((Environment.TickCount64 - started) / 1000 < timeoutSeconds)
        {
            if (host.Phase == AppHost.LoadPhase.Failed) return false;
            if (host.Usable && host.Files.FileCount > 0 && RestPose.Quats(host, "F").Count > 0) return true;
            await Task.Delay(200);
        }
        return false;
    }

    private void Set(Stage stage, string detail, int done, int total)
    {
        lock (_lock)
        {
            _stage = stage;
            _detail = detail;
            _done = done;
            _total = total;
        }
        try { Changed?.Invoke(); } catch { /* 界面已卸载 */ }
    }
}
