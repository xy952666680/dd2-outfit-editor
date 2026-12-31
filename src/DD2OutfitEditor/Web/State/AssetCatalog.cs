using System.Text.Json;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 资产两库的清单目录（第3批 3A；两库版）：
/// <list type="bullet">
/// <item><b>导入库</b> <c>data/imports/</c>：只放手动导入的原件（导入后不可变，<c>Kind</c> 为空）；</item>
/// <item><b>导出库</b> <c>data/exports/</c>：所有派生件——原版改组覆盖件（<c>replace</c>）/ 导入件改组副本（<c>edited</c>）/ 跨槽生成件（<c>cross-slot</c>）。</item>
/// </list>
/// 两库可以同名同 id 并存（edited / replace 沿用源名）：生效优先级 = 导出库 &gt; 导入库 &gt; pak
/// （<see cref="ApplyToHost"/> 按 导入库 → 导出库 的顺序挂 <see cref="GameFiles.SetImportRoots"/>，后挂的覆盖先挂的）。
/// 共享锁 <see cref="Gate"/>；扫盘 / 登记表缺行 / 截断清单修复 / 登记到 AppHost 候选与文件索引都在本类。
/// </summary>
public sealed class AssetCatalog
{
    /// <summary>导入资产的壳的形状版本：skin_id 规则、mdf2 副本、clsp/chain 借用规则一改就 +1，启动时按它重做旧资产。</summary>
    public const int ShapeVersion = 9;

    /// <summary>导出库派生件种类：原版网格改组覆盖件 / 导入件改组副本 / 跨槽生成件（清单 <c>Kind</c>）。</summary>
    public const string KindReplace = "replace";
    public const string KindEdited = "edited";
    public const string KindCrossSlot = "cross-slot";

    private readonly AppHost _host;
    private readonly object _gate = new();
    private List<NewAssetManifest>? _manifests;

    public AssetCatalog(AppHost host) => _host = host;

    public object Gate => _gate;

    /// <summary>导入库根：只放手动导入的原件。</summary>
    public static string RootDir => Path.Combine(AppPaths.DataDir, "imports");

    /// <summary>导出库根：所有派生件（replace / edited / cross-slot）。</summary>
    public static string ExportRootDir => Path.Combine(AppPaths.DataDir, "exports");

    /// <summary>清单属于哪个库根：Kind 为空 = 导入库，非空 = 导出库。</summary>
    public static string RootFor(string? kind) => string.IsNullOrEmpty(kind) ? RootDir : ExportRootDir;

    /// <summary>资产名就是库下的目录名：只许单段名字（不许分隔符 / 盘符 / .. —— 删除会照它递归删目录）。</summary>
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
                // 目录可能在这一秒被外面删掉：每次取列表都按磁盘现状纠正一遍（各看自己那个库根）
                return list.Select(m => m.Missing || Directory.Exists(Path.Combine(RootFor(m.Kind), m.Name))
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

    /// <summary>由导入原件派生出来的导出库件名字（改组件 / 跨槽件；引用计数与删除保护用）。</summary>
    public IReadOnlyList<string> DerivedChildrenOf(string sourceName)
    {
        lock (_gate)
        {
            return LoadLocked()
                .Where(m => m.IsDerived && !m.Missing && string.Equals(m.From, sourceName, StringComparison.Ordinal))
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// 修被截断的 <c>asset.json</c> 的 <c>Files</c>（旧版 <see cref="MeshWriteStore.WriteMesh"/> 截成只有网格一条）：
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
            var dir = Path.Combine(RootFor(manifest.Kind), manifest.Name);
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
            var path = Path.Combine(RootFor(manifest.Kind), manifest.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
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
    /// 名字进候选、目录进文件索引（导出库排在后 → 同名时导出库覆盖导入库）。
    /// 索引这一步不能省：不进 <see cref="GameFiles"/> 的 loose 表，/api/mesh 取不到网格字节 →
    /// 3D 不显示、材质反查不到、掩码算不出来，用户看到的就是「导入进去没效果」。
    /// </summary>
    internal void ApplyToHost()
    {
        var manifests = Assets.Where(m => !m.Missing).ToList();
        _host.SetImportedMeshes(manifests.Select(m => m.Name).Distinct(StringComparer.Ordinal));
        var roots = new List<string>();
        foreach (var m in manifests.Where(m => m.IsImport)) roots.Add(Path.Combine(RootDir, m.Name));
        foreach (var m in manifests.Where(m => m.IsDerived)) roots.Add(Path.Combine(ExportRootDir, m.Name));
        _host.Files.SetImportRoots(roots);
    }

    internal List<NewAssetManifest> LoadLocked()
    {
        if (_manifests != null) return _manifests;

        var list = new List<NewAssetManifest>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        ScanRoot(RootDir, kindDefault: null, list, seen);
        ScanRoot(ExportRootDir, kindDefault: null, list, seen);

        // 登记表里有、两库目录里都没有 = 被外面删掉了。仍然列出来（标 Missing），
        // 否则用户看到的是「资产自己消失了」，而实际上它还可能被好几个样式引用着。
        foreach (var row in _host.Assets.Rows)
        {
            if (seen.Contains(row.Name)) continue;
            list.Add(new NewAssetManifest(
                row.Name, row.Id, row.Category, row.Part, row.Gender, row.Number,
                row.Material, null, [], null, ShapeVersion, row.Source) { Missing = true });
        }

        _manifests = list;
        return list;
    }

    private static void ScanRoot(string root, string? kindDefault, List<NewAssetManifest> list, HashSet<string> seen)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var file = Path.Combine(dir, "asset.json");
            if (!File.Exists(file)) continue;
            try
            {
                var manifest = JsonSerializer.Deserialize<NewAssetManifest>(
                    File.ReadAllText(file), NewAssetManifest.Json);
                if (manifest != null && !string.IsNullOrWhiteSpace(manifest.Name))
                {
                    // 清单不写 Kind 的（导入库 / 旧数据）= 导入件
                    if (kindDefault != null && manifest.Kind == null) manifest = manifest with { Kind = kindDefault };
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
}
