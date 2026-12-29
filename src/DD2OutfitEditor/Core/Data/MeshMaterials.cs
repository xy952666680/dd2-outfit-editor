using System.Collections.Concurrent;
using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 一个网格的「材质事实」——全部来自文件，没有推断：
/// <list type="bullet">
/// <item><c>Materials</c>：网格文件自己引用的材质名（<see cref="MeshReader.MaterialsOf"/>）；</item>
/// <item><c>Candidates</c>：真正含有这些材质名的 mdf2（<see cref="MaterialIndex.Rank"/>），
/// 按「样式表里这块网格实际配过它的次数」排序（见 <see cref="MeshMaterials.PartnerCounts"/>），次数相同按覆盖度原序。</item>
/// </list>
/// 以前批量面板是按「网格名前缀」或「refs 里出现过的 slot1」猜材质，猜出来的东西跟网格本身无关，
/// 所以同一件装备在 MME 编辑里能显示、批量里贴图全错。凡是猜的都换成这里。
/// </summary>
public sealed record MeshMaterialInfo(
    string Mesh,
    IReadOnlyList<string> Materials,
    IReadOnlyList<(string Mdf2, int Hit, int Total)> Candidates)
{
    /// <summary>
    /// 全覆盖的第一份 mdf2——**只在没有样式数据可依时兜底用**
    /// （裸网格：样式表里没有任何槽位引用它）。有装备上下文时，材质一律取自那条样式的槽位。
    /// </summary>
    public string? BestMdf2
    {
        get
        {
            foreach (var candidate in Candidates)
            {
                if (MeshMaterials.IsFullCoverage(candidate.Hit, candidate.Total)) return candidate.Mdf2;
            }
            return null;
        }
    }
}

public static class MeshMaterials
{
    private static readonly ConcurrentDictionary<(string Mesh, long Generation), MeshMaterialInfo?> Cache = new();

    /// <summary>样式表里「网格｜材质表」这一对出现过多少次（按数据代次缓存）。</summary>
    private static readonly ConcurrentDictionary<long, IReadOnlyDictionary<(string Mesh, string Mdf), int>> Partners = new();
    private static readonly object _generationGate = new();
    private static long _lastGeneration = -1;

    /// <summary>数据代次变了（重载 / 换目录）：两张缓存一起清，旧代次不留在进程里。</summary>
    private static void EnsureGeneration(long generation)
    {
        if (Volatile.Read(ref _lastGeneration) == generation) return;
        lock (_generationGate)
        {
            if (_lastGeneration == generation) return;
            Cache.Clear();
            Partners.Clear();
            _lastGeneration = generation;
        }
    }

    /// <summary>读网格 → 材质名 → 候选 mdf2。同一个网格、同一代数据只算一次；不认识的名字返回 null。
    /// 读不到字节 / 材质索引还没就绪（`Materials.Ready == false`）时**不写缓存**（否则空候选会被记到本代结束）。</summary>
    public static MeshMaterialInfo? Resolve(AppHost host, string? meshName)
    {
        if (string.IsNullOrWhiteSpace(meshName)) return null;

        var generation = host.LoadGeneration;
        EnsureGeneration(generation);
        var key = (meshName, generation);
        if (Cache.TryGetValue(key, out var cached)) return cached;

        MeshMaterialInfo? info = null;
        var cacheable = false;
        try
        {
            var bytes = host.Files.Read(meshName, "mesh");
            if (bytes != null)
            {
                var path = host.Files.PathOf(meshName, "mesh") ?? meshName;
                var materials = MeshReader.MaterialsOf(bytes, path);
                var ready = host.Materials.Ready;
                var candidates = ready
                    ? OrderFor(host, meshName, host.Materials.Rank(materials))
                    : [];
                info = new MeshMaterialInfo(meshName, materials, candidates);
                cacheable = ready;
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"MeshMaterials.Resolve({meshName}) failed: {e.Message}");
        }

        if (cacheable) Cache[key] = info;
        return info;
    }

    /// <summary>
    /// 「网格｜材质表」的配对次数——**唯一来自游戏数据**的一层：样式表每个槽位存的就是 (网格 id, 材质表 id)，
    /// 数一数就得到「这块网格通常配哪张表」。以前靠 mdf 名与网格名同族来猜（`pants_805_wl_f` 那轮），
    /// 猜出的顺序跟数据无关，才会把 `pants_036 / 232` 顶到 805 前面。
    /// </summary>
    public static IReadOnlyDictionary<(string Mesh, string Mdf), int> PartnerCounts(AppHost host)
    {
        var generation = host.LoadGeneration;
        EnsureGeneration(generation);
        if (Partners.TryGetValue(generation, out var cached)) return cached;

        var names = NameTable.Build(host.Styles);
        var counts = new Dictionary<(string, string), int>();

        foreach (var row in host.Snapshot.Rows)
        {
            foreach (var (part, slots) in row.Parts)
            {
                Count(slots.MeshId, slots.SkinId);
                Count(slots.SubMeshId, slots.SubSkinId);
            }
        }

        IReadOnlyDictionary<(string Mesh, string Mdf), int> result = counts;
        Partners[generation] = result;
        return result;

        void Count(string meshId, string mdfId)
        {
            var mesh = NameOf(names, meshId);
            var mdf = NameOf(names, mdfId);
            if (mesh == null || mdf == null) return;
            var key = (mesh, mdf);
            counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
        }
    }

    /// <summary>候选排序：数据里配过次数多的在前，没配过的按原顺序（覆盖度顺序）留在后面。</summary>
    public static List<(string mdf2, int hit, int total)> OrderByCooccurrence(
        IReadOnlyDictionary<(string Mesh, string Mdf), int> partners,
        string mesh,
        List<(string mdf2, int hit, int total)> cand)
    {
        return cand
            .Select((c, i) => (c, i))
            .OrderByDescending(x => partners.TryGetValue((mesh, x.c.mdf2), out var n) ? n : 0)
            .ThenBy(x => x.i)
            .Select(x => x.c)
            .ToList();
    }

    /// <summary>同一个网格、同一代数据的候选排序（数据口径见 <see cref="PartnerCounts"/>）。</summary>
    public static List<(string mdf2, int hit, int total)> OrderFor(
        AppHost host, string mesh, List<(string mdf2, int hit, int total)> cand) =>
        OrderByCooccurrence(PartnerCounts(host), mesh, cand);

    /// <summary>
    /// 「这份 mdf2 含网格要求的全部材质名」的**唯一判据**。
    /// <para>
    /// `Total` 是网格自己去重后的材质名数（`MaterialIndex.Rank` 的 `mats.Length`），`Hit` 是这份 mdf2 命中了其中几个，
    /// 所以 `Hit >= Total` 就等于「覆盖全部材质名」——不等于「这份 mdf2 只有这些材质」。三个调用方共用这一份：
    /// 编辑页材质下拉的全命中过滤、<see cref="MeshMaterialInfo.BestMdf2"/> 兜底、测试断言。
    /// </para>
    /// </summary>
    public static bool IsFullCoverage(int hit, int total) => total > 0 && hit >= total;

    /// <summary>换数据源 / 重建材质表时清掉（材质表本身变了，候选就变了）。</summary>
    public static void Clear()
    {
        lock (_generationGate)
        {
            Cache.Clear();
            Partners.Clear();
        }
    }

    private static string? NameOf(IReadOnlyDictionary<string, string> names, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (id is "U" or "0") return null;
        return names.TryGetValue(id, out var name) ? name : null;
    }

    /// <summary>把 id 字符串解析成 uint（资源 id 是 32 位哈希）。</summary>
    public static uint? ParseId(string? id) =>
        uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value != 0
            ? value
            : null;
}
