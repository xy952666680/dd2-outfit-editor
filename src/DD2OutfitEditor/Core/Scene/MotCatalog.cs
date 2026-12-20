using System.Collections.Concurrent;

namespace DD2OutfitEditor.Core;


/// <summary>
/// 动作列表（metadata）缓存：只读 motlist 的 Motion 列表，不预取轨道。
/// UI 用它填列表；播放时才由 JS 单独拉一条 clip（/api/mot?name=&amp;motion=）。
/// </summary>
public sealed class MotCatalog
{
    private readonly AppHost _host;
    private readonly ConcurrentDictionary<string, MotListJson> _cache = new(StringComparer.Ordinal);

    public MotCatalog(AppHost host) => _host = host;

    public MotListJson Load(string name)
    {
        var key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return new MotListJson(string.Empty, "motlist", [], "empty_name");
        if (_cache.TryGetValue(key, out var cached)) return cached;

        var bytes = _host.Files.Read(key, "motlist");
        if (bytes == null) return new MotListJson(key, "motlist", [], "motlist_not_found");

        var path = _host.Files.PathOf(key, "motlist") ?? key;
        var list = MotReader.ReadMotlist(key, bytes, path);
        if (list.error == null) _cache[key] = list;
        return list;
    }

    public void Clear() => _cache.Clear();

    private readonly ConcurrentDictionary<string, Dictionary<int, double>> _ampCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 每条 motion 的「四肢最大偏离 T-pose 角度」（度）。列表里的「静态」标记靠它：
    /// 四肢就停在 T-pose（≈0°）说明这动作游戏里不会单独播，多半是局部/叠加层。
    /// 按 motlist + 性别缓存，第二次打开列表直接命中。
    /// </summary>
    public IReadOnlyDictionary<int, double> Amps(string name, string? gender)
    {
        var key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return new Dictionary<int, double>();
        var cacheKey = key + "|" + (string.Equals(gender, "M", StringComparison.OrdinalIgnoreCase) ? "M" : "F");
        if (_ampCache.TryGetValue(cacheKey, out var cached)) return cached;

        var amps = new Dictionary<int, double>();
        var bytes = _host.Files.Read(key, "motlist");
        if (bytes != null)
        {
            var path = _host.Files.PathOf(key, "motlist") ?? key;
            try
            {
                var rest = RestPose.Quats(_host, gender);
                amps = MotReader.ReadMotlistRestDeviation(key, bytes, path, rest);
            }
            catch (Exception e)
            {
                AppPaths.Log("MotCatalog.Amps failed: " + e.Message);
            }
        }
        _ampCache[cacheKey] = amps;
        return amps;
    }

    private readonly ConcurrentDictionary<string, (int Hit, int Total, string[] Missing)> _compatCache = new(StringComparer.Ordinal);

    /// <summary>
    /// 某条 motion 与目标骨架（T-pose 骨名表）的兼容度：绑不上的骨越多越说明不是人形动作集。
    /// 只解析这一条 motion，选一下就出结果，不用先播放。
    /// </summary>
    public (int Hit, int Total, string[] Missing) Compat(string name, int motion, string? gender)
    {
        var key = (name ?? "").Trim();
        if (key.Length == 0) return (0, 0, []);
        var ck = key + "|" + motion + "|" + (string.Equals(gender, "M", StringComparison.OrdinalIgnoreCase) ? "M" : "F");
        if (_compatCache.TryGetValue(ck, out var cached)) return cached;

        var result = (0, 0, Array.Empty<string>());
        try
        {
            var bytes = _host.Files.Read(key, "motlist");
            if (bytes != null)
            {
                var path = _host.Files.PathOf(key, "motlist") ?? key;
                var clip = MotReader.ReadMotlistClip(key, bytes, path, motion);
                if (clip.error == null) result = MotReader.Coverage(clip, RestPose.Quats(_host, gender));
            }
        }
        catch (Exception e)
        {
            AppPaths.Log("MotCatalog.Compat failed: " + e.Message);
        }
        _compatCache[ck] = result;
        return result;
    }
}
