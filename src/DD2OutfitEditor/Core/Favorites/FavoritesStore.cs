using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 装备收藏（按行：`样式|性别`）。唯一写在 exe 同级的 favorites.json（和 prefs.json / settings.json 放一起；
/// 不放 data/ —— 那是「重建数据库」会清的缓存）。写盘走 <see cref="AtomicFile"/>；
/// 高版本文件照 <see cref="ViewerPrefs"/> 的做法：备份 + 本次只读不写。
///
/// 排序规则只有这个类的 <see cref="Pin"/> 一份：收藏在前、其余在后，两组各自保持原顺序。
/// </summary>
public sealed class FavoritesStore
{
    public const int CurrentVersion = 1;
    private const string FileName = "favorites.json";

    private sealed class Payload
    {
        public int Version { get; set; } = CurrentVersion;
        public List<string>? Items { get; set; }
    }

    private readonly object _gate = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly string _path;
    private bool _newerOnDisk;

    public FavoritesStore(string? filePath = null)
    {
        _path = filePath ?? Path.Combine(AppPaths.BaseDir, FileName);
        Load();
    }

    public string FilePath => _path;

    /// <summary>收藏集合变了（切换后、落盘前后都发一次）。</summary>
    public event Action? Changed;

    /// <summary>收藏键只有这一处：`样式|性别`（与 edits.json / 锁表的行键同格式）。</summary>
    public static string KeyOf(StyleRow row) => row.Style + "|" + row.Gender;

    public bool IsFavorite(StyleRow row) => Contains(KeyOf(row));

    public bool Contains(string key)
    {
        lock (_gate) return _keys.Contains(key);
    }

    public int Count
    {
        get { lock (_gate) return _keys.Count; }
    }

    /// <summary>切换收藏并立即落盘；返回切换后的状态（true = 现在已收藏）。</summary>
    public bool Toggle(StyleRow row)
    {
        var key = KeyOf(row);
        bool nowFavorite;
        lock (_gate)
        {
            if (_keys.Remove(key))
            {
                nowFavorite = false;
            }
            else
            {
                _keys.Add(key);
                nowFavorite = true;
            }
            SaveLocked();
        }
        Changed?.Invoke();
        return nowFavorite;
    }

    /// <summary>收藏置顶：收藏行在前、其余在后，两组各自保持传入顺序（稳定排序，不改其它排序规则）。</summary>
    public List<StyleRow> Pin(IEnumerable<StyleRow> rows)
    {
        var source = rows as IList<StyleRow> ?? rows.ToList();
        HashSet<string> favorites;
        lock (_gate) favorites = new HashSet<string>(_keys, StringComparer.Ordinal);

        var pinned = new List<StyleRow>(source.Count);
        var rest = new List<StyleRow>(source.Count);
        foreach (var row in source)
        {
            if (favorites.Contains(KeyOf(row))) pinned.Add(row);
            else rest.Add(row);
        }
        pinned.AddRange(rest);
        return pinned;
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
                BackupRaw(raw, payload.Version);
                _newerOnDisk = true;
                AppPaths.Log($"favorites.json v{payload.Version} > v{CurrentVersion}（来自更新的版本）：本次只读且不写回，原文件已备份");
                return;
            }

            if (payload.Items == null) return;
            foreach (var key in payload.Items)
            {
                if (!string.IsNullOrWhiteSpace(key)) _keys.Add(key);
            }
        }
        catch (Exception e)
        {
            _keys.Clear();
            AppPaths.Log("favorites.json 读取失败（按空表处理）: " + e.Message);
        }
    }

    private void SaveLocked()
    {
        if (_newerOnDisk)
        {
            AppPaths.Log("favorites.json 来自更高版本：本次只读，跳过保存");
            return;
        }
        try
        {
            var payload = new Payload
            {
                Version = CurrentVersion,
                Items = _keys.OrderBy(key => key, StringComparer.Ordinal).ToList(),
            };
            AtomicFile.WriteJson(_path, payload, JsonStyle.OmitNulls);
        }
        catch (Exception e)
        {
            AppPaths.Log("favorites.json 写入失败: " + e.Message);
        }
    }

    private void BackupRaw(string raw, int version)
    {
        try
        {
            var path = _path + ".v" + version + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(path, raw, AtomicFile.Utf8NoBom);
        }
        catch (Exception e)
        {
            AppPaths.Log("favorites.json backup failed: " + e.Message);
        }
    }
}
