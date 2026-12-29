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

    /// <summary>磁盘上是更高版本写的文件：本次只读，任何切换都不生效、不落盘。</summary>
    public bool IsReadOnly
    {
        get { lock (_gate) return _newerOnDisk; }
    }

    public string FilePath => _path;

    /// <summary>收藏集合变了（切换后、落盘前后都发一次）。</summary>
    public event Action? Changed;

    /// <summary>收藏键只有这一处：`样式|性别`（与 edits.json / 锁表的行键同格式）。</summary>
    public static string KeyOf(StyleRow row) => row.Style + "|" + row.Gender;

    /// <summary>
    /// 收藏键：NPC 外观条目 = `npc:` + 角色 id + `#p` + 外观编号（**1 起**，与界面 P1/P2 一致）。
    /// 同一 NPC 的每份外观各收各的（不是按 `npc:<id>` 整只 NPC 收藏）。
    /// </summary>
    public static string KeyOfNpcAppearance(uint id, int appearanceIndex) =>
        "npc:" + id.ToString(CultureInfo.InvariantCulture) + "#p" +
        (appearanceIndex + 1).ToString(CultureInfo.InvariantCulture);

    public static string KeyOfNpcAppearance(NpcRow row) => KeyOfNpcAppearance(row.Id, row.Appearance.Index);

    /// <summary>旧版按整只 NPC 收藏的键（`npc:<id>`，没有 `#pN`）：载入时丢弃，不再识别。</summary>
    private static bool IsLegacyNpcKey(string key) =>
        key.StartsWith("npc:", StringComparison.Ordinal) && !key.Contains("#p", StringComparison.Ordinal);

    /// <summary>组件（网格）收藏键：`mesh:` + 网格名（如 `mesh:tops_003_am_f`；网格名自带性别后缀，不再带性别）。</summary>
    public static string KeyOfMesh(string mesh) => "mesh:" + mesh;

    /// <summary>动作收藏键：`anim:` + 动作集名 + `#` + motion 全名（如 `anim:ch00_000_com#ch00_000_com_idle_loop`）。</summary>
    public static string KeyOfAnim(string setName, string motionName) => "anim:" + setName + "#" + motionName;

    public bool IsFavorite(StyleRow row) => Contains(KeyOf(row));

    public bool IsFavoriteNpcAppearance(uint id, int appearanceIndex) => Contains(KeyOfNpcAppearance(id, appearanceIndex));

    public bool IsFavoriteNpcAppearance(NpcRow row) => Contains(KeyOfNpcAppearance(row));

    /// <summary>该 NPC 的任一外观被收藏？（导出弹窗 NPC 列 = 「NPC · 套N」、克隆来源下拉只列 NPC，都没有外观维度，用这个口径）</summary>
    public bool IsFavoriteAnyAppearance(uint id, int appearanceCount)
    {
        lock (_gate)
        {
            for (var i = 0; i < Math.Max(1, appearanceCount); i++)
                if (_keys.Contains(KeyOfNpcAppearance(id, i))) return true;
        }
        return false;
    }

    public bool IsFavoriteAnyAppearance(NpcEntry npc) =>
        IsFavoriteAnyAppearance(npc.Id, npc.AllAppearances.Count);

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

    /// <summary>切换 NPC 外观条目收藏并立即落盘；返回切换后的状态。</summary>
    public bool ToggleNpcAppearance(NpcRow row) => ToggleKey(KeyOfNpcAppearance(row));

    public bool ToggleNpcAppearance(uint id, int appearanceIndex) => ToggleKey(KeyOfNpcAppearance(id, appearanceIndex));

    /// <summary>切换组件（网格）收藏并立即落盘；返回切换后的状态。</summary>
    public bool ToggleMesh(string mesh) => ToggleKey(KeyOfMesh(mesh));

    /// <summary>切换动作收藏并立即落盘；返回切换后的状态。</summary>
    public bool ToggleAnim(string setName, string motionName) => ToggleKey(KeyOfAnim(setName, motionName));

    private bool ToggleKey(string key)
    {
        bool nowFavorite;
        lock (_gate)
        {
            // 只读（更高版本文件）：内存里也不切换，免得「星标亮着重启就没了」
            if (_newerOnDisk) return _keys.Contains(key);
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

    /// <summary>NPC 列表（没有外观维度：克隆来源下拉）收藏置顶：该 NPC 任一外观被收藏即置顶（稳定排序）。</summary>
    public List<NpcEntry> PinNpcs(IEnumerable<NpcEntry> entries)
    {
        var source = entries as IList<NpcEntry> ?? entries.ToList();
        HashSet<string> favorites;
        lock (_gate) favorites = new HashSet<string>(_keys, StringComparer.Ordinal);

        var pinned = new List<NpcEntry>(source.Count);
        var rest = new List<NpcEntry>(source.Count);
        foreach (var entry in source)
        {
            var hit = false;
            var count = Math.Max(1, entry.AllAppearances.Count);
            for (var i = 0; i < count && !hit; i++)
                hit = favorites.Contains(KeyOfNpcAppearance(entry.Id, i));
            (hit ? pinned : rest).Add(entry);
        }
        pinned.AddRange(rest);
        return pinned;
    }

    /// <summary>NPC 外观行（<see cref="NpcRow"/>）收藏置顶：按外观条目键，同 NPC 的其它外观行不受影响（稳定排序）。</summary>
    public List<NpcRow> PinRows(IEnumerable<NpcRow> rows) => Pin(rows, KeyOfNpcAppearance);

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
            var legacy = 0;
            foreach (var key in payload.Items)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (IsLegacyNpcKey(key)) { legacy++; continue; }   // 旧版按整只 NPC 收藏的键：丢弃（下次写盘自然消失）
                _keys.Add(key);
            }
            if (legacy > 0)
                AppPaths.Log($"favorites.json：忽略 {legacy} 个旧 NPC 收藏键（npc:<id>，现按外观条目 npc:<id>#pN）");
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
