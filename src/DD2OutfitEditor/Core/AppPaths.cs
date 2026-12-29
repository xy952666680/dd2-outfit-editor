using System.Text;

namespace DD2OutfitEditor.Core;

/// <summary>进程内的路径约定：全部相对 exe 目录，方便做成绿色版。</summary>
public static class AppPaths
{
    public static string BaseDir => AppContext.BaseDirectory;
    /// <summary>语言包目录（exe 外，可编辑）</summary>
    public static string LangDir => Path.Combine(BaseDir, "Language");
    private static string? _dataDirOverride;
    /// <summary>测试用：把 data 根指到临时目录（null 恢复 exe 同级 data/）——测试不共享落盘状态。</summary>
    public static void UseDataDir(string? dir) => _dataDirOverride = string.IsNullOrWhiteSpace(dir) ? null : dir;
    public static string DataDir { get { var d = Path.Combine(_dataDirOverride ?? BaseDir, "data"); Directory.CreateDirectory(d); return d; } }
    public static string LogDir { get { var d = Path.Combine(BaseDir, "logs"); Directory.CreateDirectory(d); return d; } }
    public static string LogFile => Path.Combine(LogDir, "app.log");
    public static string SettingsFile => Path.Combine(BaseDir, "settings.json");
    /// <summary>
    /// 可替换资源根目录：与 exe 同级、随发布整棵拷出去、**不进 exe**（壳模板 / 类型库 / 路径清单 / 探针脚本）。
    /// 为什么只在这里拼一次：它是「可替换资源」这一个概念的地址，别处再拼 `"res"` 就等于第二份地址，
    /// 换布局时必漏改一处（A15-asset-roots 守着）。注意和 `wwwroot/` 分开——那是编译期嵌进 exe 的网页资源。
    /// </summary>
    public static string ResDir => Path.Combine(BaseDir, "res");
    /// <summary>路径清单目录（`dd2.list` / `dd2.list.gz`）：随包拷、不进 exe。</summary>
    public static string PathListDir => Path.Combine(ResDir, "paths");
    /// <summary>内置 REE-Lib 类型库目录（rsz_template.json.gz）：随包拷、不进 exe。</summary>
    public static string RszDir => Path.Combine(ResDir, "rsz");
    /// <summary>壳模板目录（mesh/skin/chain/clsp.pfb）：随包拷、不进 exe。</summary>
    public static string PfbTemplateDir => Path.Combine(ResDir, "pfb-templates");
    /// <summary>探针脚本目录（autorun 下要装进游戏的 .lua）：随包拷、不进 exe。</summary>
    public static string ProbeDir => Path.Combine(ResDir, "probe");

    private static readonly object _logLock = new();

    /// <summary>单份日志上限；超了就轮转，避免 app.log 无限增长。</summary>
    private const long LogMaxBytes = 5 * 1024 * 1024;
    /// <summary>保留的旧日志份数（app.1.log … app.3.log），更老的直接删。</summary>
    private const int LogKeep = 3;

    /// <summary>按大小轮转：app.log → app.1.log → app.2.log …，最老的丢掉。</summary>
    private static void RotateIfNeeded()
    {
        try
        {
            var info = new FileInfo(LogFile);
            if (!info.Exists || info.Length < LogMaxBytes) return;

            for (int i = LogKeep; i >= 1; i--)
            {
                var older = Path.Combine(LogDir, $"app.{i}.log");
                var newer = i == 1 ? LogFile : Path.Combine(LogDir, $"app.{i - 1}.log");
                if (!File.Exists(newer)) continue;
                if (File.Exists(older)) File.Delete(older);
                // 轮转也是「改名放到位」：走 AtomicFile.Commit，仓里不留第二处改名代码
                AtomicFile.Commit(newer, older);
            }
        }
        catch { }
    }

    public static void Log(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {msg}";
        try
        {
            Console.WriteLine(line);
        }
        catch { }
        try
        {
            lock (_logLock)
            {
                RotateIfNeeded();
                File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { }
    }
}
