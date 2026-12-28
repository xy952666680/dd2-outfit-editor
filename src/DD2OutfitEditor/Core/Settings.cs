using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

public sealed class Settings
{
    public const int CurrentVersion = 1;

    /// <summary>已删除的旧字段名：读盘时若还存在就重写一遍把残留清掉。</summary>
    private static readonly string[] LegacyKeys = ["ColWidths", "BodyPose", "SaveInterval", "SaveOnClose", "CloseAsk", "CloseSave"];

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    public string? GameDir { get; set; }
    public string? MeshDir { get; set; }
    public int LastStyleIndex { get; set; } = -1;

    /// <summary>空 = 首次启动时自动检测（Steam/系统语言，取不到用英文）。</summary>
    public string Lang { get; set; } = "";

    /// <summary>是否加载 mod（pak_mods/*.pak + natives 散文件）。默认关，只看原版 + DLC。</summary>
    public bool LoadMods { get; set; }

    /// <summary>跨性别修改：改一侧时同名另一性别一起改。默认开。</summary>
    public bool CrossGender { get; set; } = true;

    /// <summary>跨装备锁定：网格/子网格上方的「装备 / 部位」筛选锁住（只看当前件）。默认开。</summary>
    public bool CrossEquipLock { get; set; } = true;

    /// <summary>材质候选只列「全命中」的 mdf2（旧版 mmFilterFull，默认开）。</summary>
    public bool FullOnly { get; set; } = true;

    /// <summary>点最小化时收进托盘（不占任务栏）。</summary>
    public bool MinimizeToTray { get; set; }

    /// <summary>FMM 的 Mods 目录（打包输出到这里）；为空则让用户选一次。</summary>
    public string? ModsDir { get; set; }

    /// <summary>导出包的 MOD 名：= zip 包名 = 每条 modinfo.ini 的 NameAsBundle（导出弹窗里可改，默认 DD2OE）。</summary>
    public string ModName { get; set; } = FmmBundle.DefaultName;

    private static readonly object _saveLock = new();

    /// <summary>磁盘上是更高版本写下的 settings.json（用户降级/回滚）：本次只读默认值、Save 一律不写，别把新字段盖掉。</summary>
    private static bool _newerOnDisk;

    private static void BackupRaw(string raw, int version)
    {
        try
        {
            var path = AppPaths.SettingsFile + ".v" + version + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(path, raw, AtomicFile.Utf8NoBom);
        }
        catch (Exception e)
        {
            AppPaths.Log("settings backup failed: " + e.Message);
        }
    }

    public static Settings Load()
    {
        _newerOnDisk = false;
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var raw = File.ReadAllText(AppPaths.SettingsFile);
                var s = JsonSerializer.Deserialize<Settings>(raw);
                if (s != null)
                {
                    if (s.Version > CurrentVersion)
                    {
                        // 照 EditStore 的做法：高版本文件先备份，然后只读不写（本次用默认设置）
                        BackupRaw(raw, s.Version);
                        _newerOnDisk = true;
                        AppPaths.Log($"settings.json v{s.Version} > v{CurrentVersion}（来自更新的版本）：本次用默认设置且不写回，原文件已备份");
                        return new Settings();
                    }
                    s.Version = CurrentVersion;
                    // 已删字段（UI 布局 / 假人体型 / 自动保存 / 关闭时保存 / 体型姿势开关）：读到就顺手从盘上清掉
                    var legacy = LegacyKeys.Any(k => raw.Contains("\"" + k + "\"", StringComparison.Ordinal));
                    if (legacy)
                    {
                        s.Save();
                        AppPaths.Log("settings.json: dropped legacy fields (" + string.Join(", ", LegacyKeys.Where(k => raw.Contains("\"" + k + "\"", StringComparison.Ordinal))) + ")");
                    }
                    return s;
                }
            }
        }
        catch (Exception e)
        {
            AppPaths.Log("Reading settings failed: " + e.Message);
        }
        return new Settings();
    }

    public void Save()
    {
        lock (_saveLock)
        {
            if (_newerOnDisk)
            {
                AppPaths.Log("settings.json 来自更高版本：本次只读，跳过保存");
                return;
            }
            try
            {
                // Readable（缩进 + 中文不转义）：这份文件给人看/手改，中文不该落成 \uXXXX；
                // 临时文件 + 改名只有 Core/AtomicFile.cs 一份实现，这里不再手写。
                AtomicFile.WriteJson(AppPaths.SettingsFile, this, JsonStyle.Readable);
            }
            catch (Exception e)
            {
                AppPaths.Log("Writing settings failed: " + e.Message);
            }
        }
    }
}
