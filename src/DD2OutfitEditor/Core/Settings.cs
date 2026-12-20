using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

public sealed class Settings
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    public string? GameDir { get; set; }
    public string? MeshDir { get; set; }
    public int LastStyleIndex { get; set; } = -1;
    /// <summary>三栏布局拖拽后的左/中栏宽度（px）；null 或无效时用 2:2:3。</summary>
    public int[]? ColWidths { get; set; }

    /// <summary>上次关闭时窗口正常状态的宽高/位置（px）；null 表示用缺省 1920x1080 居中。</summary>
    public int? WinW { get; set; }
    public int? WinH { get; set; }
    public int? WinX { get; set; }
    public int? WinY { get; set; }

    /// <summary>上次关闭时的窗口状态：Normal / Maximized。</summary>
    public string? WindowState { get; set; }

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

    /// <summary>3D 显示贴图（关掉只看分组色，默认开）。</summary>
    public bool ShowTex { get; set; } = true;

    /// <summary>点最小化时收进托盘（不占任务栏）。</summary>
    public bool MinimizeToTray { get; set; }

    /// <summary>体型 / 姿势功能（实验性，默认关）：关着时角色面板那两个页签锁定、岛侧 setBodyPoseEnabled(false) 拒收调用。</summary>
    public bool BodyPose { get; set; }

    /// <summary>自动保存间隔（分钟）：0=关、5、15、30。</summary>
    public int SaveInterval { get; set; }

    /// <summary>关闭窗口时是否保存（未保存的编辑 + 3D 视图状态）。</summary>
    public bool SaveOnClose { get; set; } = true;

    /// <summary>关闭时是否弹窗询问（「以后不再提示」会把它置 false）。</summary>
    public bool CloseAsk { get; set; } = true;

    /// <summary>不再询问后沿用的答案：true=保存，false=直接关。</summary>
    public bool CloseSave { get; set; } = true;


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
                    // 历史值（1 分钟等）归一到 0/5/15/30
                    if (s.SaveInterval is not (0 or 5 or 15 or 30))
                        s.SaveInterval = s.SaveInterval <= 0 ? 0 : 5;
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
