using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>包里的一个原始项目（zip 里的一个顶层文件夹，或者根目录）以及它带的资产文件。</summary>
public sealed record ModPackageItem(
    string Source,
    string Category,
    string? Part,
    string Gender,
    string MeshName,
    string MeshEntry,
    string? MdfEntry,
    string? ChainEntry,
    string? ClspEntry)
{
    /// <summary>这一件在游戏里占的位置（归一化键：分类/编号/基名），同一位置的多个变体靠它并排。</summary>
    public string Slot => $"{Category}/{MeshName}";
}

/// <summary>树上的一层：同一分类 + 同一部位的若干原始项目。</summary>
public sealed record ModPackagePart(string Category, string? Part, IReadOnlyList<ModPackageItem> Items);

/// <summary>解析出来的 MOD 包：名称 + 按「分类 → 部位」分好组的项目清单。</summary>
public sealed record ModPackage(string Name, string ZipPath, IReadOnlyList<ModPackagePart> Parts, string? Error)
{
    public int ItemCount => Parts.Sum(p => p.Items.Count);
    public static ModPackage Fail(string zipPath, string error) => new("", zipPath, [], error);
}

/// <summary>读 MOD 包时的大小 / 条目上限（解压炸弹护栏；默认值给正常包留足余量）。</summary>
public sealed record ModPackageLimits(
    long MaxEntryBytes = 256L * 1024 * 1024,
    long MaxTotalBytes = 1024L * 1024 * 1024,
    int MaxEntries = 20000,
    long MaxModInfoBytes = 256 * 1024);

/// <summary>
/// 读 MOD 包（zip）：扫 <c>natives/**/Character/_kit/_equipment/&lt;分类&gt;/&lt;编号&gt;/</c> 下的
/// <c>.mesh</c> / <c>.mdf2</c> / <c>.chain</c> / <c>.clsp</c>，按「分类 + 部位」分组，网格为主体、其余为可选件。
///
/// 分组键是**原文件所在位置**（`分类/基名`），所以同一个位置做 N 份变体的包
/// （例如 Ver.R 的 legWear-01…08 都改 <c>pants/900/pants_900_wl_f</c>）会并排落进同一组，
/// 每份各自一条；导入时各拿各的新编号——它们在游戏里不冲突，跟在原包里互相覆盖是两回事。
///
/// 解压有上限（<see cref="ModPackageLimits"/>）：条目数 / 单条目解压后大小 / 总大小 / modinfo.ini 读取量；
/// 超限回 `package_too_large`、`Extract` 回 null（不留半截文件）。
/// </summary>
public static class ModPackageReader
{
    private const string ErrTooLarge = "package_too_large";

    private static readonly Regex AssetPattern = new(
        @"^(?<dir>.*?/character/_kit/_equipment/(?<cat>[a-z]+)/(?<no>\d+)/)" +
        @"(?<base>[^/]+?)\.(?<ext>mesh|mdf2|chain|clsp)(?:\.\d+)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> CategoryLabels = new(StringComparer.Ordinal)
    {
        ["tops"] = "上衣",
        ["pants"] = "下衣",
        ["helm"] = "帽子",
        ["mantle"] = "披风",
        ["facewear"] = "面饰",
        ["underwear"] = "内衣",
    };

    private static readonly Dictionary<string, string> PartLabels = new(StringComparer.Ordinal)
    {
        ["am"] = "手臂",
        ["bd"] = "身体",
        ["bt"] = "后背",
        ["wb"] = "腰部",
        ["lg"] = "腿",
        ["wl"] = "腰",
    };

    public static string CategoryLabel(string category) =>
        CategoryLabels.TryGetValue(category, out var label) ? label : category;

    public static string PartLabel(string? part) =>
        part == null ? "整件" : PartLabels.TryGetValue(part, out var label) ? label : part;

    public static ModPackage Read(string zipPath, ModPackageLimits? limits = null)
    {
        limits ??= new ModPackageLimits();
        if (!File.Exists(zipPath)) return ModPackage.Fail(zipPath, "package_missing");
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (zip.Entries.Count > limits.MaxEntries ||
                zip.Entries.Any(e => e.Length > limits.MaxEntryBytes) ||
                zip.Entries.Sum(e => Math.Max(0, e.Length)) > limits.MaxTotalBytes)
            {
                AppPaths.Log($"ModPackageReader.Read({zipPath}) refused: package too large " +
                             $"({zip.Entries.Count} entries, sum {zip.Entries.Sum(e => Math.Max(0, e.Length))} bytes)");
                return ModPackage.Fail(zipPath, ErrTooLarge);
            }

            // 第一遍：把所有资产条目按（目录, 基名）归类，网格 / 材质 / 链条 / 碰撞落在同一格
            var slots = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                var path = entry.FullName.Replace('\\', '/');
                var m = AssetPattern.Match(path);
                if (!m.Success) continue;
                var key = m.Groups["dir"].Value + "|" + m.Groups["base"].Value;
                if (!slots.TryGetValue(key, out var files))
                    slots[key] = files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                files[m.Groups["ext"].Value.ToLowerInvariant()] = path;
            }

            // 第二遍：只保留有网格的那些（没有网格的材质/链条没有意义）
            var items = new List<ModPackageItem>();
            foreach (var (key, files) in slots)
            {
                if (!files.TryGetValue("mesh", out var meshEntry)) continue;
                var meshPath = files["mesh"];
                var m = AssetPattern.Match(meshPath);
                var baseName = m.Groups["base"].Value;
                if (!NewAssetService.TryParse(baseName, out var category, out _, out var part, out var gender))
                    continue;

                var srcAt = meshPath.IndexOf("natives/", StringComparison.OrdinalIgnoreCase);
                var prefix = srcAt > 0 ? meshPath[..srcAt].Trim('/') : "";
                // 取「紧挨 natives 的那一层」当项目名（包里常有一层包根目录）
                var source = prefix.Split('/').LastOrDefault();
                if (string.IsNullOrEmpty(source)) source = baseName;

                items.Add(new ModPackageItem(
                    source, category, part, gender, baseName, meshPath,
                    files.GetValueOrDefault("mdf2"),
                    files.GetValueOrDefault("chain"),
                    files.GetValueOrDefault("clsp")));
            }

            if (items.Count == 0) return ModPackage.Fail(zipPath, "package_has_no_assets");

            var name = ReadPackageName(zip, limits) ?? Path.GetFileNameWithoutExtension(zipPath);
            var parts = items
                .GroupBy(i => (i.Category, i.Part))
                .OrderBy(g => Order(g.Key.Category))
                .ThenBy(g => Order(g.Key.Part))
                .Select(g => new ModPackagePart(
                    g.Key.Category,
                    g.Key.Part,
                    g.OrderBy(i => i.Source, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(i => i.MeshName, StringComparer.OrdinalIgnoreCase)
                     .ToList()))
                .ToList();

            return new ModPackage(name, zipPath, parts, null);
        }
        catch (Exception e)
        {
            AppPaths.Log($"ModPackageReader.Read({zipPath}) failed: {e.Message}");
            return ModPackage.Fail(zipPath, "package_unreadable");
        }
    }

    /// <summary>从包里抽一个条目到磁盘（导入时用）。解压后超过 <see cref="ModPackageLimits.MaxEntryBytes"/> 回 null（删半截文件）。</summary>
    public static string? Extract(string zipPath, string entryPath, string targetDir, ModPackageLimits? limits = null)
    {
        limits ??= new ModPackageLimits();
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/'), entryPath, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            if (entry.Length > limits.MaxEntryBytes)
            {
                AppPaths.Log($"ModPackageReader.Extract({entryPath}) refused: entry too large ({entry.Length} bytes)");
                return null;
            }
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, Path.GetFileName(entry.FullName));
            using var source = entry.Open();
            using var dest = File.Create(target);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > limits.MaxEntryBytes)
                {
                    dest.Dispose();
                    try { File.Delete(target); } catch { /* 尽力清理 */ }
                    AppPaths.Log($"ModPackageReader.Extract({entryPath}) aborted: decompressed over limit ({total} bytes)");
                    return null;
                }
                dest.Write(buffer, 0, read);
            }
            return target;
        }
        catch (Exception e)
        {
            AppPaths.Log($"ModPackageReader.Extract({entryPath}) failed: {e.Message}");
            return null;
        }
    }

    private static int Order(string? key) => key switch
    {
        "tops" => 0, "pants" => 1, "helm" => 2, "mantle" => 3, "facewear" => 4, "underwear" => 5,
        "am" => 0, "bd" => 1, "bt" => 2, "wb" => 3, "lg" => 4, "wl" => 5,
        _ => 9,
    };

    /// <summary>包名：优先 modinfo.ini 的 NameAsBundle，其次 Name，再次 zip 文件名。只读前 <see cref="ModPackageLimits.MaxModInfoBytes"/> 字节（防超大文件）。</summary>
    private static string? ReadPackageName(ZipArchive zip, ModPackageLimits limits)
    {
        string? bundle = null, name = null;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.EndsWith("modinfo.ini", StringComparison.OrdinalIgnoreCase)) continue;
            string text;
            try
            {
                using var stream = entry.Open();
                var buf = new byte[Math.Max(1, (int)Math.Min(limits.MaxModInfoBytes, 16 * 1024 * 1024))];
                var total = 0;
                int read;
                while (total < buf.Length && (read = stream.Read(buf, total, buf.Length - total)) > 0) total += read;
                text = System.Text.Encoding.UTF8.GetString(buf, 0, total);
            }
            catch (Exception e)
            {
                AppPaths.Log($"ModPackageReader: modinfo.ini unreadable: {e.Message}");
                continue;
            }
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim().ToLowerInvariant();
                var value = line[(eq + 1)..].Trim();
                if (value.Length == 0) continue;
                if (key == "nameasbundle") bundle ??= value;
                else if (key == "name") name ??= value;
            }
        }
        return bundle ?? name;
    }
}
