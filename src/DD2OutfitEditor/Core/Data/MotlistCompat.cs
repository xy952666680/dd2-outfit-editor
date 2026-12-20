using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>一条动作集与玩家骨架的兼容度。Pct = 骨名能对上的百分比。</summary>
public sealed record MotlistCompatEntry(string Name, int Pct, int Bones, int Hit)
{
    public bool Compatible => Pct >= 90;
}

/// <summary>
/// 动作集 ↔ 玩家骨架兼容度表。
///
/// 用法：启动时调 <see cref="EnsureInBackground"/>。
///   1. `data/motlist-compat.json` 存在 → 直接读（正常情况，秒开）；
///   2. 不存在 → 自己扫一遍并存到 data/motlist-compat.json（GameFiles 读 pak + MotReader 解一条 motion +
///      RestPose 的 T-pose 骨名表）。用户删掉这个文件就会在下次启动时重扫。
///
/// 扫描口径：每个动作集取 motion 0 的骨名，与 `body_000_f` 的 T-pose 骨名表比对，
/// 能对上的百分比就是兼容度；低于 50% 的（怪物/道具）不收录。
/// 换游戏版本或想重扫：删掉 data/motlist-compat.json，或设环境变量 `DD2_RESCAN_COMPAT=1` 强制重扫。
/// </summary>
public static class MotlistCompat
{
    /// <summary>表结构版本；口径改了要 +1，旧表会被忽略并重扫。</summary>
    private const int SchemaVersion = 3;

    private static volatile IReadOnlyList<MotlistCompatEntry> _entries = [];
    private static int _scanning;

    public static IReadOnlyList<MotlistCompatEntry> Entries => _entries;

    public static IReadOnlyList<MotlistCompatEntry> Compatible =>
        _entries.Where(e => e.Compatible).ToArray();

    public static IReadOnlyList<MotlistCompatEntry> Partial =>
        _entries.Where(e => !e.Compatible).ToArray();

    public static bool Ready => _entries.Count > 0;
    public static bool Scanning => Volatile.Read(ref _scanning) == 1;

    /// <summary>表变了（读到了 / 扫完了），面板据此刷新候选。</summary>
    public static event Action? Changed;

    /// <summary>表就放在软件目录里：`&lt;软件目录&gt;/data/motlist-compat.json`。</summary>
    public static string DataPath => Path.Combine(AppPaths.DataDir, "motlist-compat.json");

    /// <summary>扫描进度（界面提示用）：已完成 / 总数。</summary>
    public static (int Done, int Total) ScanProgress => (Volatile.Read(ref _scanDone), Volatile.Read(ref _scanTotal));

    private static int _scanDone, _scanTotal;

    /// <summary>
    /// 作废现有表并要求重扫：删 data/motlist-compat.json、清内存、通知界面退回兜底，
    /// 然后立刻重新扫（游戏数据已就绪时才可能成功）。「重建数据库」走这条路。
    /// </summary>
    public static void Invalidate(AppHost host, string reason = "rebuild")
    {
        try
        {
            if (File.Exists(DataPath)) File.Delete(DataPath);
        }
        catch (Exception e)
        {
            AppPaths.Log("MotlistCompat.Invalidate delete failed: " + e.Message);
        }
        _entries = [];
        Notify();
        AppPaths.Log($"MotlistCompat: invalidated ({reason})");
        _ = Task.Run(() => Ensure(host));
    }

    /// <summary>有表就读，没表就扫一份存盘。由 <see cref="StartupPipeline"/> 在「数据就绪」之后调用。</summary>
    public static void Ensure(AppHost host, Action<int, int>? progress = null)
    {
        try
        {
            var force = string.Equals(Environment.GetEnvironmentVariable("DD2_RESCAN_COMPAT"), "1", StringComparison.Ordinal);

            if (!force && LoadFrom(DataPath) > 0)
            {
                AppPaths.Log($"MotlistCompat: loaded {_entries.Count} entries from data/");
                Notify();
                return;
            }

            Scan(host, progress);
        }
        catch (Exception e)
        {
            AppPaths.Log("MotlistCompat.Ensure failed: " + e.Message);
        }
    }

    private static int LoadFrom(string path)
    {
        try
        {
            if (!File.Exists(path)) return 0;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            if (version != SchemaVersion)
            {
                AppPaths.Log($"MotlistCompat: {path} schema {version} != {SchemaVersion}, ignored");
                return 0;
            }
            if (!root.TryGetProperty("entries", out var arr) || arr.ValueKind != JsonValueKind.Array) return 0;
            if (arr.GetArrayLength() == 0) return 0;

            var list = new List<MotlistCompatEntry>();
            foreach (var item in arr.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                if (name.Length == 0) continue;
                int Num(string key) => item.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetInt32() : 0;
                list.Add(new MotlistCompatEntry(name, Num("pct"), Num("bones"), Num("hit")));
            }
            if (list.Count == 0) return 0;
            _entries = list.OrderByDescending(e => e.Pct).ThenBy(e => e.Name, StringComparer.Ordinal).ToArray();
            return list.Count;
        }
        catch (Exception e)
        {
            AppPaths.Log("MotlistCompat.LoadFrom failed (" + path + "): " + e.Message);
            return 0;
        }
    }

    private static void Save()
    {
        try
        {
            var doc = new
            {
                version = SchemaVersion,
                generated_at = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                note = "动作集与玩家骨架的兼容度：每条 motion 0 的骨名 vs body_000_f 的 T-pose 骨名表。",
                reference = "ch00_000_com",
                entries = _entries.Select(e => new { name = e.Name, pct = e.Pct, bones = e.Bones, hit = e.Hit }),
            };
            // 缩进 + 中文不转义的写文件口径统一在 AtomicFile / JsonStyle，别在这里再造一份 Options
            AtomicFile.WriteJson(DataPath, doc, JsonStyle.Readable);
        }
        catch (Exception e)
        {
            AppPaths.Log("MotlistCompat.Save failed: " + e.Message);
        }
    }

    /// <summary>
    /// 自己扫一遍：候选 = 所有 `*_com` + 所有 `ch00_*`（玩家角色的 atk/dmg 等），约 200 条。
    /// 每个动作集只解析 motion 0，扫完写 data/motlist-compat.json。
    /// </summary>
    private static void Scan(AppHost host, Action<int, int>? progress = null)
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            // 只扫可能是人形的那两批：所有 *_com + 玩家角色 ch00_*（atk/dmg/...）。
            // 全量 2742 条里绝大多数是怪物/道具，扫了也用不上。
            var names = host.Files.MotlistNames
                .Where(n => n.EndsWith("_com", StringComparison.OrdinalIgnoreCase)
                         || n.StartsWith("ch00_", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            AppPaths.Log($"MotlistCompat: no table, scanning {names.Count} action sets");
            Volatile.Write(ref _scanTotal, names.Count);
            progress?.Invoke(0, names.Count);

            var skeleton = RestPose.Quats(host, "F");
            if (skeleton.Count == 0)
            {
                AppPaths.Log("MotlistCompat: empty T-pose bone table, skip scan");
                return;
            }

            var rows = new List<MotlistCompatEntry>();
            var done = 0;
            foreach (var name in names)
            {
                try
                {
                    var bytes = host.Files.Read(name, "motlist");
                    if (bytes == null) continue;
                    var path = host.Files.PathOf(name, "motlist") ?? name;
                    var clip = MotReader.ReadMotlistClip(name, bytes, path, 0);
                    if (clip.error != null) continue;
                    var (hit, total, _) = MotReader.Coverage(clip, skeleton);
                    if (total == 0) continue;
                    var pct = (int)Math.Round(100.0 * hit / total);
                    rows.Add(new MotlistCompatEntry(name, pct, total, hit));
                }
                catch (Exception e)
                {
                    AppPaths.Log($"MotlistCompat scan {name} failed: {e.Message}");
                }
                done++;
                Volatile.Write(ref _scanDone, done);
                if (done % 20 == 0) progress?.Invoke(done, names.Count);
                if (done % 100 == 0) AppPaths.Log($"MotlistCompat: {done}/{names.Count}, kept {rows.Count}");
            }

            rows.Sort((a, b) => b.Pct != a.Pct ? b.Pct.CompareTo(a.Pct) : string.CompareOrdinal(a.Name, b.Name));
            _entries = rows;
            Save();
            progress?.Invoke(done, names.Count);
            AppPaths.Log($"MotlistCompat: scan done, {rows.Count} entries ({rows.Count(r => r.Compatible)} compatible)");
            Notify();
        }
        catch (Exception e)
        {
            AppPaths.Log("MotlistCompat.Scan failed: " + e.Message);
        }
        finally
        {
            Volatile.Write(ref _scanning, 0);
        }
    }

    private static void Notify()
    {
        try { Changed?.Invoke(); } catch { /* 面板已卸载 */ }
    }
}
