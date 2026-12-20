using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Shell;

/// <summary>
/// WebView2 磁盘缓存的清理。WebView2 会把页面、`/api` 返回的 JSON/网格、GPU shader
/// 全塞进 `data/webview2/EBWebView` 下的几个 Cache 目录，长时间用会涨到几百 MB
/// （实测 `Default/Cache` 单目录 356 MB）。
///
/// 处理两件事：
///   1. 启动前按体积清理（只在 WebView2 还没起来时调用）；
///   2. 环境选项里给 Chromium 设磁盘缓存上限（见 <see cref="BrowserArguments"/>）。
///
/// 只删缓存目录，不动 Cookies / Local Storage / Preferences 这些会丢登录态的东西。
/// </summary>
public static class WebViewCache
{
    /// <summary>默认上限：整个 webview2 目录超过这个就清缓存（cookie 等不算在内）。</summary>
    public const long DefaultLimitBytes = 150L * 1024 * 1024;

    /// <summary>Chromium 参数：磁盘缓存 64 MB、媒体缓存 32 MB、关掉 shader 磁盘缓存。</summary>
    public static string BrowserArguments(string? extra = null)
    {
        var args = "--disk-cache-size=67108864 --media-cache-size=33554432 --disable-gpu-shader-disk-cache";
        return string.IsNullOrEmpty(extra) ? args : args + " " + extra;
    }

    private static string Root => Path.Combine(AppPaths.DataDir, "webview2");

    /// <summary>可以安全删除的缓存目录（相对 webview2 根）。</summary>
    private static readonly string[] CacheDirs =
    [
        Path.Combine("EBWebView", "Default", "Cache"),
        Path.Combine("EBWebView", "Default", "Code Cache"),
        Path.Combine("EBWebView", "Default", "GPUCache"),
        Path.Combine("EBWebView", "Default", "DawnGraphiteCache"),
        Path.Combine("EBWebView", "Default", "DawnWebGPUCache"),
        Path.Combine("EBWebView", "ShaderCache"),
        Path.Combine("EBWebView", "GPUPersistentCache"),
        Path.Combine("EBWebView", "GrShaderCache"),
    ];

    /// <summary>
    /// 启动时调用（必须在 CoreWebView2Environment.CreateAsync 之前，此时目录没被占用）。
    /// 缓存总量超过 <paramref name="limitBytes"/> 才动手，正常情况不碰。
    /// </summary>
    public static void PruneIfLarge(long limitBytes = DefaultLimitBytes)
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            long total = 0;
            var hit = new List<string>();
            foreach (var rel in CacheDirs)
            {
                var dir = Path.Combine(Root, rel);
                if (!Directory.Exists(dir)) continue;
                var size = SizeOf(dir);
                total += size;
                hit.Add(rel + "=" + (size / (1024 * 1024)) + "MB");
            }
            if (total <= limitBytes) return;

            AppPaths.Log($"WebView2 cache {total / (1024 * 1024)}MB > {limitBytes / (1024 * 1024)}MB ({string.Join(", ", hit)}), pruning");
            foreach (var rel in CacheDirs)
            {
                var dir = Path.Combine(Root, rel);
                if (!Directory.Exists(dir)) continue;
                try { Directory.Delete(dir, recursive: true); }
                catch (Exception e) { AppPaths.Log($"Prune {rel} failed: {e.Message}"); }
            }
            AppPaths.Log($"WebView2 cache pruned, now {TotalCacheBytes() / (1024 * 1024)}MB");
        }
        catch (Exception e)
        {
            AppPaths.Log("WebView2 cache prune failed: " + e.Message);
        }
    }

    /// <summary>当前缓存目录总大小（诊断/日志用）。</summary>
    public static long TotalCacheBytes()
    {
        long total = 0;
        foreach (var rel in CacheDirs)
        {
            var dir = Path.Combine(Root, rel);
            if (Directory.Exists(dir)) total += SizeOf(dir);
        }
        return total;
    }

    private static long SizeOf(string dir)
    {
        try
        {
            return new DirectoryInfo(dir)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(f => { try { return f.Length; } catch { return 0L; } });
        }
        catch { return 0L; }
    }
}
