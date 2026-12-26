using System.Globalization;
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

    /// <summary>收藏键：NPC = `npc:` + 角色 id（与 `样式|性别` 键空间不会撞）。</summary>
    public static string KeyOfNpc(uint id) => "npc:" + id.ToString(CultureInfo.InvariantCulture);
    public static string KeyOfNpc(NpcEntry npc) => KeyOfNpc(npc.Id);

    /// <summary>组件（网格）收藏键：`mesh:` + 网格名（如 `mesh:tops_003_am_f`；网格名自带性别后缀，不再带性别）。</summary>
    public static string KeyOfMesh(string mesh) => "mesh:" + mesh;

    /// <summary>动作收藏键：`anim:` + 动作集名 + `#` + motion 全名（如 `anim:ch00_000_com#ch00_000_com_idle_loop`）。</summary>
    public static string KeyOfAnim(string setName, string motionName) => "anim:" + setName + "#" + motionName;

    public bool IsFavorite(StyleRow row) => Contains(KeyOf(row));

    public bool IsFavoriteNpc(NpcEntry npc) => Contains(KeyOfNpc(npc));

    public bool IsFavoriteMesh(string mesh) => Contains(KeyOfMesh(mesh));

    public bool IsFavoriteAnim(string setName, string motionName) => Contains(KeyOfAnim(setName, motionName));

    public bool Contains(string key)
    {
        lock (_gate) return _keys.Contains(key);
    }

    public int Count
    {
        get { lock (_gate) return _keys.Count; }
    }

    /// <summary>切换收藏并立即落盘；返回切换后的状态（true = 现在已收藏）。</summary>
    public bool Toggle(StyleRow row) => ToggleKey(KeyOf(row));

    /// <summary>切换 NPC 收藏并立即落盘；返回切换后的状态。</summary>
    public bool ToggleNpc(NpcEntry npc) => ToggleKey(KeyOfNpc(npc));

    /// <summary>切换组件（网格）收藏并立即落盘；返回切换后的状态。</summary>
    public bool ToggleMesh(string mesh) => ToggleKey(KeyOfMesh(mesh));

    /// <summary>切换动作收藏并立即落盘；返回切换后的状态。</summary>
    public bool ToggleAnim(string setName, string motionName) => ToggleKey(KeyOfAnim(setName, motionName));

    private bool ToggleKey(string key)
    {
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

    /// <summary>收藏置顶（通用）：按 <paramref name="keyOf"/> 取键，收藏在前、其余在后，两组各自保持传入顺序。</summary>
    public List<T> Pin<T>(IEnumerable<T> items, Func<T, string> keyOf)
    {
        var source = items as IList<T> ?? items.ToList();
        HashSet<string> favorites;
        lock (_gate) favorites = new HashSet<string>(_keys, StringComparer.Ordinal);

        var pinned = new List<T>(source.Count);
        var rest = new List<T>(source.Count);
        foreach (var item in source)
        {
            if (favorites.Contains(keyOf(item))) pinned.Add(item);
            else rest.Add(item);
        }
        pinned.AddRange(rest);
        return pinned;
    }

    /// <summary>装备行收藏置顶（稳定排序，不改其它排序规则）。</summary>
    public List<StyleRow> Pin(IEnumerable<StyleRow> rows) => Pin(rows, KeyOf);

    /// <summary>NPC 行收藏置顶（稳定排序）。</summary>
    public List<NpcEntry> PinNpcs(IEnumerable<NpcEntry> entries) => Pin(entries, KeyOfNpc);

    /// <summary>NPC 外观行（<see cref="NpcRow"/>）收藏置顶：同一个 NPC 的每行按 NPC 键一起置顶（稳定排序）。</summary>
    public List<NpcRow> PinRows(IEnumerable<NpcRow> rows) => Pin(rows, r => KeyOfNpc(r.Npc));

    /// <summary>组件（网格）候选收藏置顶（稳定排序）。</summary>
    public List<string> PinMeshes(IEnumerable<string> meshes) => Pin(meshes, KeyOfMesh);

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
