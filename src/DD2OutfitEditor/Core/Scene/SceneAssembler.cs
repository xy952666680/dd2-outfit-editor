using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 3D 计算的唯一入口：纯装配运算（网格清单 + 启用掩码 + 隐藏规则）。
/// 输入只有数据：假人开没开、穿哪几件、要看哪个组件/装备。
/// 不持有会话状态，不碰 UI，不碰渲染；同一个请求永远同一个结果。
/// </summary>
public sealed class SceneAssembler
{
    public static readonly string[] Categories =
    [
        "Tops", "Pants", "Helm", "Mantle", "Facewear", "Underwear",
    ];

    public static readonly Dictionary<string, string[]> PartsByCategory = new(StringComparer.Ordinal)
    {
        ["Tops"] = ["am", "bd", "bt", "wb"],
        ["Pants"] = ["lg", "wl"],
        ["Helm"] = ["one"],
        ["Mantle"] = ["one"],
        ["Facewear"] = ["one"],
        ["Underwear"] = ["one"],
    };

    private static readonly Dictionary<string, (string Tag, string? Part)> HideTargets = new(StringComparer.Ordinal)
    {
        ["_HelmHideParts"] = ("Helm", null),
        ["_TopsAmHideParts"] = ("Tops", "am"),
        ["_TopsBdHideParts"] = ("Tops", "bd"),
        ["_PantsLgHideParts"] = ("Pants", "lg"),
        ["_PantsWlHideParts"] = ("Pants", "wl"),
        ["_FacewearHideParts"] = ("Facewear", null),
        ["_HeadHideParts"] = ("head", null),
        ["_BeardHideParts"] = ("beard", null),
    };

    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly object _gate = new();
    private readonly Dictionary<string, int[]> _gidCache = new(StringComparer.Ordinal);
    private long _gidGeneration;

    public SceneAssembler(AppHost host, WorkspaceState workspace)
    {
        _host = host;
        _workspace = workspace;
    }

    /// <summary>一次请求 → 一份网格清单。覆盖清单（`request.OverrideParts`）只作参数传递（不是实例字段——单例下两次并发装配会互相串）。</summary>
    public MannequinPayload Assemble(Request request)
    {
        var gender = request.Gender;
        var hair = request.Hair;
        var overrides = request.OverrideParts;
        var slots = new Dictionary<string, string?>(request.Slots, StringComparer.Ordinal);
        foreach (var category in Categories) slots.TryAdd(category, null);

        // 单件预览：只装配这一件（不含 body/head），与有没有假人无关
        if (!string.IsNullOrEmpty(request.OnlyStyle) && !string.IsNullOrEmpty(request.OnlyCategory))
        {
            var only = FindStyle(request.OnlyCategory!, request.OnlyStyle!, gender ?? "F");
            var onlyParts = new List<BuildMesh>();
            if (only != null) AddStyleMeshes(onlyParts, only, request.OnlyCategory!, overrides);
            return new MannequinPayload(gender, null, request.Visible, [], request.FocusPart, ToPayload(onlyParts));
        }

        var parts = new List<BuildMesh>();
        if (gender != null)
        {
            var suffix = gender == "M" ? "m" : "f";
            var bodyName = "body_000_" + suffix;
            var headName = "head_000_" + suffix;
            AddMesh(parts, bodyName, bodyName + "_mannequin", "body", null, null, false, [bodyName], null, true);
            // 男女都走 `_mannequin` 表：`head_000_m`（空壳，NormalMap 全 Null）不认，
            // 且前端靠 `head_000_*_mannequin` 这个形状去取 `head_200_*_ALB` 皮肤贴图（skinMdfOf），
            // 给男头开特例就等于让男头没有皮肤贴图。
            AddMesh(parts, headName, headName + "_mannequin",
                "head", null, null, false, [headName], null, true);

            var worn = new List<StyleRow>();
            var handledParts = new HashSet<string>(StringComparer.Ordinal);
            // 隐藏外观（NPC编辑 装备页开关）：七槽件与「当前装备」覆盖都不画，只留身体 / 头 / 发型
            if (!request.HideGear)
            foreach (var category in Categories)
            {
                if (string.IsNullOrWhiteSpace(slots[category])) continue;
                var style = FindStyle(category, slots[category]!, gender);
                if (style == null) continue;
                worn.Add(style);
                AddStyleMeshes(parts, style, category, overrides, handledParts);
            }

            // 「当前装备」的两条路径里的一条：覆盖部位 = 该槽位空着，这里把它放进去。
            // `handledParts` 只收「没被覆盖」的槽件，所以条件反过来：覆盖过的不在这里重复加。
            if (!request.HideGear && overrides != null)
            {
                foreach (var (key, over) in overrides)
                {
                    // 主件为空只跳过**主件这一条**，子件照画：早退会把「主件没网格、子件有」的件一起吞掉
                    // （用户报：主件空着，子件也不显示）。两件都空才是真的「什么都没有」——
                    // 槽件已按覆盖键跳过，这一部位就该是空的。
                    var hasMain = !string.IsNullOrEmpty(over.Mesh);
                    var hasSub = !string.IsNullOrEmpty(over.Sub) &&
                                 !string.Equals(over.Sub, over.Mesh, StringComparison.Ordinal);
                    if (!hasMain && !hasSub) continue;

                    var (keyCategory, part) = OverrideKeys.Split(key);
                    var category = (string.IsNullOrEmpty(keyCategory) ? CategoryOfPart(part) : keyCategory) ?? "";
                    if (hasMain)
                        AddMesh(parts, over.Mesh, over.Mdf ?? over.Mesh, category, over.Style, part,
                            false, [over.Mesh], over.Mask, false, source: "current");
                    if (hasSub)
                    {
                        // 子网格用**子件掩码**（槽位 5），主件掩码盖不住它——否则子件的 gid 全被放行，
                        // 同一件装备当「当前装备」时比当「槽件」时多出一堆零件。
                        AddMesh(parts, over.Sub!, over.SubMdf ?? over.Sub!, category, over.Style, part,
                            true, [over.Sub!], over.SubMask ?? "", false, source: "current");
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(hair))
                AddMesh(parts, hair, hair, "hair", null, null, false, [hair], null, true);

            if (!request.HideGear)
                ApplyHides(parts, worn, UnderwearRule.HiddenMask(slots, OverriddenCategories(overrides)));
        }

        return new MannequinPayload(gender, hair, request.Visible,
            PartTable(request.HideGear ? null : overrides, request.Visible, request.HideGear),
            request.FocusPart, ToPayload(parts));
    }

    private List<MannequinMeshPayload> ToPayload(List<BuildMesh> parts)
    {
        var visible = new Dictionary<int, bool>();
        var meshes = new List<MannequinMeshPayload>(parts.Count);
        foreach (var part in parts)
        {
            visible.Clear();
            bool isVisible;
            var hideHair = part.IsHair && part.HideHair;

            if (part.Gids.Length > 0)
            {
                foreach (var gid in part.Gids)
                {
                    visible[gid] = !hideHair &&
                                   (part.AlwaysVisible || MaskView.Allows(part.EnableMask, gid)) &&
                                   !IsHidden(part, gid);
                }
                isVisible = visible.Values.Any(on => on);
            }
            else
            {
                isVisible = !hideHair && !part.HidesWholeWhenNoGid;
            }

            meshes.Add(new MannequinMeshPayload(part.Name, part.Mdf, part.Tag, part.Style, part.Part, part.Sub,
                isVisible, part.Alts, part.Gids.Length > 0 ? new Dictionary<int, bool>(visible) : null, part.Source));
        }
        return meshes;
    }

    /// <summary>
    /// 覆盖清单里真正带件（主件或子件有网格）的分类：和放件那段同口径，两件都空 = 这一部位没有件、不算穿着。
    /// 内衣显隐规则用它把「正在预览的上衣 / 裤子」也算成穿着。
    /// </summary>
    private static IEnumerable<string> OverriddenCategories(IReadOnlyDictionary<string, OverridePart>? overrides)
    {
        if (overrides == null) yield break;
        foreach (var (key, over) in overrides)
        {
            var hasMain = !string.IsNullOrEmpty(over.Mesh);
            var hasSub = !string.IsNullOrEmpty(over.Sub) &&
                         !string.Equals(over.Sub, over.Mesh, StringComparison.Ordinal);
            if (!hasMain && !hasSub) continue;

            var (keyCategory, part) = OverrideKeys.Split(key);
            var category = string.IsNullOrEmpty(keyCategory) ? CategoryOfPart(part) : keyCategory;
            if (!string.IsNullOrEmpty(category)) yield return category;
        }
    }

    /// <summary>部位 → 一级分类（覆盖部位不在槽位里时，用它把 tag 补对，隐藏规则才认得）。</summary>
    private static string? CategoryOfPart(string part)
    {
        foreach (var (category, parts) in PartsByCategory)
            if (Array.IndexOf(parts, part) >= 0) return category;
        return null;
    }


    /// <summary>
    /// 假人的 9 条**大类**记录：body / head / hair + 6 个装备大类。
    /// 被「当前装备 / 当前组件」接管的大类标 ×（visible=false）；关掉假人时全部标 ×。
    /// 组件不占行——它们是挂在大类下面的网格。
    /// </summary>
    private static List<MannequinPart> PartTable(IReadOnlyDictionary<string, OverridePart>? overrides, bool bodyVisible,
        bool hideGear = false)
    {
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        if (overrides != null)
        {
            foreach (var key in overrides.Keys)
            {
                var (keyCategory, part) = OverrideKeys.Split(key);
                var category = string.IsNullOrEmpty(keyCategory) ? CategoryOfPart(part) : keyCategory;
                if (!string.IsNullOrEmpty(category)) replaced.Add(category);
            }
        }

        var rows = new List<MannequinPart>(9);
        foreach (var category in new[] { "body", "head", "hair" })
            rows.Add(new MannequinPart(category, "mannequin", bodyVisible));
        foreach (var category in Categories)
        {
            var current = replaced.Contains(category);
            // 隐藏外观：6 个装备大类全部 ×，头身发照旧
            rows.Add(new MannequinPart(category, current ? "current" : "mannequin",
                hideGear ? false : current ? false : bodyVisible));
        }
        return rows;
    }

    private StyleRow? FindStyle(string category, string styleName, string gender) =>
        _workspace.WorkingRows.FirstOrDefault(row =>
            string.Equals(row.Category, category, StringComparison.Ordinal) &&
            string.Equals(row.Style, styleName, StringComparison.Ordinal) &&
            string.Equals(row.Gender, gender, StringComparison.Ordinal));

    private void AddStyleMeshes(List<BuildMesh> parts, StyleRow style, string category,
        IReadOnlyDictionary<string, OverridePart>? overrides, HashSet<string>? handled = null)
    {
        if (!PartsByCategory.TryGetValue(category, out var categoryParts)) return;
        foreach (var part in categoryParts)
        {
            if (!style.Parts.TryGetValue(part, out var slots)) continue;

            // 「当前装备」按部位覆盖：覆盖了就等于这个槽位**空着**——槽件一条都不放
            // （同名也不放），由覆盖件那条路径放进去。两条路径，不是「同名就复用槽件」。
            // 覆盖键是 `分类|部位`：`one` 被四个分类共用，只按部位跳过会连带把披风/面饰/内衣的头盔槽件也删掉。
            if (overrides != null && overrides.ContainsKey(OverrideKeys.For(category, part))) continue;
            handled?.Add(part);

            var mainName = _workspace.NameOf(slots.MeshId);
            var mainSkin = _workspace.NameOf(slots.SkinId);
            var subName = _workspace.NameOf(slots.SubMeshId);
            var subSkin = _workspace.NameOf(slots.SubSkinId);

            if (mainName != null)
                AddMesh(parts, mainName, mainSkin ?? mainName, category, style.Style, part, false,
                    [mainName], slots.PartsEnable, false);
            if (subName != null)
                AddMesh(parts, subName, subSkin ?? subName, category, style.Style, part, true,
                    [subName], slots.SubPartsEnable, false);
        }
    }

    private void AddMesh(List<BuildMesh> parts, string name, string mdf, string tag, string? style, string? part,
        bool sub, string[] alts, string? enableMask, bool alwaysVisible, string source = "mannequin")
    {
        parts.Add(new BuildMesh(name, mdf, tag, style, part, sub, alts, enableMask, alwaysVisible, GidsFor(name))
        {
            Source = source,
        });
    }

    private void ApplyHides(List<BuildMesh> parts, List<StyleRow> worn, ulong underwearMask = 0)
    {
        var rules = new List<(string Tag, string? Part, ulong Mask)>();
        var hideHair = false;

        // 内衣按部位显隐（见 UnderwearRule）：有上衣藏上半、有裤子藏下半，两件都有则整件不画
        if (underwearMask != 0) rules.Add(("Underwear", null, underwearMask));

        foreach (var style in worn)
        {
            if (style.Extra.TryGetValue("_HairDisp", out var hairDisp) &&
                decimal.TryParse(hairDisp, NumberStyles.Float, CultureInfo.InvariantCulture, out var display) &&
                display >= 1)
            {
                hideHair = true;
            }

            foreach (var (field, raw) in style.Extra)
            {
                if (!HideTargets.TryGetValue(field, out var target)) continue;
                if (!WorkspaceState.TryParseMask(raw, out var mask) || mask == 0) continue;
                rules.Add((target.Tag, target.Part, mask));
            }
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part.Tag == "hair" && hideHair) parts[i] = part with { HideHair = true };

            var matching = rules
                .Where(rule => rule.Tag == part.Tag && (rule.Part == null || rule.Part == part.Part))
                .Select(rule => rule.Mask)
                .ToArray();
            if (matching.Length == 0) continue;

            parts[i] = part with { HideMasks = matching, HidesWholeWhenNoGid = part.Gids.Length == 0 };
        }
    }

    private static bool IsHidden(BuildMesh part, int gid)
    {
        if (gid is < 0 or > 63) return false;
        var bit = 1UL << gid;
        return part.HideMasks.Any(mask => (mask & bit) != 0);
    }

    /// <summary>网格文件被改写过（「文件修改」页的分组手术）：清掉 gid 缓存，下次装配按新文件重读。</summary>
    public void ClearGidCache()
    {
        lock (_gate) _gidCache.Clear();
    }

    private int[] GidsFor(string name)
    {
        var generation = _host.LoadGeneration;
        lock (_gate)
        {
            if (_gidGeneration != generation)
            {
                // 数据换了一代（重载 / 换游戏目录）：旧 pak 里读出来的 gid 作废
                _gidCache.Clear();
                _gidGeneration = generation;
            }
            if (_gidCache.TryGetValue(name, out var cached)) return cached;
        }

        int[] gids;
        try
        {
            var bytes = _host.Files.Read(name, "mesh");
            var path = _host.Files.PathOf(name, "mesh") ?? name;
            gids = bytes == null ? Array.Empty<int>() : MeshReader.GroupIds(bytes, path);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mannequin mesh groups {name} failed: {e.Message}");
            gids = Array.Empty<int>();
        }

        lock (_gate)
        {
            if (_gidGeneration == generation) _gidCache[name] = gids;
        }
        return gids;
    }

    /// <summary>装配请求：全是数据参数，没有任何显示判断。</summary>
    /// <summary>「当前装备」里的一块：按部位覆盖到假人身上（这个槽位就算空着）。</summary>
    public sealed record OverridePart(
        string Mesh,
        string? Mdf = null,
        string? Mask = null,
        string? Sub = null,
        string? SubMdf = null,
        string? SubMask = null,
        string? Style = null);

    public sealed record Request(
        string? Gender,
        IReadOnlyDictionary<string, string?> Slots,
        string? Hair,
        string? OnlyStyle = null,
        string? OnlyCategory = null,
        // 「当前装备」按部位覆盖：part → (网格/材质/掩码/子件)。假人身上就是把这份清单原样套上去，
        // 不再走「整类别换成一个网格」那条老路（那条会让假人和单件长得不一样）。
        IReadOnlyDictionary<string, OverridePart>? OverrideParts = null,
        // 假人本体（头身发 + 6 槽件）显示中？岛只拿它切显隐，装配路径永远一条。
        bool Visible = true,
        // 隐藏外观（NPC编辑 装备页开关）：不画七槽件与「当前装备」覆盖，头身发照常。
        bool HideGear = false,
        // 编辑页的「当前网格」部位（`PreviewSpec.Focus`）：关掉假人时岛只画这一条。
        string? FocusPart = null);

    private sealed record BuildMesh(
        string Name, string Mdf, string Tag, string? Style, string? Part,
        bool Sub, string[] Alts, string? EnableMask, bool AlwaysVisible, int[] Gids)
    {
        /// <summary>`mannequin` = 槽件（跟着开关走）/ `current` = 「当前装备」那一条。</summary>
        public string Source { get; init; } = "mannequin";
        public bool HideHair { get; init; }
        public ulong[] HideMasks { get; init; } = [];
        public bool HidesWholeWhenNoGid { get; init; }
        public bool IsHair => Tag == "hair";
    }
}