using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// data/npc-edits.json 的读写：NPC 修改点「应用」后立即落盘的已应用改动
/// （套槽位覆盖 / 头发覆盖 / 体型覆盖，形状 = <c>NpcPresetState</c> 的 `_applied` / `_hairApplied` / `_bodyApplied`）。
/// 只存相对原表的差异；原子写走 <see cref="AtomicFile"/>；版本更高的文件只备份、本次只读不写。
/// </summary>
public sealed class NpcEditStore
{
    private readonly object _ioLock = new();

    public NpcEditStore(string? dir = null)
    {
        var targetDir = dir ?? AppPaths.DataDir;
        FilePath = Path.Combine(targetDir, "npc-edits.json");
    }

    public string FilePath { get; }

    /// <summary>最近一次写盘的失败原因；成功后清空。</summary>
    public string? LastError { get; private set; }

    /// <summary>最近一次读盘被判定为「来自更新版本」时的备份路径；正常为 null。</summary>
    public string? LastBackupPath { get; private set; }

    /// <summary>读盘告警：`newer_version` / `migrated` / null。</summary>
    public string? LoadWarning { get; private set; }

    /// <summary>磁盘上是更高版本写下的文件：本次只读，Save 一律不写（别把新字段盖掉）。</summary>
    private volatile bool _newerOnDisk;

    public NpcEditsPayload? Load()
    {
        LastBackupPath = null;
        LoadWarning = null;
        _newerOnDisk = false;
        try
        {
            string? raw;
            lock (_ioLock)
                raw = File.Exists(FilePath) ? File.ReadAllText(FilePath, Encoding.UTF8) : null;
            if (raw == null) return null;

            var payload = JsonSerializer.Deserialize<NpcEditsPayload>(raw, JsonStyle.Compact);
            if (payload == null) return null;

            if (payload.Version > NpcEditsPayload.CurrentVersion)
            {
                LastBackupPath = Backup(raw, "v" + payload.Version);
                LoadWarning = "newer_version";
                _newerOnDisk = true;
                AppPaths.Log($"npc-edits.json v{payload.Version} > v{NpcEditsPayload.CurrentVersion}, skipped; backup={LastBackupPath}");
                return null;
            }

            if (payload.Version < NpcEditsPayload.CurrentVersion)
            {
                LastBackupPath = Backup(raw, "v" + payload.Version);
                LoadWarning = "migrated";
                payload.Version = NpcEditsPayload.CurrentVersion;
            }

            payload.Costumes ??= new Dictionary<uint, Dictionary<int, Dictionary<string, string?>>>();
            payload.Hair ??= new Dictionary<uint, Dictionary<int, string?>>();
            payload.Body ??= new Dictionary<uint, Dictionary<int, Dictionary<string, double>>>();
            return payload;
        }
        catch (Exception e)
        {
            AppPaths.Log("Reading npc-edits.json failed: " + e.Message);
            return null;
        }
    }

    /// <summary>写盘；失败不抛（原因进 <see cref="LastError"/>），返回是否成功。</summary>
    public bool Save(NpcEditsPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (_newerOnDisk)
        {
            LastError = "npc-edits.json 来自更高版本：本次只读，跳过保存";
            AppPaths.Log(LastError);
            return false;
        }
        try
        {
            payload.Version = NpcEditsPayload.CurrentVersion;
            payload.SavedAt = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            var json = JsonSerializer.Serialize(payload, JsonStyle.Compact);
            lock (_ioLock) AtomicFile.WriteText(FilePath, json);
            LastError = null;
            return true;
        }
        catch (Exception e)
        {
            LastError = e.Message;
            AppPaths.Log("Saving npc-edits failed: " + e.Message);
            return false;
        }
    }

    /// <summary>把磁盘上的原文另存一份（同目录、带版本和时分秒），返回路径；失败返回 null 并记日志。</summary>
    private string? Backup(string raw, string tag)
    {
        try
        {
            var path = FilePath + "." + tag + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(path, raw, AtomicFile.Utf8NoBom);
            return path;
        }
        catch (Exception e)
        {
            AppPaths.Log("npc-edits.json backup failed: " + e.Message);
            return null;
        }
    }
}

public sealed class NpcEditsPayload
{
    /// <summary>当前写入的格式版本。读盘时版本更高的文件只备份、不载入。</summary>
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonPropertyName("savedAt")]
    public string SavedAt { get; set; } = "";

    /// <summary>npcId → 套下标 → 分类 → 样式名（null = 不穿）。</summary>
    [JsonPropertyName("costumes")]
    public Dictionary<uint, Dictionary<int, Dictionary<string, string?>>> Costumes { get; set; } = new();

    /// <summary>npcId → 外观下标 → 发型网格名（null = 无发型）。</summary>
    [JsonPropertyName("hair")]
    public Dictionary<uint, Dictionary<int, string?>> Hair { get; set; } = new();

    /// <summary>npcId → 外观下标 → 滑块 key → UI 值。</summary>
    [JsonPropertyName("body")]
    public Dictionary<uint, Dictionary<int, Dictionary<string, double>>> Body { get; set; } = new();
}
