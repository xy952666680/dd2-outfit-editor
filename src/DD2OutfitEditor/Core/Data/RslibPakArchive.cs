using ReeLib;
using ReeLib.Pak;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 唯一一份 pak 读取实现：全仓只有这个文件碰第三方 pak 类型（A16-pak-archive 守着）。
///
/// 为什么要这一层：pak 读取原本直接铺在 GameFiles 里，换库 / 换版本就得动调用方。
/// 现在 GameFiles 只认 IPakArchiveStore，这里的四个类型（Pak 文件 / 条目 / 读取器 / 工具）
/// 全部停在这一层——外面拿到的只有 IPakArchive 与 IPakEntry。
/// 这里逐行照搬原实现，只做类型适配，不改任何读取语义（条目数、named 数、读出的字节必须一致）。
/// </summary>
public sealed class RslibPakArchiveStore : IPakArchiveStore
{
    /// <summary>无状态，可以全仓共用一份（调用方不必自己 new，也不需要 DI 容器）。</summary>
    public static readonly RslibPakArchiveStore Instance = new();

    public IPakArchive Open(string pakPath, IReadOnlyDictionary<ulong, string>? knownPaths = null, bool includeUnknowns = false)
    {
        var pak = new PakFile { filepath = pakPath };
        // 顺序照原实现：先定 IncludeUnknowns，再 ReadContents（后者按这个开关决定丢不丢无路径条目）
        if (includeUnknowns) pak.IncludeUnknowns = true;

        // 调用方传进来的通常就是那张 Dictionary（GameFiles 的清单）：原样递下去，不复制。
        // 复制一份会多占几十万条，且万一 ReadContents 会回写路径表，语义也变了。
        // 空表**每次现造**、不做静态共享：原实现就是每只 pak 一张新表，
        // 万一库会往里塞路径，共享一张表会让后开的 pak 看到前面那只的清单。
        var known = knownPaths as Dictionary<ulong, string>
                    ?? (knownPaths == null ? new Dictionary<ulong, string>() : new Dictionary<ulong, string>(knownPaths));

        pak.ReadContents(pakPath, known);
        return new RslibPakArchive(pak);
    }

    /// <summary>
    /// 读 pak 自带的 MANIFEST.TXT：DLC / mod 包的资产不在静态清单里，但包里自带全路径表。
    /// 原实现就在这里，逐行搬——找不到 manifest 是常态（原版小包），所以失败只记一条日志。
    /// </summary>
    public IReadOnlyList<string> ManifestPaths(string pakPath, Action<string>? log = null)
    {
        List<string> lines = new();
        try
        {
            var reader = new PakReader { PakFilePriority = [pakPath], EnableConsoleLogging = false };
            reader.AddFiles(PakUtils.ManifestFilepath);
            foreach (var (_, stream) in reader.FindFiles())
            {
                using var sr = new StreamReader(stream, System.Text.Encoding.UTF8);
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    line = line.Trim();
                    // 短行是 manifest 的表头 / 空行，不是路径
                    if (line.Length > 8) lines.Add(line);
                }
            }
        }
        catch (Exception e)
        {
            log?.Invoke("Manifest read failed " + Path.GetFileName(pakPath) + ": " + e.Message);
        }
        return lines;
    }

    /// <summary>路径 → pak 用的 hash。只有库知道算法，所以调用方一律问这里，别自己算一份。</summary>
    public ulong HashOfPath(string path) => PakUtils.GetFilepathHash(path);
}

/// <summary>一只已打开的 pak：把第三方条目包成 IPakEntry，读字节时再拆回去。</summary>
internal sealed class RslibPakArchive : IPakArchive
{
    private readonly PakFile _pak;

    /// <summary>
    /// 适配器在构造时建一次就缓存：GameFiles 会反复枚举 Entries（PakStats / PathsLike / ReadPath），
    /// 每次现包一遍等于给十万级条目白造对象。
    /// </summary>
    private readonly List<IPakEntry> _entries;

    public RslibPakArchive(PakFile pak)
    {
        _pak = pak;
        _entries = new List<IPakEntry>(pak.Entries.Count);
        foreach (var e in pak.Entries) _entries.Add(new RslibPakEntry(e));
    }

    public string FilePath => _pak.filepath;

    public IReadOnlyList<IPakEntry> Entries => _entries;

    public void Read(IPakEntry entry, Stream destination) => _pak.Read(Unwrap(entry), destination);

    private static PakEntry Unwrap(IPakEntry entry) => ((RslibPakEntry)entry).Inner;

    /// <summary>关掉底层句柄。关不掉（句柄已释放 / 文件被换）不该打断整次重载，所以就地吞掉。</summary>
    public void Dispose()
    {
        try { _pak.Close(); } catch { }
    }

    /// <summary>第三方条目 → 接口条目的唯一适配点（Path / PathHash 原样透传）。</summary>
    private sealed class RslibPakEntry(PakEntry inner) : IPakEntry
    {
        public PakEntry Inner { get; } = inner;
        public string? Path => Inner.path;
        public ulong PathHash => Inner.pathHash;
    }
}
