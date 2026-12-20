using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 3D/视图偏好（不进导出、不影响数据）。由页面在「改动后防抖 800ms」或「关闭前」写到
/// 软件根目录的 prefs.json；C# 只负责落盘，不参与任何 3D 交互。
/// 放在根目录而不是 data/：data/ 是纯缓存（路径清单、材质索引、动作集表），「重建数据库」会整个清掉。
/// </summary>
public sealed class ViewerPrefs
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>正面主光强度 0~3。</summary>
    public double Light { get; set; } = 1.35;

    /// <summary>假人卡片「固定展开」：钉住后鼠标移开也不折叠（默认不钉，鼠标一离开就收）。</summary>
    public bool Pin { get; set; }

    /// <summary>体型滑块值：key = BodyEditID（如 General_Height_Height），value = 游戏原值。</summary>
    public Dictionary<string, double>? Body { get; set; }

    /// <summary>姿势滑块值：key = Pretender 字段名（_Age / _SpineBend …），value = -1..1。只存视觉状态。</summary>
    public Dictionary<string, double>? Pose { get; set; }

    /// <summary>上次播放的动作集（motlist 名）。只存名字，不存时间/暂停——那些是 JS 的视觉状态。</summary>
    public string? AnimName { get; set; }

    /// <summary>动作功能总开关（默认开）。关掉后不播、也不显示动作集/列表。</summary>
    public bool AnimEnabled { get; set; } = true;

    [JsonIgnore]
    public static string Path => System.IO.Path.Combine(AppPaths.BaseDir, "prefs.json");

    /// <summary>磁盘上是更高版本写下的 prefs.json（降级/回滚）：本次只读默认值、Save 一律不写。</summary>
    private static volatile bool _newerOnDisk;

    private static void BackupRaw(string raw, int version)
    {
        try
        {
            var path = Path + ".v" + version + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(path, raw, AtomicFile.Utf8NoBom);
        }
        catch (Exception e)
        {
            AppPaths.Log("prefs backup failed: " + e.Message);
        }
    }

    /// <summary>旧版本把偏好放在 data/prefs.json：首次访问时搬过来，免得用户灯光/姿势设置丢一次。</summary>
    private static void MigrateLegacy()
    {
        try
        {
            var legacy = System.IO.Path.Combine(AppPaths.DataDir, "prefs.json");
            if (!File.Exists(legacy) || File.Exists(Path)) return;
            AtomicFile.Commit(legacy, Path);
            AppPaths.Log("ViewerPrefs: migrated data/prefs.json -> prefs.json");
        }
        catch (Exception e)
        {
            AppPaths.Log("ViewerPrefs migration failed: " + e.Message);
        }
    }

    // 序列化口径统一走 JsonStyle.OmitNulls（null 不写 = 「没设过」）；包里不再留第二份 Options。

    public static ViewerPrefs Load()
    {
        _newerOnDisk = false;
        try
        {
            MigrateLegacy();
            if (!File.Exists(Path)) return new ViewerPrefs();
            var raw = File.ReadAllText(Path);
            var prefs = JsonSerializer.Deserialize<ViewerPrefs>(raw, JsonStyle.OmitNulls) ?? new ViewerPrefs();
            if (prefs.Version > CurrentVersion)
            {
                // 照 EditStore 的做法：高版本文件先备份，然后只读不写（本次用默认值）
                BackupRaw(raw, prefs.Version);
                _newerOnDisk = true;
                AppPaths.Log($"prefs.json v{prefs.Version} > v{CurrentVersion}（来自更新的版本）：本次只读且不写回，原文件已备份");
                return new ViewerPrefs();
            }
            prefs.Version = CurrentVersion;
            return prefs;
        }
        catch
        {
            return new ViewerPrefs();
        }
    }

    // 落盘闸：/api/prefs（JS 的视图偏好）与 Body/Pose（C# 写）可能同时来，统一在这里串行，别互相覆盖。
    private static readonly object SaveGate = new();
    private static System.Threading.Timer? _debounceTimer;
    private static readonly Dictionary<string, Action<ViewerPrefs>> _pending = new(StringComparer.Ordinal);

    /// <summary>串行写：Load → change → Save。JS 的 /api/prefs 与 C# 的 Body/Pose 都走它。</summary>
    public static void Update(Action<ViewerPrefs> change)
    {
        lock (SaveGate)
        {
            var cur = Load();
            change(cur);
            cur.Save();
        }
    }

    /// <summary>防抖写（滑块 oninput 每动一格就写盘太费）：同一 key 只留最后一次，ms 后合并落盘。</summary>
    public static void UpdateDebounced(string key, Action<ViewerPrefs> change, int ms = 800)
    {
        lock (SaveGate)
        {
            _pending[key] = change;
            _debounceTimer ??= new System.Threading.Timer(_ => FlushDebounced(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(ms, Timeout.Infinite);
        }
    }

    /// <summary>把攒着的防抖写立刻落盘（面板 Dispose / 关窗兜底调）。</summary>
    public static void FlushDebounced()
    {
        lock (SaveGate)
        {
            if (_pending.Count == 0) return;
            var cur = Load();
            foreach (var act in _pending.Values) act(cur);
            _pending.Clear();
            cur.Save();
        }
    }

    public void Save()
    {
        if (_newerOnDisk)
        {
            AppPaths.Log("prefs.json 来自更高版本：本次只读，跳过保存");
            return;
        }
        // 父目录由 AtomicFile 建；临时文件 + 改名也归它——这里只声明「按 OmitNulls 写」。
        AtomicFile.WriteJson(Path, this, JsonStyle.OmitNulls);
    }

    /// <summary>
    /// /api/prefs 的合并：只收 JS 管的那几项（Light / Pin；AnimName 只在非空时跟）。
    /// <b>Body / Pose 不从这里进</b>——它们的唯一写者是 C#（MannequinPanel / PosePanel 走 Update），
    /// JS 请求里即使带旧值也不许把 C# 刚写的覆盖回去。
    /// </summary>
    public void MergeFrom(ViewerPrefs other)
    {
        Light = Math.Clamp(other.Light, 0, 3);
        Pin = other.Pin;
        if (!string.IsNullOrEmpty(other.AnimName)) AnimName = other.AnimName;
    }
}
