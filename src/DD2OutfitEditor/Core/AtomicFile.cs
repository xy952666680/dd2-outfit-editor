using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 写文件用的 JSON 格式（全仓只在这里定义；别处再 <c>new JsonSerializerOptions</c> 就是第二份口径）。
/// 三档按用途分，互不重叠：
/// <list type="bullet">
/// <item><see cref="Readable"/>：给人看/手改的（settings.json、缓存表）——缩进、中文不转义。</item>
/// <item><see cref="Compact"/>：给程序读的数据块（edits.json）——不缩进，省体积。</item>
/// <item><see cref="OmitNulls"/>：空值与「没设过」同义的（prefs.json）——null 不写。</item>
/// </list>
/// </summary>
public static class JsonStyle
{
    /// <summary>缩进 + 中文原样。</summary>
    public static readonly JsonSerializerOptions Readable = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>紧凑 + 中文原样。</summary>
    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>紧凑 + 中文原样 + null 不写。</summary>
    public static readonly JsonSerializerOptions OmitNulls = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>
/// 全仓唯一的「安全写文件」实现：同目录临时文件 → 写完刷盘 → 原子改名。
///
/// 为什么要有：这段「临时文件 + File.Move」原先在 6 处各写一遍（edits / settings / prefs /
/// 导出 JSON / 打包 zip / 解类型库）。改一处漏一处，就有一种文件不是原子写的——断电或进程被杀时
/// 留下半截文件，而且看不出是哪一种。规则 <c>A13-atomic-write</c> 守着：
/// <c>src/DD2OutfitEditor</c> 里除本文件外不许出现 <c>File.Move(</c> 或 <c>".tmp"</c> 字面量。
///
/// 边写边压的（zip）不能先攒成 byte[]：用 <see cref="TempPathOf"/> 拿临时路径、
/// 自己写完后调 <see cref="Commit"/>，失败调 <see cref="Discard"/>。
/// </summary>
public static class AtomicFile
{
    /// <summary>临时文件后缀（唯一命名；A13 不许别处手写）。</summary>
    public const string TempSuffix = ".tmp";

    /// <summary>UTF-8 无 BOM：三个用户数据文件都按这个写（带 BOM 会让手改的人看到乱码头）。</summary>
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>写文本（UTF-8 无 BOM）。</summary>
    public static void WriteText(string path, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        WriteBytes(path, Utf8NoBom.GetBytes(text));
    }

    /// <summary>序列化成 JSON 再写；`options` 省略 = <see cref="JsonStyle.Readable"/>。</summary>
    public static void WriteJson<T>(string path, T value, JsonSerializerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        WriteText(path, JsonSerializer.Serialize(value, options ?? JsonStyle.Readable));
    }

    /// <summary>
    /// 写字节：先写同目录临时文件（同卷才保证改名是原子的），刷盘后再替换目标。
    /// 中途失败会删掉临时文件并抛出，**目标文件保持原样**。
    /// </summary>
    public static void WriteBytes(string path, ReadOnlySpan<byte> bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var temp = TempPathOf(path);
        try
        {
            EnsureParent(path);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            Commit(temp, path);
        }
        catch
        {
            Discard(temp);
            throw;
        }
    }

    /// <summary>临时文件路径 = 目标路径 + <see cref="TempSuffix"/>（同目录，保证改名不跨卷）。</summary>
    public static string TempPathOf(string path) => path + TempSuffix;

    /// <summary>把调用方自己写好的临时文件放到位（zip 这类边写边压的走这条）。</summary>
    public static void Commit(string tempPath, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureParent(path);
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>丢掉半截临时文件；失败无所谓（不能因为清理失败掩盖真正的错误）。</summary>
    public static void Discard(string tempPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(tempPath) && File.Exists(tempPath)) File.Delete(tempPath);
        }
        catch
        {
            // 清理失败不影响错误上报
        }
    }

    /// <summary>
    /// 把读到的原始 JSON 原文另存一份备份（同目录、带 tag 和时分秒），返回路径；失败记日志返回 null。
    /// 五个 JSON 仓库（settings / prefs / favorites / edits / npc-edits / imports index）共用这一份命名与写入口径。
    /// </summary>
    public static string? BackupText(string path, string raw, string tag)
    {
        try
        {
            var backup = path + "." + tag + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(backup, raw, Utf8NoBom);
            return backup;
        }
        catch (Exception e)
        {
            AppPaths.Log($"backup failed ({path}): {e.Message}");
            return null;
        }
    }

    private static void EnsureParent(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }
}
