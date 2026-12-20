using System.IO.Compression;
using System.Text;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 一键导出诊断包：日志 + 设置 + 环境信息打成一个 zip，方便贴给作者排查。
///
/// 隐私：默认脱敏 —— 把用户名、用户主目录、游戏目录里的用户名替换成 &lt;user&gt; / &lt;home&gt;。
/// 日志一律写英文，避免编码问题；这里只负责收集和脱敏。
/// </summary>
public static class LogExporter
{
    /// <summary>导出到桌面，返回 zip 的完整路径；失败抛异常由调用方兜住。</summary>
    public static string Export(string? gameDir, Settings settings)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop))
            desktop = AppPaths.DataDir;
        var zipPath = Path.Combine(desktop, $"DD2OutfitEditor-logs-{stamp}.zip");

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        Add(zip, "app.log", ReadRedacted(Path.Combine(AppPaths.LogDir, "app.log")));
        // 轮转出来的旧日志一起带上，崩溃现场可能在上一份里
        for (int i = 1; i <= 3; i++)
        {
            var older = Path.Combine(AppPaths.LogDir, $"app.{i}.log");
            if (File.Exists(older)) Add(zip, $"app.{i}.log", ReadRedacted(older));
        }
        Add(zip, "settings.json", ReadRedacted(Path.Combine(AppPaths.BaseDir, "settings.json")));
        Add(zip, "system.txt", SystemInfo(gameDir, settings));

        return zipPath;
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string ReadRedacted(string path)
    {
        if (!File.Exists(path)) return "(file not found: " + Path.GetFileName(path) + ")";
        try
        {
            // 日志可能被别的进程占着，允许共享读
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return Redact(reader.ReadToEnd());
        }
        catch (Exception e)
        {
            return "(read failed: " + e.Message + ")";
        }
    }

    /// <summary>把用户名 / 主目录 / 桌面等个人路径抹掉，保留结构便于定位。</summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var user = Environment.UserName;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        if (!string.IsNullOrWhiteSpace(home))
            text = text.Replace(home, "<home>", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(desktop))
            text = text.Replace(desktop, "<desktop>", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(user) && user.Length >= 3)
            text = text.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static string SystemInfo(string? gameDir, Settings settings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("DD2 Outfit Editor — diagnostics");
        sb.AppendLine("time        : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        sb.AppendLine("os          : " + Environment.OSVersion.VersionString);
        sb.AppendLine("64-bit      : " + Environment.Is64BitProcess);
        sb.AppendLine("dotnet      : " + Environment.Version);
        sb.AppendLine("culture     : " + System.Globalization.CultureInfo.CurrentUICulture.Name);
        sb.AppendLine("language    : " + settings.Lang);
        sb.AppendLine("gameDir     : " + (string.IsNullOrWhiteSpace(gameDir) ? "(none)" : Redact(gameDir)));
        sb.AppendLine("loadMods    : " + settings.LoadMods);
        sb.AppendLine("fullOnly    : " + settings.FullOnly);
        sb.AppendLine("showTex     : " + settings.ShowTex);
        sb.AppendLine("saveInterval: " + settings.SaveInterval);
        var listHit = new[] { Path.Combine(AppPaths.DataDir, "dd2.list"),
                              Path.Combine(AppPaths.PathListDir, "dd2.list"),
                              Path.Combine(AppPaths.PathListDir, "dd2.list.gz") }
            .FirstOrDefault(File.Exists);
        sb.AppendLine("pathList    : " + (listHit == null ? "bundled gz" : "data list (" + new FileInfo(listHit).Length / 1024 + " KB)"));
        sb.AppendLine("probe       : " + (File.Exists(Path.Combine(gameDir ?? "", "reframework", "data", "dd2_outfit_probe.json")) ? "dump present" : "no dump"));
        return sb.ToString();
    }
}
