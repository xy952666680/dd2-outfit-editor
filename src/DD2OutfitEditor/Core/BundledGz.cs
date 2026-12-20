using System.IO.Compression;
using System.Text;

namespace DD2OutfitEditor.Core;

/// <summary>解压结果：<see cref="Extracted"/> = 刚解压并落盘；<see cref="Ready"/> = 调用结束后目标文件可用。</summary>
public readonly record struct GzExtractResult(bool Extracted, bool Ready);

/// <summary>
/// 随包 .gz 的唯一读法。两种用法，不是一个逻辑合并成一条：
/// <list type="bullet">
/// <item><see cref="OpenText"/>：每次启动现解、不落盘（路径清单，解一次 16 ms）；</item>
/// <item><see cref="EnsureExtracted"/>：解一次落到 data/ 留着（RSZ 类型库 49 MB，秒级）。</item>
/// </list>
/// 为什么收成一处：这两段原先各写了一遍 GZipStream，第二处还手写了临时文件；
/// 以后改解压参数 / 缓冲 / 编码只改这里（<c>A17-bundled-gz</c> 守着）。
/// </summary>
public static class BundledGz
{
    /// <summary>按 UTF-8 文本打开；<c>.gz</c> 自动解压，其余格式当普通文本。调用方负责 Dispose。</summary>
    public static StreamReader OpenText(string path)
    {
        var fs = File.OpenRead(path);
        if (!path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return new StreamReader(fs, Encoding.UTF8);
        return new StreamReader(new GZipStream(fs, CompressionMode.Decompress), Encoding.UTF8);
    }

    /// <summary>
    /// 目标已 <paramref name="isReady"/> 就直接用（不重解）；否则从 gz 解到同目录临时文件再原子改名。
    /// 解完必须再用 isReady 复验——真正的「什么算可用」由调用方定义（类型库那边是 LooksValid）。
    /// 失败不抛：删临时文件、返回 (false,false)。
    /// </summary>
    public static GzExtractResult EnsureExtracted(string gzPath, string target, Func<string, bool> isReady)
    {
        // 先看目标：已可用就不碰 gz（类型库那份 49 MB，重解是秒级浪费）
        if (isReady(target)) return new GzExtractResult(Extracted: false, Ready: true);
        if (!File.Exists(gzPath)) return new GzExtractResult(Extracted: false, Ready: false);

        // 解压到同目录临时文件再改名：中途被打断不会留下半份文件被当成缓存
        var temp = AtomicFile.TempPathOf(target);
        try
        {
            using (var src = File.OpenRead(gzPath))
            using (var gzip = new GZipStream(src, CompressionMode.Decompress))
            using (var dst = File.Create(temp))
                gzip.CopyTo(dst, 1 << 20);   // 1 MB 缓冲：49 MB 类型库不先攒成 byte[]
            AtomicFile.Commit(temp, target);
            return new GzExtractResult(Extracted: true, Ready: isReady(target));
        }
        catch (Exception e)
        {
            // 失败不抛给调用方：清掉半截临时文件，报「没解出来、也不可用」
            AtomicFile.Discard(temp);
            AppPaths.Log($"gz extract failed: {gzPath} ({e.GetType().Name}: {e.Message})");
            return new GzExtractResult(Extracted: false, Ready: false);
        }
    }
}
