using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>一条索引到的文件：pak 与条目都是接口类型，换 pak 实现不动这里。</summary>
public sealed record FileRef(string Name, string Path, string Kind, IPakArchive Pak, IPakEntry Entry);

/// <summary>
/// 游戏数据入口：直接把 re_chunk_000.pak 当文件系统用，
/// 不落盘、不调外部 exe。pak v4 里只有路径 hash，所以路径清单是必需的索引。
/// pak 的读取全部经 <see cref="IPakArchiveStore"/>（默认是 REE-Lib 那份实现）——
/// 这个类不再直接碰任何第三方 pak 类型。
/// </summary>
public sealed partial class GameFiles
{
    /// <summary>
    /// pak 读取的插座：默认 RslibPakArchiveStore（REE-Lib），测试 / 换库时注入别的实现。
    /// 注入点放在构造而不是每个方法参数上，是因为读 pak 的入口有四五处（Load / AllEntries /
    /// Read / ReadPath / ProbePath），逐处传参等于把同一个依赖散在调用链里。
    /// </summary>
    private readonly IPakArchiveStore _store;

    public GameFiles(IPakArchiveStore? store = null) => _store = store ?? RslibPakArchiveStore.Instance;

    [GeneratedRegex(@"/([a-z0-9_]+)\.(mesh|mdf2|tex|clsp|gpuc|chain|motlist|mot|pfb)\.\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex NameOfPath();

    public string? GameDir { get; private set; }
    public string? Error { get; private set; }
    public string[] PakPaths { get; private set; } = [];
    public int FileCount { get { lock (_lock) return _byKey.Count + _loose.Count; } }
    public int LooseCount { get { lock (_lock) return _loose.Count; } }
    public IEnumerable<string> MeshNames => AllNames("mesh");
    public IEnumerable<string> MdfNames => AllNames("mdf2");

    /// <summary>所有 motlist 资源名（动作集），给动作页签的「换动作集」下拉用。</summary>
    public IEnumerable<string> MotlistNames => AllNames("motlist");
    private string[] AllNames(string kind)
    {
        lock (_lock)
        {
            return _byKey.Values.Where(v => v.Kind == kind).Select(v => v.Name)
                .Concat(_loose.Keys.Where(k => k.kind == kind).Select(k => k.name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order()
                .ToArray();
        }
    }

    /// <summary>列出 pak 里路径含某个片段的条目（查文本/语言文件用）。
    /// 用已加载的 _paks：AllEntries() 是空路径表重读的，path 会丢。</summary>
    public IEnumerable<string> PathsLike(string q)
    {
        var res = new List<string>();
        lock (_lock)
        {
            foreach (var pak in _paks)
                foreach (var e in pak.Entries)
                {
                    if (string.IsNullOrEmpty(e.Path)) continue;
                    if (string.IsNullOrEmpty(q) || e.Path.Contains(q, StringComparison.OrdinalIgnoreCase))
                        res.Add(e.Path);
                }
        }
        res.Sort(StringComparer.OrdinalIgnoreCase);
        return res;
    }

    // 同名不同类（tops_012_bd_f.mesh / .mdf2）必须共存，所以 key 用 (name, kind)
    private readonly Dictionary<(string name, string kind), FileRef> _byKey = new();
    // 散文件（natives/ 目录，FMM 的 loose 模式）优先级最高
    private readonly Dictionary<(string name, string kind), string> _loose = new();

    // 同名多份的键（包里同一名字出现在不同目录）。mdf2 里这种冲突有 16 个，全是
    // Character/_kit/_equipment/... 与 Character/ch/ch28_000/... 的 900~903 系列；
    // 谁赢取决于 pak 条目顺序，所以这些键读之前要先问皮肤壳里写的是哪一份。
    private readonly HashSet<(string name, string kind)> _dupKeys = new();
    // 皮肤壳名 -> 壳的 pak 路径（Parts/<cat>/skin/<name>.pfb.<ver>）
    private readonly Dictionary<string, string> _shellPaths = new(StringComparer.OrdinalIgnoreCase);
    // 材质表名 -> 壳里写死的 mdf2 路径（null = 查过但没解析出路径）
    private readonly Dictionary<string, string?> _shellMdf = new(StringComparer.OrdinalIgnoreCase);

    // 导入的新资产目录（data/imports/<名字>，各自带 natives/ 子树）：与 loose 同级参与解析，
    // 少了这一层，编辑器里选的导入网格取不到字节 → 3D 不显示、材质也反查不出来
    private readonly List<string> _importRoots = new();

    /// <summary>当前索引里来自 data/imports 的键（重扫前先按它清理）。</summary>
    private readonly HashSet<(string name, string kind)> _importKeys = new();
    private readonly List<IPakArchive> _paks = [];
    private readonly HashSet<string> _versions = new() { "251211553", "260421070" };
    private readonly object _lock = new();


    /// <summary>
    /// 清单里没有的路径（旧清单 / DLC / 大小写不一致）：直接算 hash 去 pak 条目里找。
    /// mdf2 里写的路径带原始大小写，通常一试就中。
    /// </summary>
    public (byte[] data, string path)? ProbePath(string rel)
    {
        var clean = rel.Replace('\\', '/').Trim().TrimStart('/');
        if (clean.StartsWith("natives/", StringComparison.OrdinalIgnoreCase)) clean = clean[8..];
        if (!clean.StartsWith("stm/", StringComparison.OrdinalIgnoreCase)) clean = "stm/" + clean;

        var full = "natives/" + clean;
        var slash = full.LastIndexOf('/');
        var dir = full[..(slash + 1)];
        var file = full[(slash + 1)..];
        var stem = Regex.Replace(file, @"\.\d+$", "");            // 去掉 .251211553
        var bare = Regex.Replace(stem, @"\.(tex|mesh|mdf2)$", "", RegexOptions.IgnoreCase);

        var cands = new List<string>();
        foreach (var f in new[] { file, stem, bare })
        {
            cands.Add(dir + f);
            cands.Add(dir + f.ToLowerInvariant());
            cands.Add(dir + f.ToUpperInvariant());
        }
        // 版本号是路径 hash 的一部分：清单里出现过的版本都试一遍
        foreach (var ver in _versions)
        {
            cands.Add(dir + stem + "." + ver);
            cands.Add(dir + stem.ToLowerInvariant() + "." + ver);
            if (!stem.Contains(".tex", StringComparison.OrdinalIgnoreCase))
                cands.Add(dir + stem.ToLowerInvariant() + ".tex." + ver);
        }

        var cacheKey = clean + "|" + rel;
        lock (_lock)
        {
            if (_probeCache.TryGetValue(cacheKey, out var cached)) return cached;
            // 缓存有上限：/api/tex 这类外部可请求入口不能让它无限涨
            if (_probeCache.Count >= ProbeCacheMax) _probeCache.Clear();

            var all = AllEntries();
            foreach (var c in cands.Distinct())
            {
                ulong h;
                try { h = _store.HashOfPath(c); } catch { continue; }
                if (!all.TryGetValue(h, out var hit)) continue;
                using var ms = new MemoryStream();
                hit.pak.Read(hit.entry, ms);
                var res = ((byte[] data, string path)?)(ms.ToArray(), hit.entry.Path ?? c);
                _probeCache[cacheKey] = res;
                return res;
            }
            _probeCache[cacheKey] = null;
            return null;
        }
    }

    private const int ProbeCacheMax = 512;


    private Dictionary<ulong, (IPakArchive pak, IPakEntry entry)>? _allEntries;
    private readonly List<IPakArchive> _ownedExtra = [];
    private readonly Dictionary<string, (byte[] data, string path)?> _probeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 全量条目索引：Open(knownPaths) 会把不在清单里的条目丢掉，
    /// 所以探测"清单外文件"时必须重新打开一遍完整索引（只读头部，很快）。
    /// </summary>
    private Dictionary<ulong, (IPakArchive pak, IPakEntry entry)> AllEntries()
    {
        if (_allEntries != null) return _allEntries;
        lock (_lock)
        {
            if (_allEntries != null) return _allEntries;
            var map = new Dictionary<ulong, (IPakArchive, IPakEntry)>();
            foreach (var pakPath in PakPaths)
            {
                try
                {
                    // 空清单 + includeUnknowns：所有条目都留着（路径留空），只为了按 hash 反查
                    var p = _store.Open(pakPath, includeUnknowns: true);
                    _ownedExtra.Add(p);
                    foreach (var e in p.Entries)
                        if (e.PathHash != 0) map[e.PathHash] = (p, e);
                }
                catch (Exception ex) { AppPaths.Log("Full index failed " + Path.GetFileName(pakPath) + ": " + ex.Message); }
            }
            _allEntries = map;
            AppPaths.Log($"Full entry index: {map.Count} entries");
            return map;
        }
    }

    /// <summary>调试用：每个 pak 的条目数 / 已知路径数</summary>
    public IEnumerable<(string pak, int entries, int named)> PakStats()
    {
        lock (_lock)
        {
            foreach (var pak in _paks)
                yield return (Path.GetFileName(pak.FilePath), pak.Entries.Count,
                              pak.Entries.Count(e => e.Path != null));
        }
    }

    /// <summary>从 pak 里读一个文件到内存（线程安全）。</summary>
    public byte[]? Read(string name, string kind)
    {
        var key = (name.ToLowerInvariant(), kind);
        lock (_lock)
        {
            // 散文件索引可能指向刚被删掉/正在重写的路径（导入同名资产时就是这样）——
            // 读不到就往下走 pak，绝不扔异常把整次导入打断。
            if (_loose.TryGetValue(key, out var loosePath))
            {
                try { if (File.Exists(loosePath)) return File.ReadAllBytes(loosePath); }
                catch (IOException) { AppPaths.Log($"loose read failed: {loosePath}"); }
            }
            // 同名多份的 mdf2：皮肤壳里写的是哪一份就读哪一份（壳缺失时 _byKey 里已是 _kit 那份）
            if (kind == "mdf2" && _dupKeys.Contains(key))
            {
                var viaShell = ShellMdfPath(name);
                if (viaShell != null)
                {
                    var b = ReadPath(viaShell);
                    if (b != null) return b;
                }
            }
            if (!_byKey.TryGetValue(key, out var fr)) return null;
            using var ms = new MemoryStream();
            fr.Pak.Read(fr.Entry, ms);
            return ms.ToArray();
        }
    }

    /// <summary>按 pak 内的完整路径读原始字节（不依赖 name/kind 索引；pfb 这类同名多份的文件只能这么读）。</summary>
    public byte[]? ReadPath(string path)
    {
        var norm = path.Replace('\\', '/').ToLowerInvariant();
        lock (_lock)
        {
            foreach (var pak in _paks)
                foreach (var e in pak.Entries)
                {
                    if (string.IsNullOrEmpty(e.Path)) continue;
                    if (!string.Equals(e.Path.Replace('\\', '/'), norm, StringComparison.OrdinalIgnoreCase)) continue;
                    using var ms = new MemoryStream();
                    pak.Read(e, ms);
                    return ms.ToArray();
                }
        }
        return null;
    }

    /// <summary>条目在 pak 里的原始路径（ReeLib 靠它取文件版本号）。</summary>
    public string? PathOf(string name, string kind)
    {
        lock (_lock)
        {
            if (_loose.TryGetValue((name.ToLowerInvariant(), kind), out var loosePath)) return loosePath;
            // 与 Read 同一规则：返回的路径必须就是 Read 给出的那些字节的来源（下游靠它取版本号）
            if (kind == "mdf2" && _dupKeys.Contains((name.ToLowerInvariant(), kind)))
            {
                var p = ShellMdfPath(name);
                if (p != null) return p;
            }
            return _byKey.TryGetValue((name.ToLowerInvariant(), kind), out var fr) ? fr.Path : null;
        }
    }

    /// <summary>
    /// 材质表名 -> 皮肤壳里写死的 mdf2 路径。没有壳 / 壳里没写路径就返回 null（调用方退回 _byKey）。
    /// 只在 <c>lock (_lock)</c> 里调用（Read / PathOf 已在锁内；lock 可重入）。
    /// </summary>
    private string? ShellMdfPath(string mdfName)
    {
        // ContainsKey 区分「查过但没有」——否则每次 Read 都会重读一次壳
        if (_shellMdf.TryGetValue(mdfName, out var cached)) return cached;

        string? found = null;
        if (_shellPaths.TryGetValue(mdfName, out var shellPath))
        {
            var bytes = ReadPath(shellPath);
            // 壳里那条是 `Character/_kit/.../x.mdf2`（无 natives/ 前缀、无版本号），
            // pak 里是 `natives/STM/.../x.mdf2.51`——必须换成真实条目路径，
            // 否则 PathOf 拿不到版本号，MdfFile 解析必炸（且和 Read 的字节不同源）。
            if (bytes != null && PartShells.MdfPathInShell(bytes) is { } rel)
                found = RealMdfEntryPath(rel);
        }

        _shellMdf[mdfName] = found;
        if (found != null) AppPaths.Log($"mdf via shell: {mdfName} -> {found}");
        return found;
    }

    /// <summary>
    /// 把壳里的相对路径（`Character/_kit/.../x.mdf2`）换成 pak 条目的完整路径（`natives/STM/...x.mdf2.51`）。
    /// 比的是「去掉 natives/STM 前缀、去掉版本号」之后的整段，所以只有同一目录下的那一份会命中。
    /// </summary>
    private string? RealMdfEntryPath(string rel)
    {
        var want = rel.Replace('\\', '/').TrimStart('/');
        if (want.StartsWith("natives/", StringComparison.OrdinalIgnoreCase)) want = want[8..];
        if (want.StartsWith("stm/", StringComparison.OrdinalIgnoreCase)) want = want[4..];

        foreach (var pak in _paks)
            foreach (var e in pak.Entries)
            {
                if (string.IsNullOrEmpty(e.Path)) continue;
                var p = e.Path.Replace('\\', '/');
                var i = p.IndexOf("natives/", StringComparison.OrdinalIgnoreCase);
                var body = i >= 0 ? p[(i + 8)..] : p;
                if (body.StartsWith("stm/", StringComparison.OrdinalIgnoreCase)) body = body[4..];
                var dot = body.LastIndexOf('.');
                if (dot <= 0) continue;
                if (!string.Equals(body[..dot], want, StringComparison.OrdinalIgnoreCase)) continue;
                return e.Path;
            }
        return null;
    }

    /// <summary>这个文件最终来自哪个 pak（判断 mod 有没有覆盖到）。</summary>
    public string? SourceOf(string name, string kind)
    {
        lock (_lock)
        {
            var k = (name.ToLowerInvariant(), kind);
            if (_loose.ContainsKey(k)) return "natives (loose)";
            return _byKey.TryGetValue(k, out var fr) ? Path.GetFileName(fr.Pak.FilePath) : null;
        }
    }

    public bool Has(string name, string kind)
    {
        lock (_lock)
        {
            var k = (name.ToLowerInvariant(), kind);
            return _loose.ContainsKey(k) || _byKey.ContainsKey(k);
        }
    }

    public (string name, string kind)? Resolve(string name)
    {
        lock (_lock)
        {
            var k = name.ToLowerInvariant();
            if (_byKey.TryGetValue((k, "mesh"), out var m)) return (m.Name, m.Kind);
            if (_byKey.TryGetValue((k, "mdf2"), out var d)) return (d.Name, d.Kind);
            return null;
        }
    }

    public void CloseAll()
    {
        lock (_lock)
        {
            foreach (var p in _paks) ClosePak(p);
            _paks.Clear();
            foreach (var p in _ownedExtra) ClosePak(p);
            _ownedExtra.Clear();
            _allEntries = null;
            _probeCache.Clear();
            _loose.Clear();
            _byKey.Clear();
            _dupKeys.Clear();
            _shellPaths.Clear();
            _shellMdf.Clear();
            _versions.Clear();
            _versions.Add("251211553");
            _versions.Add("260421070");
            PakPaths = [];
        }
    }

    /// <summary>关掉一只 pak：接口只承诺 IDisposable，实现自己吞异常（关不掉不该打断整次重载）。</summary>
    private static void ClosePak(IPakArchive pak)
    {
        try { pak.Dispose(); } catch { }
    }

    /// <summary>载入游戏目录：定位 pak、按清单建索引。返回文件数。</summary>
    public int Load(string gameDir, bool includeMods = false, Action<string>? progress = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        CloseAll();
        Error = null;
        GameDir = gameDir;

        var paks = EnumeratePaks(gameDir, includeMods).ToArray();

        if (paks.Length == 0)
        {
            Error = "目录里没找到 re_chunk_*.pak：" + gameDir;
            return 0;
        }

        PathListPresent = false;
        PathListSource = null;

        // 1) 路径清单 -> hash 表（pak v4 只存 hash）
        var expected = new Dictionary<ulong, string>();
        foreach (var listFile in ListFiles(gameDir))
        {
            PathListPresent = true;
            PathListSource = Path.GetFileName(listFile);
            AppPaths.Log("Path list: " + PathListSource + (listFile.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? " (gzip)" : ""));
            progress?.Invoke("Reading path list " + Path.GetFileName(listFile));
            using var reader = OpenList(listFile);
            var listLines = 0;
            while (reader.ReadLine() is { } raw)
            {
                if (raw.Length > 4) listLines++;
                var p = raw.Trim().Replace('\\', '/');
                if (p.Length < 4) continue;
                var m = NameOfPath().Match(p);
                if (!m.Success) continue;
                expected.TryAdd(_store.HashOfPath(p), p);
                // 包里真实路径有些是 "Character/..."（大写 C），清单是小写——hash 不同，补一份变体
                if (p.StartsWith("natives/stm/character/", StringComparison.OrdinalIgnoreCase))
                {
                    var cap = "natives/stm/Character/" + p["natives/stm/character/".Length..];
                    expected.TryAdd(_store.HashOfPath(cap), cap);
                }
                var dot = p.LastIndexOf('.');
                if (dot > 0 && dot < p.Length - 1 && p.LastIndexOf('.', dot - 1) > 0)
                    _versions.Add(p[(dot + 1)..]);
            }
        }
        progress?.Invoke($"Path list: {expected.Count} paths");

        // 1.5) 从每个 pak 的 __MANIFEST/MANIFEST.TXT 里补路径：
        //      DLC 包和 mod 包里的资产不在我们的静态清单里，但包里自带全路径表
        var fromManifest = 0;
        foreach (var pakPath in paks)
        {
            foreach (var path in _store.ManifestPaths(pakPath, progress))
            {
                var p = path.Replace('\\', '/');
                if (!NameOfPath().IsMatch(p)) continue;
                if (expected.TryAdd(_store.HashOfPath(p), p)) fromManifest++;
            }
        }
        if (fromManifest > 0) progress?.Invoke($"Supplemented {fromManifest} paths from pak manifests (DLC / mod)");

        // 2) 打开 pak，只保留清单命中的条目
        var added = 0;
        lock (_lock)
        {
            foreach (var pakPath in paks)
            {
                progress?.Invoke("Opening " + Path.GetFileName(pakPath));
                // 清单命中的条目才留（不带 includeUnknowns：无路径的条目在这里没有用）
                var pak = _store.Open(pakPath, expected);
                _paks.Add(pak);

                foreach (var entry in pak.Entries)
                {
                    if (entry.Path == null) continue;
                    var m = NameOfPath().Match(entry.Path);
                    if (!m.Success) continue;
                    var name = m.Groups[1].Value.ToLowerInvariant();
                    var kind = m.Groups[2].Value.ToLowerInvariant();
                    var key = (name, kind);
                    var cur = new FileRef(name, entry.Path, kind, pak, entry);
                    // 同名多份：登记成「有冲突」，胜者按 streaming 优先（贴图高清版，游戏的 High 档用它），其余按 _kit 优先（壳缺失时的第二层兜底）
                    if (_byKey.TryGetValue(key, out var prev)
                        && !string.Equals(prev.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        _dupKeys.Add(key);
                        var keep = PickDupWinner(kind, prev.Path, entry.Path);
                        _byKey[key] = string.Equals(keep, prev.Path, StringComparison.OrdinalIgnoreCase) ? prev : cur;
                    }
                    else _byKey[key] = cur;
                    added++;
                    // 皮肤壳（Parts/<cat>/skin/<name>.pfb.<ver>）：后写覆盖，与 pak 顺序 / 游戏一致。
                    // 判据用 entry.Path，不能用 name——壳名不等于文件名，也不能按名字前缀猜分类。
                    if (PartShells.IsSkinShellPath(entry.Path, out var shellName))
                        _shellPaths[shellName] = entry.Path;
                }
            }
            PakPaths = paks;
        }

        // 3) 散文件覆盖：natives/ 下的文件优先级最高（FMM loose 模式）
        lock (_lock) _loose.Clear();   // 关掉 MOD 时必须清掉上一次的散文件
        var looseCount = includeMods ? ScanLoose(gameDir, progress) : 0;
        RescanImports();   // loose 刚被清过，导入的新资产要在这一轮重新并进去

        AppPaths.Log($"Index done: {_byKey.Count} unique files ({added} entries) / {paks.Length} paks / loose {looseCount} / {sw.ElapsedMilliseconds}ms");
        return _byKey.Count;
    }

    /// <summary>
    /// 同名多份的胜者（pak 扫描顺序不定，必须显式裁决）：
    /// 贴图（kind == "tex"）有 <c>streaming/</c> 那份就用它——那是高清版（如 537 ALBD 128×256 vs 512×1024），
    /// 游戏的 High 档（config.ini 的 TextureQuality / StreamingTextureQuality）用的就是它；
    /// 其余情况沿用 <see cref="PartShells.PreferKitOverCh"/>（_kit 优先于 ch）。
    /// </summary>
    private static string PickDupWinner(string kind, string a, string b)
    {
        if (kind == "tex")
        {
            var aS = a.Contains("streaming/", StringComparison.OrdinalIgnoreCase);
            var bS = b.Contains("streaming/", StringComparison.OrdinalIgnoreCase);
            if (aS != bS) return aS ? a : b;
        }
        return PartShells.PreferKitOverCh(a, b);
    }

    /// <summary>
    /// pak 加载顺序（后面覆盖前面，跟游戏一致）：
    /// 1. 根目录 re_chunk_000.pak + patch_*
    /// 2. dlc/re_dlc_*.pak
    /// 3. pak_mods/*.pak（FMM 按文件名顺序，x0000 在前）
    /// </summary>
    public static IEnumerable<string> EnumeratePaks(string gameDir, bool includeMods = true)
    {
        if (!Directory.Exists(gameDir)) yield break;

        foreach (var p in Directory.GetFiles(gameDir, "re_chunk_*.pak")
                     .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            yield return p;

        var dlc = Path.Combine(gameDir, "dlc");
        if (Directory.Exists(dlc))
            foreach (var p in Directory.GetFiles(dlc, "*.pak").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                yield return p;

        if (!includeMods) yield break;   // 关掉 MOD 时只读原版 + DLC

        var mods = Path.Combine(gameDir, "pak_mods");
        if (Directory.Exists(mods))
            foreach (var p in Directory.GetFiles(mods, "*.pak").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                yield return p;
    }

    /// <summary>
    /// 登记导入资产的根目录（每个目录下有 <c>natives/</c> 子树，结构与 pak 内一致）。
    /// 名字沿用 loose 的索引键，所以 /api/mesh、/api/mdf、材质反查、gid 全都能读到。
    /// </summary>
    public void SetImportRoots(IEnumerable<string> roots)
    {
        lock (_lock)
        {
            _importRoots.Clear();
            _importRoots.AddRange(roots);
        }
        RescanImports();
    }

    /// <summary>
    /// 把 data/imports 下的资产并进散文件索引。**先摘掉上一次的导入条目再加**——
    /// 只加不删的话，用户删掉资产后名字仍然「被占用」，自动挑号会一直往上跳。
    /// </summary>
    public int RescanImports()
    {
        var added = 0;
        lock (_lock)
        {
            foreach (var key in _importKeys) _loose.Remove(key);
            _importKeys.Clear();

            foreach (var root in _importRoots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    var p = file.Replace('\\', '/');
                    var m = NameOfPath().Match(p);
                    if (!m.Success) continue;
                    var key = (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.ToLowerInvariant());
                    _loose[key] = file;
                    _importKeys.Add(key);
                    added++;
                }
            }
        }
        if (added > 0) AppPaths.Log($"Import files: {added} (indexed from {_importRoots.Count} asset dirs)");
        return added;
    }

    /// <summary>扫 natives/ 目录里的散文件（FMM 的 loose 模式），它们覆盖 pak。</summary>
    private int ScanLoose(string gameDir, Action<string>? log)
    {
        var loose = new Dictionary<(string name, string kind), string>();
        var natives = Path.Combine(gameDir, "natives");
        if (!Directory.Exists(natives))
        {
            lock (_lock) _loose.Clear();
            return 0;
        }

        var n = 0;
        foreach (var file in Directory.EnumerateFiles(natives, "*", SearchOption.AllDirectories))
        {
            var p = file.Replace('\\', '/');
            var m = NameOfPath().Match(p);
            if (!m.Success) continue;
            loose[(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.ToLowerInvariant())] = file;
            n++;
        }
        lock (_lock)
        {
            _loose.Clear();
            foreach (var (key, value) in loose) _loose[key] = value;
        }
        if (n > 0) log?.Invoke($"Loose files: {n} (override pak)");
        return n;
    }

    /// <summary>
    /// 导出「全部 pak 的 MANIFEST 路径表」，用于生成内置 res/paths/dd2.list.gz。
    /// 只在开发期用 CLI `--dump-paths` 调，正常启动不走这里。
    /// </summary>
    public static IEnumerable<string> DumpManifestPaths(string gameDir, Action<string>? log = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pak in Directory.EnumerateFiles(gameDir, "*.pak", SearchOption.AllDirectories).OrderBy(x => x))
        {
            log?.Invoke("Reading manifest: " + Path.GetFileName(pak));
            // 这个 CLI 工具没有实例（开发期一次性 dump），所以直接问默认实现要 manifest 表
            foreach (var line in RslibPakArchiveStore.Instance.ManifestPaths(pak, log))
                if (seen.Add(line.Replace('\\', '/'))) yield return line.Replace('\\', '/');
        }
    }

    /// <summary>
    /// 路径清单来源，按优先级：
    /// 1) 用户/联网更新过的 data/dd2.list
    /// 2) 游戏目录下的 dd2.list
    /// 3) 内置 res/paths/dd2.list[.gz]（打包自带，省 26MB）
    /// 4) 内置 res/paths/*.list（部位/贴图小清单）
    /// </summary>
    /// <summary>这次索引有没有找到任何路径清单（没有就识别不了文件名，要给用户提示）。</summary>
    public bool PathListPresent { get; private set; }

    /// <summary>实际用到的清单文件名，诊断/提示用。</summary>
    public string? PathListSource { get; private set; }

    private static IEnumerable<string> ListFiles(string gameDir)
    {
        foreach (var f in new[] { Path.Combine(AppPaths.DataDir, "dd2.list"), Path.Combine(gameDir, "dd2.list") })
            if (File.Exists(f)) { yield return f; yield break; }

        var builtin = Path.Combine(AppPaths.PathListDir, "dd2.list");
        if (File.Exists(builtin)) { yield return builtin; yield break; }
        var builtinGz = builtin + ".gz";
        if (File.Exists(builtinGz)) { yield return builtinGz; yield break; }

        if (Directory.Exists(AppPaths.PathListDir))
            foreach (var f in Directory.GetFiles(AppPaths.PathListDir, "*.list").OrderBy(x => x))
                yield return f;
    }

    /// <summary>清单可能是 .gz，统一按文本流打开（解压在 <see cref="BundledGz"/> 里，全仓只有那份实现）。</summary>
    private static StreamReader OpenList(string path) => BundledGz.OpenText(path);

    /// <summary>自动找游戏目录：settings 里的优先，其次常见 Steam 路径。</summary>
    public static IEnumerable<string> DetectGameDirs(string? fromSettings)
    {
        if (!string.IsNullOrWhiteSpace(fromSettings)) yield return fromSettings!;
        foreach (var drive in new[] { "D", "E", "C", "F", "G" })
        {
            yield return $@"{drive}:\Games\steamapps\common\Dragons Dogma 2";
            yield return $@"{drive}:\SteamLibrary\steamapps\common\Dragons Dogma 2";
            yield return $@"{drive}:\Program Files (x86)\Steam\steamapps\common\Dragons Dogma 2";
        }
    }
}
