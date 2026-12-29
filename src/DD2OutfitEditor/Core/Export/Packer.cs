using System.IO.Compression;
using System.Text;

namespace DD2OutfitEditor.Core;

public sealed record PackFile(string folder, string path, string content);

/// <summary>二进制条目：资产（mesh/mdf2/chain/clsp）、壳（pfb）、图片等。</summary>
public sealed record PackBinFile(string folder, string path, byte[] content);

public sealed record PackResult(string? path, string? error, int items, long bytes);

/// <summary>
/// MME JSON 打包：写 FMM 的 zip。每个样式一个子项，里面是 modinfo.ini + database JSON。
/// </summary>
public static class Packer
{
    public static PackResult Pack(string modsDir, string name, IEnumerable<PackFile> files) =>
        PackBytes(modsDir, name, files.Select(f => new PackBinFile(f.folder, f.path, Encoding.UTF8.GetBytes(f.content))));

    /// <summary>二进制版本：新增资产（松散文件）和壳都走这条。</summary>
    public static PackResult PackBinary(string modsDir, string name, IEnumerable<PackBinFile> files) =>
        PackBytes(modsDir, name, files);

    private static PackResult PackBytes(string modsDir, string name, IEnumerable<PackBinFile> files)
    {
        string? tempPath = null;
        try
        {
            if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
                return new PackResult(null, "mods_dir_not_found", 0, 0);

            var list = files.ToList();
            if (list.Count == 0) return new PackResult(null, "nothing_to_pack", 0, 0);

            // zip-slip 防御：条目名只许相对、单段不空（不许 .. / 绝对路径 / 盘符）——FMM 解包器会照写盘。
            // 先整批校验再建临时文件：早退不能留下 .tmp（用户口径：不产半截包也不留垃圾）
            var named = new List<(string Entry, byte[] Content)>(list.Count);
            foreach (var f in list)
            {
                var entryName = (string.IsNullOrEmpty(f.folder) ? f.path : f.folder + "/" + f.path)
                    .Replace('\\', '/');
                if (!IsSafeEntryName(entryName)) return new PackResult(null, "bad_entry_name", 0, 0);
                named.Add((entryName, f.content));
            }

            var safe = string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
            var zipPath = Path.Combine(modsDir, safe + ".zip");
            for (int i = 2; File.Exists(zipPath); i++)
                zipPath = Path.Combine(modsDir, $"{safe}_{i}.zip");

            // 先写同目录临时文件（边写边压，攒不成 byte[]），整包写完才改名
            var part = AtomicFile.TempPathOf(zipPath);
            tempPath = part;
            using (var fs = File.Create(part))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, false, Encoding.UTF8))
            {
                foreach (var (entryName, content) in named)
                {
                    var e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    using var s = e.Open();
                    s.Write(content, 0, content.Length);
                }
            }

            // 整包写完才原子改名：中途失败不会在 Mods 目录留一个半截 zip 被 FMM 当成完整包
            AtomicFile.Commit(part, zipPath);

            var size = new FileInfo(zipPath).Length;
            AppPaths.Log($"Pack done: {zipPath} ({list.Count} files, {size / 1024} KB)");
            return new PackResult(zipPath, null, list.Count, size);
        }
        catch (Exception e)
        {
            // 半截临时 zip 一律丢掉（Discard 自己吞异常，别让清理失败盖掉真正的错误）
            if (tempPath != null) AtomicFile.Discard(tempPath);
            AppPaths.Log("Pack failed: " + e);
            return new PackResult(null, e.Message, 0, 0);
        }
    }

    /// <summary>zip 条目名安全检查：相对路径、非空、无盘符、无 .. 段。</summary>
    private static bool IsSafeEntryName(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName)) return false;
        if (entryName.StartsWith('/') || entryName.StartsWith('\\')) return false;
        if (entryName.Contains(':')) return false;                 // 盘符 / ADS
        foreach (var seg in entryName.Split('/'))
            if (seg.Length == 0 || seg == "." || seg == "..") return false;
        return true;
    }

    /// <summary>FMM 子项命名：&lt;Slot&gt;.&lt;NNN&gt;.&lt;F|M&gt;（ASCII，FMM 对中文路径不友好）。</summary>
    public static string FolderOf(string cat, int no, string gender) => $"{cat}.{no:000}.{gender}";

    public static string ModInfo(string folder, string styleName, string gender, int changed) =>
        "[mod]\r\n" +
        $"name={folder}\r\n" +
        "version=1.0\r\n" +
        "author=\r\n" +
        "NameAsBundle=MME JSON\r\n" +
        $"description={styleName} {gender} - {changed} field(s) changed\r\n";
}
