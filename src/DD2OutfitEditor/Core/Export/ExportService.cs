using System.Globalization;
using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>一条可导出的样式：工作副本 + 已经算好的差异。</summary>
public sealed record ExportEntry(StyleRow Row, Dictionary<string, object?> Diff);

/// <summary>
/// 导出侧唯一的差异/JSON 生成入口。字段名、键顺序、缩进与旧 export/diff.js 的
/// JSON.stringify(diff, null, 2) 对齐，供「导出 JSON」和 FMM 打包共用。
/// </summary>
public static class ExportService
{
    // 缩进 + 中文原样只有一份口径（JsonStyle.Readable）；字段名/键序仍由这里的 SerializeDiff 决定。
    public static readonly JsonSerializerOptions DiffJsonOptions = JsonStyle.Readable;

    private static readonly Dictionary<string, string> CategoryDirs = new(StringComparer.Ordinal)
    {
        ["Tops"] = "tops",
        ["Pants"] = "pants",
        ["Helm"] = "helms",
        ["Mantle"] = "mantles",
        ["Facewear"] = "facewear",
        ["Underwear"] = "underwear",
        ["Backpack"] = "backpacks",
    };

    public static string SerializeDiff(IReadOnlyDictionary<string, object?> diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        // 旧前端用 JSON.stringify(..., 2)（固定 LF）；Windows 上 System.Text.Json 默认 CRLF，必须归一。
        return JsonSerializer.Serialize(diff, DiffJsonOptions).Replace("\r\n", "\n");
    }

    /// <summary>
    /// 这次导出真正用到的 id（差异里出现过的所有值，字符串化）。
    /// 导出时据此挑「随包的资产」：没被任何样式引用的网格/材质不进包。
    /// </summary>
    public static HashSet<string> UsedIds(IEnumerable<ExportEntry> entries)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
            foreach (var value in entry.Diff.Values)
                Add(value);

        void Add(object? value)
        {
            switch (value)
            {
                case null:
                    return;
                case string s:
                    if (!string.IsNullOrWhiteSpace(s)) used.Add(s.Trim());
                    return;
                case System.Collections.IEnumerable seq:
                    foreach (var item in seq) Add(item);   // 槽位整行（数组）也要能收
                    return;
                default:
                    var text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(text)) used.Add(text.Trim());
                    return;
            }
        }

        return used;
    }

    public static string DefaultJsonName(StyleRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return (string.IsNullOrEmpty(row.Style) ? "style" : row.Style) + ".json";
    }

    /// <summary>旧 jsonPathOf：database/&lt;分类目录&gt;/&lt;Female|Male&gt;/&lt;样式名&gt;.json。</summary>
    public static string JsonPathOf(StyleRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var dir = CategoryDirs.TryGetValue(row.Category, out var mapped) ? mapped : "tops";
        var gender = row.Gender == "F" ? "Female" : "Male";
        return $"reframework/data/MeshModEnabler/database/{dir}/{gender}/{row.Style}.json";
    }

    public static string FolderOf(StyleRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return $"{row.Category}.{row.Number:000}.{row.Gender}";
    }

    /// <summary>旧 modinfo.ini 原样：CRLF + 末尾空行，description 里带样式名和性别。</summary>
    public static string ModInfo(StyleRow row, int changed)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Packer.ModInfo(FolderOf(row), row.Style, row.Gender, changed);
    }

    /// <summary>按旧 packFmm 的顺序生成 FMM 文件表：每个样式先 modinfo.ini，再 database JSON。</summary>
    public static IReadOnlyList<PackFile> BuildPackFiles(IEnumerable<ExportEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var files = new List<PackFile>();
        foreach (var entry in entries)
        {
            var folder = FolderOf(entry.Row);
            files.Add(new PackFile(folder, "modinfo.ini", ModInfo(entry.Row, entry.Diff.Count)));
            files.Add(new PackFile(folder, JsonPathOf(entry.Row), SerializeDiff(entry.Diff)));
        }
        return files;
    }

    /// <summary>单条差异的 JSON 文本（导出、下载、另存为都走这里）。</summary>
    public static string JsonTextOf(ExportEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return SerializeDiff(entry.Diff);
    }

    /// <summary>把一条差异写成 .json：临时文件 + 原子改名由 AtomicFile 一处负责。</summary>
    public static string SaveJsonTo(string path, ExportEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var text = JsonTextOf(entry);
        // 父目录也由 AtomicFile 建，这里不再自己 CreateDirectory
        AtomicFile.WriteText(path, text);
        return path;
    }

    public static PackResult PackFmm(string modsDir, string name, IEnumerable<ExportEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return Packer.Pack(modsDir, name, BuildPackFiles(entries));
    }
}
