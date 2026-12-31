using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>云端最新版本（设置弹窗「云端版本」行）：GET GitHub Releases 的 latest，只读 tag_name 与当前版本比大小，不下载任何东西。</summary>
/// <remarks>
/// 页面在 WebView 里被导航锁挡住外网，联网一律由服务端代查（<c>Web/UpdateState</c> 调它，不走 HTTP 端点）。
/// 单次请求 10 秒超时，失败最多重试 4 次（合计 ≤ 5 次请求），全失败返回 <c>Ok = false</c>（界面显示「超时」）；
/// 成功结果在进程内缓存（再开设置弹窗直接用缓存），失败不缓存，重开弹窗会再试一轮。
/// 比对只看数字段（<see cref="IsNewer"/>），不碰网络，单测直接调它。
/// </remarks>
public static class ReleaseChecker
{
    public const string ReleasesApi = "https://api.github.com/repos/xy952666680/dd2-outfit-editor/releases/latest";
    public const string ReleasesPage = "https://github.com/xy952666680/dd2-outfit-editor/releases/latest";

    /// <summary>一次检查的总请求次数：首次 + 4 次重试。</summary>
    public const int Attempts = 5;

    /// <summary>单次请求超时。</summary>
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);

    /// <summary>两次请求之间的间隔。</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private static readonly HttpClient Http = new(new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly object Gate = new();
    private static Task<UpdateInfo>? _inflight;
    private static UpdateInfo? _cachedOk;

    /// <summary>查云端版本；<paramref name="current"/> 是当前程序版本（如 "2.0.0"）。</summary>
    public static async Task<UpdateInfo> CheckAsync(string current)
    {
        Task<UpdateInfo> task;
        lock (Gate)
        {
            if (_cachedOk != null) return _cachedOk;
            _inflight ??= FetchWithRetryAsync(current);
            task = _inflight;
        }
        try
        {
            var info = await task;
            if (info.Ok) lock (Gate) _cachedOk = info;
            return info;
        }
        finally
        {
            // 同一轮并发调用共用这一个任务；最后一个等完的把它清掉（失败不缓存 → 下次重开再查）
            lock (Gate)
            {
                if (ReferenceEquals(_inflight, task)) _inflight = null;
            }
        }
    }

    private static async Task<UpdateInfo> FetchWithRetryAsync(string current)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var tag = await TryFetchTagAsync();
            if (tag != null)
                return new UpdateInfo(true, NormalizeTag(tag), IsNewer(tag, current));
            if (attempt < Attempts)
            {
                try { await Task.Delay(RetryDelay); }
                catch { /* 取消/异常都不拦重试 */ }
            }
        }
        return new UpdateInfo(false, null, false);
    }

    /// <summary>单次请求：拿 latest 的 tag_name；超时 / 非 2xx / 坏 JSON / 没 tag_name 都返回 null（交给上层重试）。</summary>
    private static async Task<string?> TryFetchTagAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(AttemptTimeout);
            using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
            req.Headers.TryAddWithoutValidation("User-Agent", "DD2OutfitEditor");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            await using var body = await resp.Content.ReadAsStreamAsync(cts.Token);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: cts.Token);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("tag_name", out var tagEl)
                && tagEl.ValueKind == JsonValueKind.String)
            {
                var tag = tagEl.GetString();
                return string.IsNullOrWhiteSpace(tag) ? null : tag;
            }
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>tag（"2.1.0" / "v2.1.0"）是否比当前版本新；任一边解析不出数字就当「不是新版」。</summary>
    public static bool IsNewer(string? tag, string? current) => Compare(tag, current) > 0;

    /// <summary>显示用：去掉前导 v 与空白。</summary>
    public static string NormalizeTag(string tag) => tag.Trim().TrimStart('v', 'V');

    private static int Compare(string? a, string? b)
    {
        var x = Parse(a);
        var y = Parse(b);
        if (x == null || y == null) return 0;
        for (var i = 0; i < x.Length; i++)
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        return 0;
    }

    private static int[]? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var core = NormalizeTag(s).Split('-', '+')[0];
        var parts = core.Split('.');
        if (parts.Length < 1 || parts.Length > 4) return null;
        var nums = new int[4];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out nums[i]) || nums[i] < 0) return null;
        return nums;
    }
}

/// <summary>一次云端版本检查的结果：<c>Ok=false</c> 是超时/失败（<c>Latest</c> 为 null）。</summary>
public sealed record UpdateInfo(bool Ok, string? Latest, bool HasUpdate);
