using System.Globalization;
using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 已加载资源索引里的真实网格目录。旧前端在 meshFiles 为空时会误把皮肤名当网格，
/// 这里始终只收 isMesh == 1 的条目，避免把皮肤名灌进 3D 候选列表。
/// </summary>
public sealed class MeshCatalog
{
    private static readonly Regex MeshNamePattern = new(
        @"^([a-z]+)_(\d+)(?:_(am|bd|bt|wb|lg|wl))?_([fm])$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NumberPattern = new(
        @"_(\d+)_",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 与旧 js/core/state.js 的 CAT_PFX 完全一致；Backpack 故意不映射，旧规则里它没有网格前缀。
    private static readonly Dictionary<string, string> CategoryPrefixes = new(StringComparer.Ordinal)
    {
        ["Tops"] = "tops",
        ["Pants"] = "pants",
        ["Helm"] = "helm",
        ["Mantle"] = "mantle",
        ["Facewear"] = "facewear",
        ["Underwear"] = "underwear",
    };

    private static readonly Dictionary<string, string> PrefixCategories =
        CategoryPrefixes.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);

    private readonly string[] _meshes;
    private readonly HashSet<string> _realMeshes;

    private MeshCatalog(string[] meshes, HashSet<string> realMeshes)
    {
        _meshes = meshes;
        _realMeshes = realMeshes;
    }

    public static MeshCatalog Empty { get; } =
        new([], new HashSet<string>(StringComparer.Ordinal));

    public IReadOnlyList<string> Names => _meshes;

    /// <summary>从 /api/data 已经序列化的资源表构建一次，后续候选筛选不再解析 payload。</summary>
    /// <param name="extraMeshes">用户导入的新网格名：与 pak 内容一起进候选列表，不受「加载MOD」影响。</param>
    public static MeshCatalog FromPayload(StylesBuilder.DataPayload? payload, IEnumerable<string>? extraMeshes = null)
    {
        var entries = new List<(string Name, bool IsMesh)>();
        if (payload?.res != null)
        {
            entries.Capacity = payload.res.Length + 16;
            foreach (var item in payload.res)
            {
                if (item is null || item.Length < 3 || item[0] is not string name || string.IsNullOrWhiteSpace(name))
                    continue;

                entries.Add((name, IsMeshFlag(item[2])));
            }
        }
        if (extraMeshes != null)
            foreach (var name in extraMeshes)
                if (!string.IsNullOrWhiteSpace(name)) entries.Add((name, true));

        return entries.Count == 0 ? Empty : Create(entries);
    }

    /// <summary>测试入口；非真实网格条目会被丢弃。</summary>
    public static MeshCatalog Create(IEnumerable<(string Name, bool IsMesh)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var names = entries
            .Where(x => x.IsMesh && !string.IsNullOrWhiteSpace(x.Name))
            .Select(x => x.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return names.Length == 0
            ? Empty
            : new MeshCatalog(names, new HashSet<string>(names, StringComparer.Ordinal));
    }

    public bool IsRealMesh(string name) =>
        !string.IsNullOrEmpty(name) && _realMeshes.Contains(name);

    /// <summary>
    /// 与旧 meshCandidates(part) 同口径：part 为空/one 时只返回本分类的无部位网格，
    /// 其他部位走 token 精确匹配；gender 只影响尾缀 _f/_m。
    /// </summary>
    public IReadOnlyList<string> Candidates(string? part, string? gender, string? category)
    {
        var key = string.IsNullOrEmpty(part) || part == "one" ? null : part;
        var categoryPrefix = CategoryPrefix(category);
        var genderFilter = string.IsNullOrEmpty(gender) ||
                           string.Equals(gender, "ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : gender;

        var result = new List<string>();
        foreach (var name in _meshes)
        {
            var match = MeshNamePattern.Match(name);
            if (!match.Success) continue;

            var partSegment = match.Groups[3].Value;
            if (key != null)
            {
                if (!string.Equals(partSegment, key, StringComparison.Ordinal)) continue;
            }
            else if (partSegment.Length > 0 ||
                     !string.Equals(match.Groups[1].Value, categoryPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (genderFilter != null &&
                !string.Equals(match.Groups[4].Value, genderFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(name);
        }

        result.Sort(CompareCandidates);
        return result;
    }

    /// <summary>
    /// 与旧批量替换的 meshFitsPart 同口径：part=one/空表示网格名没有部位段，
    /// 其他部位必须精确匹配；gender 非空时只看对应 _f/_m。部位规则只在这里实现。
    /// </summary>
    public IReadOnlyList<string> CandidatesForPart(string? part, string? gender)
    {
        var key = string.IsNullOrEmpty(part) || part == "one" ? null : part;
        var genderFilter = string.IsNullOrEmpty(gender) ||
                           string.Equals(gender, "ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : gender;

        var result = new List<string>();
        foreach (var name in _meshes)
        {
            if (!_realMeshes.Contains(name)) continue;
            var match = MeshNamePattern.Match(name);
            if (!match.Success) continue;

            var partSegment = match.Groups[3].Value;
            if (key != null)
            {
                if (!string.Equals(partSegment, key, StringComparison.Ordinal)) continue;
            }
            else if (partSegment.Length > 0)
            {
                continue;
            }

            if (genderFilter != null &&
                !string.Equals(match.Groups[4].Value, genderFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(name);
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <summary>返回 am/bd/bt/wb/lg/wl；没有部位段（one 槽）返回 null。</summary>
    public static string? PartOf(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var match = MeshNamePattern.Match(name);
        if (!match.Success) return null;
        var part = match.Groups[3].Value;
        return part.Length == 0 ? null : part;
    }

    /// <summary>
    /// 网格名 → 分类 / 部位 / 性别：分类 = 名字前缀映射（`tops` → `Tops`，未收录前缀为 null），
    /// 部位 = `am/bd/bt/wb/lg/wl`（无部位段为空串），性别 = 尾缀 `f`/`m` → `F`/`M`。
    /// 名字不合规则 → (null, "", "")，不抛。
    /// </summary>
    public static MeshNameParts SplitName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return new MeshNameParts(null, "", "");
        var match = MeshNamePattern.Match(name);
        if (!match.Success) return new MeshNameParts(null, "", "");
        PrefixCategories.TryGetValue(match.Groups[1].Value, out var category);
        var part = match.Groups[3].Value;
        var gender = match.Groups[4].Value.ToUpperInvariant();
        return new MeshNameParts(category, part, gender);
    }

    public static string CategoryPrefix(string? category) =>
        category != null && CategoryPrefixes.TryGetValue(category, out var prefix) ? prefix : "";

    private static int CompareCandidates(string left, string right)
    {
        var numberCompare = CandidateNumber(left).CompareTo(CandidateNumber(right));
        return numberCompare != 0 ? numberCompare : StringComparer.Ordinal.Compare(left, right);
    }

    private static long CandidateNumber(string name)
    {
        var match = NumberPattern.Match(name);
        return match.Success &&
               long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : 9999;
    }

    private static bool IsMeshFlag(object? value)
    {
        if (value is null) return false;
        try
        {
            return Convert.ToInt64(value, CultureInfo.InvariantCulture) == 1;
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }
}
