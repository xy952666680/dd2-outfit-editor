using System.Text.Json;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 导入资产清单目录（第3批 3A）：扫 <c>data/imports/*/asset.json</c>、登记表 Missing 行、缓存失效、
/// 旧数据修复（截断 Files / 登记表缺行）与登记到 AppHost 候选/文件索引；共享锁 <see cref="Gate"/>。
/// </summary>
public sealed class AssetCatalog
{
    /// <summary>导入资产的壳的形状版本：skin_id 规则、mdf2 副本、clsp/chain 借用规则一改就 +1，启动时按它重做旧资产。</summary>
    public const int ShapeVersion = 9;

    /// <summary>manifest 的 <c>Origin</c>：导出时跨槽自动生成的副本用这个值（手动导入留空）。</summary>
    public const string OriginAuto = "auto";

    private readonly AppHost _host;
    private readonly object _gate = new();
    private List<NewAssetManifest>? _manifests;

    public AssetCatalog(AppHost host) => _host = host;

    public object Gate => _gate;

    public static string RootDir => Path.Combine(AppPaths.DataDir, "imports");

    /// <summary>资产名就是 data/imports/ 下的目录名：只许单段名字（不许分隔符 / 盘符 / .. —— Remove 会照它递归删目录）。</summary>
    public static bool IsSafeAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['/', '\\']) < 0
        && name.Contains("..") == false
        && name != ".";

    public void InvalidateLocked() => _manifests = null;

    public IReadOnlyList<NewAssetManifest> Assets
    {
        get
        {
            lock (_gate)
            {
                var list = LoadLocked();
                // 目录可能在这一秒被外面删掉：每次取列表都按磁盘现状纠正一遍
                // （每行一次 Directory.Exists，几十行，可忽略；不纠正就会「自己消失了还看不出来」）
                return list.Select(m => m.Missing || Directory.Exists(Path.Combine(RootDir, m.Name))
                        ? m
                        : m with { Missing = true, Files = [] })
                    .ToList();
            }
        }
    }

    /// <summary>
    /// 按磁盘现状重建「候选名单 + 文件索引」。外部删了目录之后，导入/打包前必须先走这一下，
    /// 否则缺失的资产还挂在候选里（下拉能选到、选了却取不到网格）。
    /// </summary>
    public void Refresh()
    {
        lock (_gate) _manifests = null;
        ApplyToHost();
    }

    /// <summary>
    /// 修被截断的 <c>asset.json</c> 的 <c>Files</c>：旧版 <see cref="WriteMesh"/> 把 Files 写成了只有网格一条
    /// （原版 7 个文件的资产 → 打包只带 .mesh，缺 pfb 壳 / prefab 登记 / mdf2 / clsp → 游戏里整部位不渲染）。
    /// 磁盘上还在的文件补回 Files（asset.json 自身不算）；幂等。
    /// </summary>
    internal void HealTruncatedFiles()
    {
        List<NewAssetManifest> list;
        lock (_gate) list = LoadLocked().ToList();
        var healed = 0;
        foreach (var manifest in list)
        {
            if (manifest.Missing) continue;
            var dir = Path.Combine(RootDir, manifest.Name);
            if (!Directory.Exists(dir)) continue;
            var have = new HashSet<string>(manifest.Files, StringComparer.Ordinal);
            var missing = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
                .Where(rel => !string.Equals(rel, "asset.json", StringComparison.OrdinalIgnoreCase))
                .Where(rel => !have.Contains(rel))
                .Order(StringComparer.Ordinal)
                .ToList();
            if (missing.Count == 0) continue;
            var next = manifest with { Files = [.. manifest.Files, .. missing] };
            try
            {
                AtomicFile.WriteText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(next, NewAssetManifest.Json));
                healed++;
                AppPaths.Log($"asset manifest files healed: {manifest.Name} +{missing.Count} [{string.Join(", ", missing)}]");
            }
            catch (Exception e)
            {
                AppPaths.Log($"asset manifest heal failed {manifest.Name}: {e.Message}");
            }
        }
        if (healed > 0) _manifests = null;
    }

    /// <summary>
    /// 给「本次改动之前导入」的老资产补登记行（它们有 asset.json 但没有 fp）。
    /// 不补的话出包比对对它们永远放行 —— 等于这批资产没有保护。幂等，只算一次。
    /// </summary>
    internal void BackfillRegistry()
    {
        foreach (var manifest in Assets)
        {
            if (manifest.Missing) continue;
            if (_host.Assets.FindById(manifest.Id) != null) continue;
            var meshRel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (meshRel == null) continue;
            var path = Path.Combine(RootDir, manifest.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) continue;
            try
            {
                _host.Assets.Upsert(new AssetRecord(
                    manifest.Id, manifest.Name, manifest.Number, manifest.Category ?? "", manifest.Part, manifest.Gender,
                    AssetRegistry.FingerprintOf(path), manifest.Material, manifest.Source,
                    DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
                AppPaths.Log($"asset registry backfilled: {manifest.Name} (id {manifest.Id})");
            }
            catch (Exception e)
            {
                AppPaths.Log($"asset registry backfill failed {manifest.Name}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 名字进候选、目录进文件索引。索引这一步不能省：
    /// 不进 <see cref="GameFiles"/> 的 loose 表，/api/mesh 取不到网格字节 →
    /// 3D 不显示、材质反查不到、掩码算不出来，用户看到的就是「导入进去没效果」。
    /// </summary>
    internal void ApplyToHost()
    {
        // 只登记真实存在的：缺失的资产不能进候选列表（否则下拉里会出现一个选不中的幽灵），
        // 它的名字也就在 NameTable 里查不到 → 出包时被悬空检测抓住。
        var manifests = Assets.Where(m => !m.Missing).ToList();
        _host.SetImportedMeshes(manifests.Select(m => m.Name));
        _host.Files.SetImportRoots(manifests.Select(m => Path.Combine(RootDir, m.Name)));
    }

    internal List<NewAssetManifest> LoadLocked()
    {
        if (_manifests != null) return _manifests;

        var list = new List<NewAssetManifest>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(RootDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(RootDir))
            {
                var file = Path.Combine(dir, "asset.json");
                if (!File.Exists(file)) continue;
                try
                {
                    var manifest = JsonSerializer.Deserialize<NewAssetManifest>(
                        File.ReadAllText(file), NewAssetManifest.Json);
                    if (manifest != null && !string.IsNullOrWhiteSpace(manifest.Name))
                    {
                        list.Add(manifest);
                        seen.Add(manifest.Name);
                    }
                }
                catch (Exception e)
                {
                    AppPaths.Log($"New asset manifest unreadable: {file} ({e.Message})");
                }
            }
        }

        // 登记表里有、目录里没有 = 被外面删掉了。仍然列出来（标 Missing），
        // 否则用户看到的是「资产自己消失了」，而实际上它还可能被好几个样式引用着。
        foreach (var row in _host.Assets.Rows)
        {
            if (seen.Contains(row.Name)) continue;
            list.Add(new NewAssetManifest(
                row.Name, row.Id, row.Category, row.Part, row.Gender, row.Number,
                row.Material, null, [], null, ShapeVersion, row.Source) { Missing = true });
        }

        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        _manifests = list;
        return list;
    }
}
