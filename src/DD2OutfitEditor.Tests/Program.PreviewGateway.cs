using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 预览网关（Web/PreviewGateway）：去抖合并 + single-flight + latest-wins ----
    private static void PreviewGatewayTests()
    {
        // 1) 去抖：同一瞬间连续 Schedule 只推一轮
        {
            var runs = 0;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var gw = new PreviewGateway(_ =>
            {
                Interlocked.Increment(ref runs);
                done.TrySetResult();
                return Task.CompletedTask;
            }, TimeSpan.FromMilliseconds(40));
            gw.Schedule();
            gw.Schedule();
            gw.Schedule();
            Check("pg.debounce.runs", done.Task.Wait(2000));
            Thread.Sleep(120);
            Eq("pg.debounce.count", 1, Volatile.Read(ref runs));
        }

        // 2) 推送进行中再来一堆请求：只记一个 pending，当前这轮结束后按最新状态最多补一轮
        {
            var runs = 0;
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var gw = new PreviewGateway(async _ =>
            {
                var n = Interlocked.Increment(ref runs);
                if (n == 1)
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task;
                }
                else if (n == 2)
                {
                    secondEntered.TrySetResult();
                }
            }, TimeSpan.FromMilliseconds(10));
            gw.RequestNow();
            Check("pg.pending.first-entered", firstEntered.Task.Wait(2000));
            gw.Schedule();
            gw.Schedule();
            gw.RequestNow();
            Eq("pg.pending.single-flight", 1, Volatile.Read(ref runs));
            releaseFirst.SetResult();
            Check("pg.pending.second-entered", secondEntered.Task.Wait(2000));
            Thread.Sleep(150);
            Eq("pg.pending.total-runs", 2, Volatile.Read(ref runs));
        }

        // 3) RequestNow 不走去抖；版本号逐轮递增，旧版本 IsCurrent 变 false
        {
            var versions = new List<int>();
            var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PreviewGateway? gwRef = null;
            using var gw = new PreviewGateway(v =>
            {
                lock (versions) versions.Add(v);
                seen.TrySetResult();
                return Task.CompletedTask;
            }, TimeSpan.FromSeconds(5));
            gwRef = gw;
            gw.RequestNow();
            Check("pg.now.ran", seen.Task.Wait(2000));
            Check("pg.now.current", gwRef.IsCurrent(gw.CurrentVersion));
            int first;
            lock (versions) first = versions[0];
            gw.RequestNow();
            Thread.Sleep(60);
            Check("pg.version.first-stale", !gw.IsCurrent(first));
            Check("pg.version.grew", gw.CurrentVersion > first, $"first={first} now={gw.CurrentVersion}");
        }

        // 4) 释放后排队中的去抖不再跑
        {
            var runs = 0;
            var gw = new PreviewGateway(_ =>
            {
                Interlocked.Increment(ref runs);
                return Task.CompletedTask;
            }, TimeSpan.FromMilliseconds(30));
            gw.Schedule();
            gw.Dispose();
            Thread.Sleep(150);
            Eq("pg.dispose.cancels", 0, Volatile.Read(ref runs));
        }
    }
}
