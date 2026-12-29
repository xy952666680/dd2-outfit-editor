using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>一件导入资产的登记行（<c>data/imports/index.json</c> 的一行）。</summary>
public sealed record AssetRecord(
    [property: JsonPropertyName("id")] uint Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("part")] string? Part,
    [property: JsonPropertyName("gender")] string Gender,
    [property: JsonPropertyName("fp")] string Fp,
    [property: JsonPropertyName("material")] string? Material = null,
    [property: JsonPropertyName("source")] string? Source = null,
    [property: JsonPropertyName("importedAt")] string? ImportedAt = null);

/// <summary>
/// 导入资产的登记表 —— 只回答一件事：<b>这个 id 当初指向的是哪一份内容</b>。
///
/// 为什么要有它：新增/注销会让名字与编号被复用，而 id = <c>HashName(名字)</c>，
/// 所以「删了 9004 再导入又拿到 9004」时两件东西的 id 一模一样，光看 id 分不出
/// 「同一件」和「换过人」。内容特征（sha256）才是身份。
///
/// 存什么、不存什么：
/// <list type="bullet">
/// <item>存：id / 名字 / 编号 / 分类部位性别 / <b>fp（网格字节的 sha256）</b> / 材质名 / 原始网格名 / 导入时间。</item>
/// <item>不存引用关系 —— 它只能现算（<see cref="WorkspaceState.Referrers"/>），另存一份就是第二份真相。</item>
/// <item>不存 missing 状态 —— 目录在不在是磁盘事实，扫一遍就有，存下来只会漂。</item>
/// </list>
/// 注销 = 删行（引用清零之后才允许，见 <c>NewAssetState.Remove</c>），编号随即可以复用。
/// </summary>
public sealed class AssetRegistry
{
    public const int CurrentVersion = 1;

    private readonly object _gate = new();
    private List<AssetRecord> _rows = [];
    private bool _loaded;
    private bool _newerOnDisk;

    /// <summary>磁盘上的 index.json 来自更高版本：本次只读，Upsert / Remove 都不写回（原文件已备份）。</summary>
    public bool IsReadOnly
    {
        get { lock (_gate) { EnsureLoadedLocked(); return _newerOnDisk; } }
    }

    /// <summary><c>data/imports/index.json</c>：和资产目录放在一起，删目录不影响它。</summary>
    public static string FilePath => Path.Combine(AppPaths.DataDir, "imports", "index.json");

    public IReadOnlyList<AssetRecord> Rows
    {
        get { lock (_gate) { EnsureLoadedLocked(); return _rows.ToList(); } }
    }

    public AssetRecord? FindById(uint id)
    {
        lock (_gate) { EnsureLoadedLocked(); return _rows.FirstOrDefault(r => r.Id == id); }
    }

    public AssetRecord? FindByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = name.Trim();
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _rows.FirstOrDefault(r => string.Equals(r.Name, key, StringComparison.Ordinal));
        }
    }

    /// <summary>新增或覆盖一行（同 id / 同名都覆盖：等于「同一件换了一份内容」）。只读（更高版本）时不写盘。</summary>
    public void Upsert(AssetRecord row)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            _rows.RemoveAll(r => r.Id == row.Id || string.Equals(r.Name, row.Name, StringComparison.Ordinal));
            _rows.Add(row);
            SaveLocked();
        }
    }

    /// <summary>注销（删行）。调用方必须先确认没有引用 —— 判断只有一处，这里不做。</summary>
    public bool Remove(string name)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            if (_rows.RemoveAll(r => string.Equals(r.Name, name, StringComparison.Ordinal)) == 0) return false;
            SaveLocked();
            return true;
        }
    }

    /// <summary>文件内容的 sha256（十六进制小写）。边读边算，不把整个文件读进内存。</summary>
    public static string FingerprintOf(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            var raw = File.ReadAllText(FilePath);
            var payload = JsonSerializer.Deserialize<Payload>(raw, JsonStyle.Readable);
            if (payload == null) return;
            if (payload.Version > CurrentVersion)
            {
                BackupRaw(raw, "v" + payload.Version);
                _newerOnDisk = true;
                AppPaths.Log($"imports/index.json v{payload.Version} > v{CurrentVersion}（来自更新的版本）：本次只读且不写回，原文件已备份");
                return;
            }
            if (payload.Assets != null) _rows = payload.Assets;
        }
        catch (Exception e)
        {
            // 损坏：先备份再按空表处理，别让下一次保存把唯一的原文件盖掉
            try { BackupRaw(File.ReadAllText(FilePath), "corrupt"); } catch { /* 读不到就没办法备份了 */ }
            AppPaths.Log("asset registry unreadable（按空表处理，已备份）: " + e.Message);
            _rows = [];
        }
    }

    private static void BackupRaw(string raw, string tag)
    {
        try
        {
            var path = FilePath + "." + tag + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(path, raw, AtomicFile.Utf8NoBom);
        }
        catch (Exception e)
        {
            AppPaths.Log("asset registry backup failed: " + e.Message);
        }
    }

    private void SaveLocked()
    {
        if (_newerOnDisk)
        {
            AppPaths.Log("imports/index.json 来自更高版本：本次只读，跳过保存");
            return;
        }
        AtomicFile.WriteJson(FilePath, new Payload { Version = CurrentVersion, Assets = _rows }, JsonStyle.Readable);
    }

    private sealed class Payload
    {
        [JsonPropertyName("version")] public int Version { get; set; } = CurrentVersion;
        [JsonPropertyName("assets")] public List<AssetRecord>? Assets { get; set; }
    }
}
