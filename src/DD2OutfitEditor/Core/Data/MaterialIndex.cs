using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 材质反查索引：材质名 -> 哪些 mdf2 里有它。
/// 网格自带 MaterialNames，mdf2 自带 materialName 列表，两边同名即可精确匹配，
/// 不再靠文件名前缀猜（REE 的查看器就是这么猜错的）。
/// </summary>
public sealed class MaterialIndex
{
    private readonly Dictionary<string, HashSet<string>> _byMaterial = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> _byMdf = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public bool Ready { get; private set; }
    public string? Error { get; private set; }
    public int MdfCount => _byMdf.Count;
    public int MaterialCount => _byMaterial.Count;

    private string CacheFile => Path.Combine(AppPaths.DataDir, "material-index.json");


    /// <summary>
    /// 清空内存表（下次 Build 会重新建）。**不删缓存文件**：缓存的有效性由 Build 里的 sig
    /// （mdf 数 + pak 文件名）判，删掉就等于每次启动都重扫 12876 个 mdf2（3.3 秒）。
    /// 真要强制重建走 `Build(force: true)`。
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _byMaterial.Clear();
            _byMdf.Clear();
            Ready = false;
            Error = null;
        }
    }

    /// <summary>某个网格的材质名被哪些 mdf2 覆盖（按命中数排序）。</summary>
    public List<(string mdf2, int hit, int total)> Rank(IEnumerable<string> meshMaterials)
    {
        var mats = meshMaterials.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var score = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var m in mats)
            {
                if (!_byMaterial.TryGetValue(m, out var set)) continue;
                foreach (var mdf in set) score[mdf] = score.GetValueOrDefault(mdf) + 1;
            }
        }
        return score.Select(kv => (kv.Key, kv.Value, mats.Length))
                    .OrderByDescending(x => x.Value)
                    .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                    .ToList();
    }

    public string[] MaterialsOf(string mdf2)
    {
        lock (_lock) return _byMdf.TryGetValue(mdf2, out var a) ? a : [];
    }

    /// <summary>建立索引：优先读缓存，缓存对不上才重新扫全部 mdf2。</summary>
    public void Build(GameFiles files, bool force = false, Action<string>? log = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // 签名里带一个「解析规则版本」：同名 mdf2 现在按皮肤壳里的路径裁决（GameFiles.ShellMdfPath），
        // 名字集合和 pak 文件名都没变，但那 16 个键指向的内容变了 —— 不带版本号就会一直吃旧缓存，
        // 候选 / hit 数停在被 ch28_000 那份盖掉的结果上。改解析规则时递增这个数。
        const string ResolveVersion = "v2";
        var signature = ResolveVersion + "@" + files.MdfNames.Count() + "@" + string.Join(",", files.PakPaths.Select(Path.GetFileName));

        if (!force && TryLoadCache(signature, log))
        {
            Ready = true;
            log?.Invoke($"Material index (cached): {MdfCount} mdf2 / {MaterialCount} material names / {sw.ElapsedMilliseconds}ms");
            return;
        }

        var cache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var names = files.MdfNames.ToArray();
        var done = 0;

        foreach (var mdf in names)
        {
            try
            {
                var bytes = files.Read(mdf, "mdf2");
                if (bytes == null) continue;
                var data = MdfReader.Export(mdf, bytes, files.PathOf(mdf, "mdf2")!);
                var mats = data.materials.Select(m => m.name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (mats.Length == 0) continue;
                cache[mdf] = mats;
            }
            catch (Exception e)
            {
                AppPaths.Log($"Material index skipped {mdf}: {e.Message}");
            }

            if (++done % 200 == 0) log?.Invoke($"Material index {done}/{names.Length}");
        }

        lock (_lock)
        {
            _byMaterial.Clear();
            _byMdf.Clear();
            foreach (var (mdf, mats) in cache)
            {
                _byMdf[mdf] = mats;
                foreach (var m in mats)
                {
                    if (!_byMaterial.TryGetValue(m, out var set))
                        _byMaterial[m] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(mdf);
                }
            }
            Ready = true;
        }

        SaveCache(signature, cache);
        log?.Invoke($"Material index: {MdfCount} mdf2 / {MaterialCount} material names / {sw.ElapsedMilliseconds}ms");
    }

    private bool TryLoadCache(string signature, Action<string>? log)
    {
        try
        {
            if (!File.Exists(CacheFile)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(CacheFile));
            var root = doc.RootElement;
            if (root.GetProperty("sig").GetString() != signature) return false;
            var map = root.GetProperty("map");
            lock (_lock)
            {
                _byMaterial.Clear();
                _byMdf.Clear();
                foreach (var kv in map.EnumerateObject())
                {
                    var mats = kv.Value.EnumerateArray().Select(x => x.GetString()!).ToArray();
                    _byMdf[kv.Name] = mats;
                    foreach (var m in mats)
                    {
                        if (!_byMaterial.TryGetValue(m, out var set))
                            _byMaterial[m] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        set.Add(kv.Name);
                    }
                }
            }
            return _byMdf.Count > 0;
        }
        catch (Exception e)
        {
            log?.Invoke("Material index cache read failed: " + e.Message);
            return false;
        }
    }

    private void SaveCache(string signature, Dictionary<string, string[]> map)
    {
        try
        {
            var obj = new { sig = signature, map };
            File.WriteAllText(CacheFile, JsonSerializer.Serialize(obj));
        }
        catch (Exception e)
        {
            AppPaths.Log("Material index cache write failed: " + e.Message);
        }
    }
}
