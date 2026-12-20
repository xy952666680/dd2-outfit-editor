namespace DD2OutfitEditor.Core;

/// <summary>pak 里的一个条目：路径可能为空（pak v4 的未知条目），hash 是路径的 FNV 值。</summary>
public interface IPakEntry
{
    string? Path { get; }
    ulong PathHash { get; }
}

/// <summary>一只已打开的 pak。读字节只走它，不把第三方 pak 类型泄到调用方。</summary>
public interface IPakArchive : IDisposable
{
    string FilePath { get; }
    IReadOnlyList<IPakEntry> Entries { get; }
    void Read(IPakEntry entry, Stream destination);
}

/// <summary>
/// 打开 / 枚举 pak 的唯一入口：它是「第三方库怎么读 pak」这一件事的接缝。
/// 全仓只有一份实现（RslibPakArchive 那一套），换库时实现换掉、调用方一行不改。
/// </summary>
public interface IPakArchiveStore
{
    /// <param name="knownPaths">非空 = 只保留清单命中的条目（哈希 → 路径）；null/空 = 全部保留。</param>
    /// <param name="includeUnknowns">连没有路径的条目也收（探测清单外文件时用）。</param>
    IPakArchive Open(string pakPath, IReadOnlyDictionary<ulong, string>? knownPaths = null, bool includeUnknowns = false);

    /// <summary>pak 自带的 MANIFEST.TXT 里的完整路径表（拿不到就返回空表，不抛）。</summary>
    IReadOnlyList<string> ManifestPaths(string pakPath, Action<string>? log = null);

    /// <summary>路径 → pak 用的 hash（探测清单外文件时算候选用）。</summary>
    ulong HashOfPath(string path);
}
