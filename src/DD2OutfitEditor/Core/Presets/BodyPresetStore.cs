using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 一条体型预设：名字 + 保存时的性别 / 面板模式 + 全量滑块 UI 值（`body-sliders.json` 的 key → UI 值）。
/// 只存保存当时的那个性别、那个模式这一份（不是男女 / 两模式各一份）。
/// </summary>
public sealed class BodyPreset
{
    public string Name { get; set; } = "";

    /// <summary>保存时的假人性别码：`M` / `F`。</summary>
    public string Gender { get; set; } = "F";

    /// <summary>保存时的面板模式：`sim`（模拟）/ `npc`（NPC 修改）。</summary>
    public string Mode { get; set; } = "sim";

    /// <summary>滑块 key → UI 值（全量滑块；读不到 / 缺键的滑块套用时回中性值）。</summary>
    public Dictionary<string, double> Values { get; set; } = new(StringComparer.Ordinal);

    public BodyPreset Clone() => new()
    {
        Name = Name,
        Gender = Gender,
        Mode = Mode,
        Values = new Dictionary<string, double>(Values, StringComparer.Ordinal),
    };
}

/// <summary>
/// 体型预设（用户集合数据）。唯一写在 exe 同级的 body-presets.json（和 favorites.json / settings.json 放一起；
/// 不放 data/ —— 那是「重建数据库」会清的缓存）。写盘走 <see cref="AtomicFile"/>；
/// 高版本文件照 <see cref="ViewerPrefs"/> 的做法：备份 + 本次只读不写。名字唯一（不分大小写、前后空白忽略）。
/// </summary>
public sealed class BodyPresetStore
{
    public const int CurrentVersion = 1;
    public const string FileName = "body-presets.json";

    private sealed class Payload
    {
        public int Version { get; set; } = CurrentVersion;
        public List<BodyPreset>? Presets { get; set; }
    }

    private readonly object _gate = new();
    private readonly List<BodyPreset> _items = [];
    private readonly string _path;
    private bool _newerOnDisk;

    public BodyPresetStore(string? filePath = null)
    {
        _path = filePath ?? Path.Combine(AppPaths.BaseDir, FileName);
        Load();
    }

    /// <summary>磁盘上是更高版本写的文件：本次只读，新建 / 删除都不生效、不落盘。</summary>
    public bool IsReadOnly
    {
        get { lock (_gate) return _newerOnDisk; }
    }

    public string FilePath => _path;

    /// <summary>预设集合变了（新建 / 删除后、落盘前后都发一次）。</summary>
    public event Action? Changed;

    /// <summary>全部预设（按保存顺序的副本；改它不影响存储）。</summary>
    public IReadOnlyList<BodyPreset> Presets
    {
        get { lock (_gate) return _items.Select(p => p.Clone()).ToList(); }
    }

    public int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    /// <summary>按名字找预设（去空白、不分大小写）；没有回 null。</summary>
    public BodyPreset? Find(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        lock (_gate)
        {
            var hit = _items.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return hit?.Clone();
        }
    }

    public bool Exists(string? name) => Find(name) != null;

    /// <summary>
    /// 新建预设（名字去空白；空名 / 重名 / 只读 → false、不落盘）。<paramref name="values"/> = 全量滑块 UI 值
    /// （非有限数值 / 空 key 丢掉）。<paramref name="gender"/> 只认 `M` / `F`，<paramref name="mode"/> 只认 `sim` / `npc`。
    /// </summary>
    public bool Add(string? name, string? gender, string? mode, IReadOnlyDictionary<string, double>? values)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || values == null) return false;
        var copy = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
            if (!string.IsNullOrEmpty(key) && double.IsFinite(value)) copy[key] = value;
        lock (_gate)
        {
            if (_newerOnDisk) return false;
            if (_items.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
            _items.Add(new BodyPreset
            {
                Name = name,
                Gender = gender is "M" or "F" ? gender : "F",
                Mode = mode is "npc" ? "npc" : "sim",
                Values = copy,
            });
            SaveLocked();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>删除指定名字的预设并立即落盘；没有这个预设 / 只读 → false。</summary>
    public bool Delete(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        bool removed;
        lock (_gate)
        {
            if (_newerOnDisk) return false;
            var index = _items.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            removed = index >= 0;
            if (removed)
            {
                _items.RemoveAt(index);
                SaveLocked();
            }
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var raw = File.ReadAllText(_path);
            var payload = JsonSerializer.Deserialize<Payload>(raw, JsonStyle.OmitNulls);
            if (payload == null) return;

            if (payload.Version > CurrentVersion)
            {
                AtomicFile.BackupText(_path, raw, "v" + payload.Version);
                _newerOnDisk = true;
                AppPaths.Log($"body-presets.json v{payload.Version} > v{CurrentVersion}（来自更新的版本）：本次只读且不写回，原文件已备份");
                return;
            }

            if (payload.Presets == null) return;
            foreach (var entry in payload.Presets)
            {
                if (entry == null) continue;
                var name = entry.Name?.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (_items.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                var copy = new Dictionary<string, double>(StringComparer.Ordinal);
                if (entry.Values != null)
                    foreach (var (key, value) in entry.Values)
                        if (!string.IsNullOrEmpty(key) && double.IsFinite(value)) copy[key] = value;
                _items.Add(new BodyPreset
                {
                    Name = name,
                    Gender = entry.Gender is "M" or "F" ? entry.Gender : "F",
                    Mode = entry.Mode is "npc" ? "npc" : "sim",
                    Values = copy,
                });
            }
        }
        catch (Exception e)
        {
            _items.Clear();
            AppPaths.Log("body-presets.json 读取失败（按空表处理）: " + e.Message);
        }
    }

    private void SaveLocked()
    {
        if (_newerOnDisk)
        {
            AppPaths.Log("body-presets.json 来自更高版本：本次只读，跳过保存");
            return;
        }
        try
        {
            var payload = new Payload
            {
                Version = CurrentVersion,
                Presets = _items.Select(p => p.Clone()).ToList(),
            };
            AtomicFile.WriteJson(_path, payload, JsonStyle.OmitNulls);
        }
        catch (Exception e)
        {
            AppPaths.Log("body-presets.json 写入失败: " + e.Message);
        }
    }
}
