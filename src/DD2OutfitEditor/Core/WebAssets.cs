using System.Reflection;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 前端静态资源：wwwroot 编译进 exe（EmbeddedResource，逻辑名 webroot/…），
/// 只有语言包留在 exe 外的 Language/ 目录，方便用户自己改文案。
/// </summary>
public static class WebAssets
{
    private const string Prefix = "webroot/";
    private static Dictionary<string, string>? _map;

    /// <summary>
    /// 开发期覆盖：从这里读磁盘上的 wwwroot（改一行 CSS 不用重编译）。
    /// 只有 Debug 构建能用 `--web-from-disk` 打开它——Release 里这条路径根本不存在，
    /// 读的永远是嵌进 exe 的那份（发布产物只允许 exe + Language + res）。
    /// 磁盘上没有这个文件时回落嵌入资源，所以「新增文件」才算数，删文件不会把页面弄坏。
    /// </summary>
    public static string? DiskRoot { get; set; }

    private static Dictionary<string, string> Map()
    {
        if (_map != null) return _map;
        var asm = typeof(WebAssets).Assembly;
        var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in asm.GetManifestResourceNames())
            m[n.Replace('\\', '/')] = n;
        return _map = m;
    }

    private static string? DiskPath(string rel)
    {
        if (DiskRoot == null) return null;
        // 只认 DiskRoot 下的相对路径：带 .. / 绝对路径 / 盘符的一律不碰（防目录穿越）
        var parts = rel.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == ".." || p == ".") || Path.IsPathRooted(rel)) return null;
        var root = Path.GetFullPath(DiskRoot);
        var full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    public static byte[]? Read(string rel)
    {
        rel = rel.Replace('\\', '/').TrimStart('/');
        var disk = DiskPath(rel);
        if (disk != null && File.Exists(disk)) return File.ReadAllBytes(disk);
        if (!Map().TryGetValue(Prefix + rel, out var name)) return null;
        using var s = typeof(WebAssets).Assembly.GetManifestResourceStream(name);
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static bool Has(string rel)
    {
        rel = rel.Replace('\\', '/').TrimStart('/');
        var disk = DiskPath(rel);
        return (disk != null && File.Exists(disk)) || Map().ContainsKey(Prefix + rel);
    }
}
