using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// data/edits.json 的读写与差异贴回。文件格式保持旧 core/edits.js 的原样，
/// 只存相对原始快照的差异，避免把整张样式表写进磁盘。
/// </summary>
public sealed class EditStore
{
    private readonly object _ioLock = new();

    public EditStore(string? dir = null)
    {
        var targetDir = dir ?? AppPaths.DataDir;
        FilePath = Path.Combine(targetDir, "edits.json");
    }

    public string FilePath { get; }

    /// <summary>最近一次写盘的失败原因；成功后清空。UI 靠它告诉用户「改动还没落盘」。</summary>
    public string? LastError { get; private set; }

    /// <summary>最近一次读盘被判定为「来自更新版本 / 已迁移 / 损坏」时的备份路径；正常为 null。</summary>
    public string? LastBackupPath { get; private set; }

    /// <summary>读盘告警：`newer_version`（未载入，只留备份）/ `corrupt`（解析失败，已备份原文当空表）/ `migrated`（已升级）/ null。</summary>
    public string? LoadWarning { get; private set; }

    public string? ReadRaw()
    {
        lock (_ioLock)
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath, Encoding.UTF8) : null;
        }
    }

    /// <summary>原子写盘：进程在写盘中途退出也不会留下半个 JSON（实现只有 Core/AtomicFile.cs 一份）。</summary>
    public void SaveRaw(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        // 锁留着：同一进程里两次保存并发时，AtomicFile 各自建临时文件会互相踩（后者盖掉前者的半截）
        lock (_ioLock)
        {
            AtomicFile.WriteText(FilePath, json);
        }
    }

    public EditsPayload? Load()
    {
        LastBackupPath = null;
        LoadWarning = null;
        string? raw;
        try
        {
            raw = ReadRaw();
        }
        catch (Exception e)
        {
            AppPaths.Log("Reading edits.json failed: " + e.Message);
            return null;
        }
        if (raw == null) return null;
        try
        {
            var payload = JsonSerializer.Deserialize<EditsPayload>(raw, JsonStyle.Compact);
            if (payload == null) return null;

            if (payload.Version > EditsPayload.CurrentVersion)
            {
                // 更新版本写的文件 → 字段语义未知：不猜、不清空，原样留一份备份后当空表
                LastBackupPath = Backup(raw, "v" + payload.Version);
                LoadWarning = "newer_version";
                AppPaths.Log($"edits.json v{payload.Version} > v{EditsPayload.CurrentVersion}, skipped; backup={LastBackupPath}");
                return null;
            }

            if (payload.Version < EditsPayload.CurrentVersion)
            {
                LastBackupPath = Backup(raw, "v" + payload.Version);
                var from = payload.Version;
                payload = Migrate(payload);
                LoadWarning = "migrated";
                AppPaths.Log($"edits.json migrated v{from} -> v{EditsPayload.CurrentVersion}; backup={LastBackupPath}");
            }

            payload.Styles ??= new Dictionary<string, Dictionary<string, JsonElement>>();
            return payload;
        }
        catch (Exception e)
        {
            // 坏 JSON 不能静默当空表：先原样留一份备份再按空表继续（否则下次保存会把用户改动盖掉）
            LastBackupPath = Backup(raw, "corrupt");
            LoadWarning = "corrupt";
            AppPaths.Log($"edits.json unreadable ({e.GetType().Name}: {e.Message}); backup={LastBackupPath}");
            return null;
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
            AppPaths.Log("edits.json backup failed: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// 版本升级钩子：只有真正加/改字段时才在这里逐级升级。
    /// 现在 EditsPayload.CurrentVersion = 1，任何更旧的文件都能直接当 v1 用。
    /// </summary>
    private static EditsPayload Migrate(EditsPayload payload)
    {
        payload.Version = EditsPayload.CurrentVersion;
        return payload;
    }

    /// <summary>写盘；失败不抛（原因进 <see cref="LastError"/>），返回是否成功。</summary>
    public bool Save(EditsPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            SaveRaw(JsonSerializer.Serialize(payload, JsonStyle.Compact));
            LastError = null;
            return true;
        }
        catch (Exception e)
        {
            LastError = e.Message;
            AppPaths.Log("Saving edits failed: " + e.Message);
            return false;
        }
    }

    /// <summary>收集全部未锁定、且相对原始快照有差异的样式。</summary>
    public static EditsPayload Collect(
        IEnumerable<StyleRow> rows,
        Func<StyleRow, StyleRow?> originalOf,
        Func<StyleRow, bool> isLocked,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(originalOf);
        ArgumentNullException.ThrowIfNull(isLocked);

        var payload = new EditsPayload
        {
            Version = 1,
            SavedAt = ToIsoString(now ?? DateTimeOffset.UtcNow),
        };

        foreach (var row in rows)
        {
            if (row is null || isLocked(row)) continue;
            var original = originalOf(row);
            if (original == null) continue;

            var parts = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (part, slots) in row.Parts ?? new Dictionary<string, PartSlots>())
            {
                original.Parts.TryGetValue(part, out var originalSlots);
                var values = new string[PartSlots.Count];
                var changed = false;

                for (var i = 0; i < PartSlots.Count; i++)
                {
                    var value = slots?[i] ?? "";
                    values[i] = value;
                    if (!string.Equals(originalSlots?[i] ?? "", value, StringComparison.Ordinal)) changed = true;
                }

                if (changed)
                    parts[part] = JsonSerializer.SerializeToElement(values, JsonStyle.Compact);
            }

            foreach (var (key, value) in row.Extra ?? new Dictionary<string, string>())
            {
                var originalValue = original.Extra != null && original.Extra.TryGetValue(key, out var oldValue)
                    ? oldValue
                    : "";
                var currentValue = value ?? "";
                if (string.Equals(originalValue ?? "", currentValue, StringComparison.Ordinal)) continue;
                parts[StyleDiff.ExtraPrefix + key] = JsonSerializer.SerializeToElement(currentValue, JsonStyle.Compact);
            }

            if (parts.Count > 0)
                payload.Styles[row.Style + "|" + row.Gender] = parts;
        }

        return payload;
    }

    /// <summary>与旧 applyEdits 一样按“样式名|性别”匹配；找不到的样式整条跳过。</summary>
    public (int Styles, int Slots) Apply(EditsPayload payload, IDictionary<string, StyleRow> workingByKey)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(workingByKey);
        if (payload.Styles == null) return (0, 0);

        var hitStyles = 0;
        var changedSlots = 0;
        foreach (var (styleKey, parts) in payload.Styles)
        {
            if (!workingByKey.TryGetValue(styleKey, out var row)) continue;
            hitStyles++;
            if (parts == null) continue;

            foreach (var (key, value) in parts)
            {
                if (key.StartsWith(StyleDiff.ExtraPrefix, StringComparison.Ordinal))
                {
                    var field = key[StyleDiff.ExtraPrefix.Length..];
                    row.Extra ??= new Dictionary<string, string>();
                    var incoming = JsonValueToString(value);
                    var current = row.Extra.TryGetValue(field, out var oldValue) ? oldValue ?? "" : "";
                    if (!string.Equals(current, incoming, StringComparison.Ordinal))
                    {
                        row.Extra[field] = incoming;
                        changedSlots++;
                    }
                    continue;
                }

                if (!row.Parts.TryGetValue(key, out var destination) ||
                    value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var index = 0;
                foreach (var element in value.EnumerateArray())
                {
                    if (index >= PartSlots.Count) break;
                    var incoming = JsonValueToString(element);
                    var current = destination[index] ?? "";
                    if (!string.Equals(current, incoming, StringComparison.Ordinal))
                    {
                        destination[index] = incoming;
                        changedSlots++;
                    }
                    index++;
                }
            }
        }

        return (hitStyles, changedSlots);
    }

    private static string ToIsoString(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>旧 edits 里的值基本都是字符串；这里也兜住手改文件里出现的数字/布尔。</summary>
    private static string JsonValueToString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        JsonValueKind.Undefined => "",
        _ => value.GetRawText(),
    };
}

public sealed class EditsPayload
{
    /// <summary>当前写入的格式版本。读盘时版本更高的文件只备份、不载入。</summary>
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonPropertyName("savedAt")]
    public string SavedAt { get; set; } = "";

    [JsonPropertyName("styles")]
    public Dictionary<string, Dictionary<string, JsonElement>> Styles { get; set; } = new();
}
