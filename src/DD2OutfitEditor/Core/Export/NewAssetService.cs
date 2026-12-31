using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>导入一件自有资产（网格 + 可选材质/链条/碰撞），产出可直接装进游戏的松散文件。</summary>
public sealed record NewAssetInput(
    string MeshPath,
    string? MdfPath = null,
    string? ChainPath = null,
    string? ClspPath = null,
    string? Name = null,
    // 重做壳时用：原始网格名（改名之后从路径里读不出来，但它决定了借哪份原版 clsp/chain）
    string? SourceHint = null,
    // 指定材质表名（跨槽保存时行里手选的材质）：优先于 MdfPath / 网格反查，副本按它打包
    string? MaterialName = null);

/// <summary>包里的一条文件（路径相对包根）。</summary>
public sealed record NewAssetFile(string Path, byte[] Bytes);

public sealed record NewAssetResult(
    string? Name,
    uint Id,
    string? Category,
    string? Part,
    string? Gender,
    int Number,
    string? Material,
    IReadOnlyList<NewAssetFile> Files,
    string? Error,
    string? Note)
{
    /// <summary>网格的分组 id（算 PartsEnable 用；读不出来就是 null）。</summary>
    public int[]? Gids { get; init; }

    /// <summary>原始网格名（借 clsp/chain 时用，改名后仍要记住）。</summary>
    public string? Source { get; init; }

    public static NewAssetResult Fail(string error) =>
        new(null, 0, null, null, null, 0, null, [], error, null);
}

/// <summary>
/// 「新增网格」：把一件自有资产做成游戏认得的一整套——资产本体 + 四个零件壳 + 一条 prefab 登记。
///
/// 规则全部来自实测（见 docs/handoff-cross-part-and-new-assets.md）：
/// <list type="bullet">
/// <item>零件 id = <c>murmur3(UTF-16LE 名字, seed 0xFFFFFFFF)</c>（<see cref="StylesBuilder.HashName"/>）；</item>
/// <item>引擎按 id 查零件目录，目录条目由 prefab json 建立（<c>mesh_id</c> / <c>skin_id</c> + 四个 <c>*_pfb_path</c>）；</item>
/// <item>壳是「一条 UTF-16 路径」，见 <see cref="PfbBuilder"/>；</item>
/// <item>材质不猜：网格文件自己写着材质名，按材质名反查覆盖它们的 mdf2；没给 mdf2 就指原版那张。</item>
/// </list>
/// </summary>
public static class NewAssetService
{
    private static readonly Regex NamePattern = new(
        @"^([a-z]+)_(\d+)(?:_(am|bd|bt|wb|lg|wl))?_([fm])(_beast)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> PartNames = ["am", "bd", "bt", "wb", "lg", "wl"];

    /// <summary>分类 → 资产目录名（与原版 <c>_kit/_equipment</c> 下的一致）。</summary>
    private static readonly Dictionary<string, string> CategoryDirs = new(StringComparer.Ordinal)
    {
        ["tops"] = "tops",
        ["pants"] = "pants",
        ["helm"] = "helm",
        ["mantle"] = "mantle",
        ["facewear"] = "facewear",
        ["underwear"] = "underwear",
    };

    /// <summary>分类 + 部位 → MME prefabs 的键（示例 mod 用的就是这套名字）。</summary>
    private static readonly Dictionary<string, string> CatalogKeys = new(StringComparer.Ordinal)
    {
        ["tops|am"] = "TopsAm",
        ["tops|bd"] = "TopsBd",
        ["tops|bt"] = "TopsBt",
        ["tops|wb"] = "TopsWb",
        ["pants|lg"] = "PantsLg",
        ["pants|wl"] = "PantsWl",
        ["helm|"] = "Helm",
        ["mantle|"] = "Mantle",
        ["facewear|"] = "Facewear",
        ["underwear|"] = "Underwear",
    };

    /// <summary>拆名字：<c>pants_931_wl_f</c> → (pants, 931, wl, f)。</summary>
    public static bool TryParse(string? name, out string category, out int number, out string? part, out string gender) =>
        TryParse(name, out category, out number, out part, out gender, out _);

    /// <summary>同上，另外带出 <c>_beast</c> 后缀（兽人形态的网格是独立的一套，名字里必须保留）。</summary>
    public static bool TryParse(string? name, out string category, out int number, out string? part, out string gender, out bool beast)
    {
        beast = false;
        category = "";
        number = 0;
        part = null;
        gender = "";
        var m = NamePattern.Match(name ?? "");
        if (!m.Success) return false;
        category = m.Groups[1].Value;
        if (!CategoryDirs.ContainsKey(category)) return false;
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out number)) return false;
        part = m.Groups[3].Success ? m.Groups[3].Value : null;
        gender = m.Groups[4].Value;
        beast = m.Groups[5].Success;
        if (part != null && !PartNames.Contains(part)) return false;
        // tops 必须有部位；helm/mantle/facewear/underwear 没有部位
        if (category is "tops" or "pants" && part == null) return false;
        if (category is not ("tops" or "pants") && part != null) return false;
        return true;
    }

    /// <summary>名字 → 零件 id。</summary>
    public static uint IdOf(string name) => StylesBuilder.HashName(name);

    /// <summary>
    /// <summary>
    /// 在已有名字里挑一个没被占的编号：从 <paramref name="start"/> 起往上找。
    /// 判据是「整串名字不存在」（id 是名字的哈希，名字不重复 id 就不会撞）。
    /// 3 位数是为了让壳里的名字长度和原版一致（见下）。
    /// </summary>
    /// <summary>自动挑号从 9000 起（四位数也合法：壳里的 RSZ 由 REE-Lib 重新序列化，长度随名字变）。</summary>
    public static int NextFreeNumber(string category, string? part, string gender, IEnumerable<string> taken, int start = 9000)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        for (var n = Math.Max(start, 1); n < start + 10000; n++)
        {
            var candidate = Compose(category, n, part, gender);
            if (!used.Contains(candidate)) return n;
        }
        return start;
    }

    /// <summary>按约定拼名字：<c>pants_931_wl_f</c> / <c>helm_003_f</c> / <c>helm_003_f_beast</c>。</summary>
    public static string Compose(string category, int number, string? part, string gender, bool beast = false)
    {
        var baseName = part == null
            ? $"{category}_{number:000}_{gender}"
            : $"{category}_{number:000}_{part}_{gender}";
        return beast ? baseName + "_beast" : baseName;
    }

    /// <summary>样式行的分类（<c>Pants</c> / <c>Helm</c>…）→ 资产名字里的分类（小写）；不认识的返回 null。</summary>
    public static string? AssetCategoryOf(string? rowCategory)
    {
        if (string.IsNullOrWhiteSpace(rowCategory)) return null;
        var lower = rowCategory.Trim().ToLowerInvariant();
        return CategoryDirs.ContainsKey(lower) ? lower : null;
    }

    /// <summary>
    /// 差异里的槽位键 → 部位段：<c>_WbMeshID</c> → wb、<c>_WlSubMeshID</c> → wl、<c>_MeshID</c> → null（helm 这类无部位槽）。
    /// 只认 <c>*MeshID</c>（含 <c>SubMeshID</c>）；材质 / 掩码键返回 false。
    /// </summary>
    public static bool TrySlotPart(string? diffKey, out string? part)
    {
        part = null;
        if (string.IsNullOrEmpty(diffKey) || diffKey[0] != '_' ||
            !diffKey.EndsWith("MeshID", StringComparison.Ordinal)) return false;
        var head = diffKey[1..^"MeshID".Length];
        if (head.EndsWith("Sub", StringComparison.Ordinal)) head = head[..^3];
        if (head.Length == 0) return true;
        var lower = head.ToLowerInvariant();
        if (!PartNames.Contains(lower)) return false;
        part = lower;
        return true;
    }

    /// <summary>分类 + 部位 → MME prefabs 目录键（<c>PantsWl</c>…）；拼不出来（分类或部位不认识）返回 null。</summary>
    public static string? CatalogKeyOf(string? category, string? part) =>
        CatalogKeys.TryGetValue($"{category?.Trim().ToLowerInvariant()}|{part?.Trim().ToLowerInvariant() ?? ""}", out var key)
            ? key : null;

    /// <summary>
    /// 是不是同一个槽：分类与部位都对得上（prefab 登记目录键相同）才算。
    /// 游戏按槽位自己的零件目录（<c>_TopsWbMeshCatalog</c> / <c>_PantsWlMeshCatalog</c>…）查 id，
    /// 别的槽登记进去的 id 在这里查不到 → 整个部位不渲染（跨槽不显示的根因）。
    /// </summary>
    public static bool SameSlot(string? category, string? part, string targetCategory, string? targetPart) =>
        string.Equals(category?.Trim(), targetCategory?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals((part ?? "").Trim(), (targetPart ?? "").Trim(), StringComparison.OrdinalIgnoreCase) &&
        CatalogKeyOf(category, part) != null;

    /// <summary>
    /// 跨槽用的新名字：只把「分类 + 部位」两段换成目标槽位（性别 / beast 后缀照抄），
    /// 编号在目标槽位里从 9000 起挑一个没被占的。名字的部位段决定壳与 prefab 登记落在哪个槽。
    /// </summary>
    public static string? RetargetName(string assetName, string targetCategory, string? targetPart,
        IEnumerable<string> taken, int start = 9000)
    {
        if (!TryParse(assetName, out _, out _, out _, out var gender, out var beast)) return null;
        if (!CategoryDirs.ContainsKey(targetCategory)) return null;
        // tops / pants 必须带部位；其余分类不能带部位（与 TryParse 同一条规则）
        if (targetCategory is "tops" or "pants")
        {
            if (targetPart == null || !PartNames.Contains(targetPart)) return null;
        }
        else if (targetPart != null)
        {
            return null;
        }
        // 占号判据要带 beast 后缀（NextFreeNumber 用不带后缀的名字查重，兽人件会挑到已被占的号）
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        for (var n = Math.Max(start, 1); n < start + 10000; n++)
        {
            var candidate = Compose(targetCategory, n, targetPart, gender, beast);
            if (!used.Contains(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// 造一整套文件。返回的路径都是**相对包根**（<c>natives/...</c> / <c>reframework/...</c>）。
    /// <paramref name="shells"/> 是壳生成插座：生产走默认实现（<see cref="RszShellBuilder"/>），
    /// 测试可以注入假实现——坏的那套类型库/序列化实现能整个换掉，不必让调用方改签名。
    /// </summary>
    public static NewAssetResult Build(AppHost host, NewAssetInput input, IShellBuilder? shells = null)
    {
        if (string.IsNullOrWhiteSpace(input.MeshPath) || !File.Exists(input.MeshPath))
            return NewAssetResult.Fail("mesh_missing");

        // 「类型库在不在」只在这里判一次（下面重打壳时不再判）：没库就一个壳都出不来，
        // 与其把 mesh/mdf2/clsp 读完再失败，不如在碰任何资产之前就报错——绝不出坏包。
        shells ??= RszShellBuilder.Instance;
        if (!shells.IsReady) return NewAssetResult.Fail("pfb_library_missing");

        var meshBytes = File.ReadAllBytes(input.MeshPath);
        // 源网格名：改名之后从路径里读不出来，所以允许调用方传提示（重做壳时用）
        var sourceName = SourceName(input.MeshPath) ?? input.SourceHint;

        // 名字：给了就用给的（必须合约定），没给就按原文件名、撞名则换号
        string category, gender;
        string? part;
        int number;
        var name = string.IsNullOrWhiteSpace(input.Name) ? sourceName : input.Name!.Trim();
        if (!TryParse(name, out category, out number, out part, out gender, out var beast))
            return NewAssetResult.Fail("name_invalid");

        // 撞名判据要看两处：散文件索引（磁盘上真有的）+ 登记表（含「目录已缺失但还没注销」的）。
        // 只看前者的话，目录被外面删掉后索引里查不到 → 同名文件直接复用那个编号 → id 撞车。
        if (string.IsNullOrWhiteSpace(input.Name) &&
            (host.Files.Has(name, "mesh") || host.Assets.FindByName(name) != null))
        {
            // 编号占用 = 散文件索引里的网格名 ∪ 登记表里的所有名字（含「目录已缺失但还没注销」的）。
            // 缺了后半句，删掉再导入就会拿回同一个号 → id 相同 → 旧引用静默指向新内容。
            var taken = host.Files.MeshNames.Concat(host.Assets.Rows.Select(r => r.Name));
            number = NextFreeNumber(category, part, gender, taken);
            name = Compose(category, number, part, gender, beast);
            if (!TryParse(name, out category, out number, out part, out gender, out beast))
                return NewAssetResult.Fail("name_invalid");
        }

        var id = IdOf(name);
        var folder = $"{number:000}";

        // 挑号诊断：把 9000 起前 8 个候选里被占的那些连名字一起打出来。
        // 「删掉资产后重加却跳号」只可能是某个名字仍被索引认为是网格（pak / 散文件 / 上一份导入），
        // 有这行就能直接看出是谁占着号，不用猜。
        var blocked = Enumerable.Range(9000, 8)
            .Select(n => (Number: n, Name: Compose(category, n, part, gender, beast)))
            .Where(x => host.Files.Has(x.Name, "mesh"))
            .Select(x => $"{x.Number}:{x.Name}")
            .ToList();
        AppPaths.Log($"new asset number: {name} -> {number} (occupied 9000-9007: {string.Join(",", blocked)})");
        var assetDir = $"natives/STM/Character/_kit/_equipment/{category}/{folder}";
        var partsDir = part == null
            ? $"natives/STM/AppSystem/CharaEdit/ch000/Parts/{category}"
            : $"natives/STM/AppSystem/CharaEdit/ch000/Parts/{category}/{part}";
        var catalogKey = CatalogKeys.TryGetValue($"{category}|{part ?? ""}", out var key) ? key : null;
        if (catalogKey == null) return NewAssetResult.Fail("category_unsupported");

        var files = new List<NewAssetFile>();
        var gids = GidsOf(meshBytes, input.MeshPath);
        var meshVersion = VersionOf(input.MeshPath, ".mesh");
        files.Add(new NewAssetFile($"{assetDir}/{name}.mesh{meshVersion}", meshBytes));

        // 材质：手选的（MaterialName）优先，其次导入时给的 mdf 文件，最后按网格材质名反查（不猜名字，看数据）
        string? material = null;
        string? skinPayload;
        var bundledMdf = false;
        string? mdfName = null;
        byte[]? mdfBytes = null;
        string mdfVersionPath = "";
        if (!string.IsNullOrWhiteSpace(input.MaterialName))
        {
            var chosen = input.MaterialName!.Trim();
            var bytes = host.Files.Read(chosen, "mdf2");
            if (bytes != null)
            {
                mdfName = chosen;
                mdfBytes = bytes;
                mdfVersionPath = host.Files.PathOf(chosen, "mdf2") ?? chosen;
            }
        }
        if (mdfName == null && !string.IsNullOrWhiteSpace(input.MdfPath) && File.Exists(input.MdfPath))
        {
            bundledMdf = true;
            mdfName = Path.GetFileName(input.MdfPath).Split('.')[0];
            mdfBytes = File.ReadAllBytes(input.MdfPath);
            mdfVersionPath = input.MdfPath;
        }
        if (mdfName == null)
        {
            var auto = ResolveMdfName(host, meshBytes, input.MeshPath);
            if (auto == null)
                return NewAssetResult.Fail("material_unresolved");
            var autoBytes = host.Files.Read(auto, "mdf2");
            if (autoBytes == null)
                return NewAssetResult.Fail("material_unreadable");
            mdfName = auto;
            mdfBytes = autoBytes;
            mdfVersionPath = host.Files.PathOf(auto, "mdf2") ?? auto;
        }
        material = mdfName;
        // 副本按网格名命名、皮肤壳指它（官方示例的形状）：新网格名 + 原版皮肤 id 的组合在游戏里拿不到材质
        // （实测棋盘格），让皮肤壳指向我们自己这份，游戏按我们写的路径加载。
        // 版本后缀跟游戏里那份一致（.mdf2.51）：没有后缀的松散文件游戏不认
        files.Add(new NewAssetFile($"{assetDir}/{name}.mdf2{VersionOf(mdfVersionPath, ".mdf2")}", mdfBytes!));
        skinPayload = $"Character/_kit/_equipment/{category}/{folder}/{name}.mdf2";
        // 借原版材质时不打包 skin 壳：素材表在游戏里已有同名 skin pfb（实测
        // natives/STM/.../Parts/pants/wl/skin/pants_909_wl_m_00.pfb.18），
        // 再注册一个同 id 的壳会跟原版抢，游戏的皮肤目录里就会落到一条空路径上。

        // 碰撞：给了就用它；没给就借原版同部位的一份（官方 readme：「换了 MeshID 就该一起带上 clsp，否则可能缺」）。
        // 文件一律按网格名命名，壳指向我们这一份 —— 与示例拓扑一致，也避免指向不存在的文件。
        string? clspPayload = null;
        byte[]? clspBytes = null;
        var clspVersion = ".3";
        string clspFrom = "none";
        if (!string.IsNullOrWhiteSpace(input.ClspPath) && File.Exists(input.ClspPath))
        {
            clspBytes = File.ReadAllBytes(input.ClspPath);
            clspVersion = VersionOf(input.ClspPath, ".clsp");
            clspFrom = "user";
        }
        else if (BorrowedClsp(host, category, part, gender, sourceName) is { } borrowed)
        {
            clspBytes = host.Files.Read(borrowed.Name, "clsp");
            if (clspBytes != null)
            {
                clspVersion = VersionOf(borrowed.Path, ".clsp");
                clspFrom = $"borrowed:{borrowed.Name}";
            }
        }
        if (clspBytes != null)
        {
            files.Add(new NewAssetFile($"{assetDir}/{name}.clsp{clspVersion}", clspBytes));
            clspPayload = $"Character/_kit/_equipment/{category}/{folder}/{name}.clsp";
        }

        string? chainPayload = null;
        byte[]? chainBytes = null;
        var chainVersion = ".54";
        if (!string.IsNullOrWhiteSpace(input.ChainPath) && File.Exists(input.ChainPath))
        {
            chainBytes = File.ReadAllBytes(input.ChainPath);
            chainVersion = VersionOf(input.ChainPath, ".chain");
        }
        else if (sourceName is { } src && host.Files.Read(src, "chain") is { } borrowedChain)
        {
            // 源网格自带链条（布料摆动）就一起带上：同一条规则，名称对齐即可
            chainBytes = borrowedChain;
            chainVersion = VersionOf(host.Files.PathOf(src, "chain") ?? "", ".chain");
        }
        if (chainBytes != null)
        {
            files.Add(new NewAssetFile($"{assetDir}/{name}.chain{chainVersion}", chainBytes));
            chainPayload = $"Character/_kit/_equipment/{category}/{folder}/{name}.chain";
        }

        // 四个壳：模板取**游戏自己**同类同部位的那份 pfb（当前版本格式），示例包里的 .17 只作最后兜底
        var templates = LoadTemplates();   // 兜底用；游戏自己的 pfb 优先
        var shellFrom = new List<string>();

        var payloads = new (string Kind, string? Payload)[]
        {
            ("mesh", $"Character/_kit/_equipment/{category}/{folder}/{name}.mesh"),
            ("skin", skinPayload),
            ("chain", chainPayload),
            ("clsp", clspPayload),
        };

        foreach (var (kind, payload) in payloads)
        {
            if (payload == null) continue;
            var tpl = GameTemplate(host, kind, category, part, gender, sourceName);
            var bytes = tpl?.Bytes ?? (templates != null && templates.TryGetValue(kind, out var b) ? b : null);
            if (bytes == null) return NewAssetResult.Fail("pfb_template_missing");
            var version = tpl?.Version ?? ".17";
            // 壳只经插座出：这一层不认识 REE-Lib，换实现（或测试塞假壳）不用改这里
            var shellBytes = shells.Rebuild(bytes, payload);
            files.Add(new NewAssetFile($"{partsDir}/{kind}/{name}.pfb{version}", shellBytes));
            shellFrom.Add($"{kind}={tpl?.From ?? "bundled"}{version}");
        }

        // 登记：mesh/skin/chain/clsp 四路；没有的写 nil（gpuc 必须显式 nil，否则残留布料数据会把网格炸开）
        var prefab = new StringBuilder();
        prefab.Append("{\r\n");
        prefab.Append($"    \"mesh_id\": {id},\r\n");
        // 官方示例（Add New Mesh Example-436）：skin_id 与 mesh_id 取同一个值，
        // 皮肤壳自己携带「材质表路径」——游戏只按 id 找壳，不再单独按材质名找 id。
        prefab.Append($"    \"skin_id\": {id},\r\n");
        prefab.Append($"    \"mesh_pfb_path\": \"AppSystem/CharaEdit/ch000/Parts/{RelativeParts(category, part)}/mesh/{name}.pfb\",\r\n");
        prefab.Append($"    \"skin_pfb_path\": \"AppSystem/CharaEdit/ch000/Parts/{RelativeParts(category, part)}/skin/{name}.pfb\",\r\n");
        prefab.Append(chainPayload != null
            ? $"    \"chain_pfb_path\": \"AppSystem/CharaEdit/ch000/Parts/{RelativeParts(category, part)}/chain/{name}.pfb\",\r\n"
            : "    \"chain_pfb_path\": \"nil\",\r\n");
        prefab.Append(clspPayload != null
            ? $"    \"clsp_pfb_path\": \"AppSystem/CharaEdit/ch000/Parts/{RelativeParts(category, part)}/clsp/{name}.pfb\",\r\n"
            : "    \"clsp_pfb_path\": \"nil\",\r\n");
        prefab.Append("    \"gpuc_pfb_path\": \"nil\"\r\n}\r\n");
        files.Add(new NewAssetFile($"reframework/data/MeshModEnabler/prefabs/{catalogKey}/{name}.json",
                                    Encoding.UTF8.GetBytes(prefab.ToString())));

        // 备注：材质是借来的就说清借的谁；源网格部位≠目标槽位（跨部位）单独标一笔——
        // 位置由源网格自己的骨骼决定，游戏不会替我们对齐，面板上要能看出来。
        var notes = new List<string>();
        if (!bundledMdf) notes.Add($"material_copied:{material}");
        // bundledMdf = 手动导入时随文件自带；其余（手选材质名 / 自动反查）都是复制的一份副本，照样记一笔
        if (sourceName != null &&
            TryParse(sourceName, out _, out _, out var sourcePart, out _, out _) &&
            sourcePart != null && !string.Equals(sourcePart, part, StringComparison.OrdinalIgnoreCase))
        {
            notes.Add($"cross_part:{sourcePart}->{part ?? "-"}");
            AppPaths.Log($"cross-part asset: {name} mesh from {sourceName} ({sourcePart}) into slot {part ?? "-"}");
        }
        var note = notes.Count == 0 ? null : string.Join(";", notes);

        AppPaths.Log($"asset {name}: clsp={clspFrom} chain={(chainBytes == null ? "none" : "yes")} " +
                     $"shells=[{string.Join(" ", shellFrom)}] gids={gids?.Length ?? 0}");
        return new NewAssetResult(name, id, category, part, gender, number, material, files, null, note) { Gids = gids, Source = sourceName };
    }

    /// <summary>这份 mdf2 是不是我们自己导出的副本（在 data/imports 下）。是就不能当来源——重导同名资产时会拿自己当母本。</summary>
    private static bool IsImportedCopy(AppHost host, string mdf2)
    {
        var path = host.Files.PathOf(mdf2, "mdf2");
        return path != null && path.Replace('\\', '/').Contains("/data/imports/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 借一份原版同部位、同性别、同分类的 clsp（新网格没有自己的碰撞文件时用）。
    /// 官方示例的 readme 明确说：换 MeshID 时 clsp 应该一起带上，缺了可能就没有碰撞。
    /// </summary>
    private static (string Name, string Path)? BorrowedClsp(
        AppHost host, string category, string? part, string gender, string? sourceName)
    {
        // 1) 源网格自己那份：同一块几何的碰撞体，形状最对得上（Ver.R 的 pants_900_wl_f → pants_900_wl_f.clsp）
        if (sourceName != null && host.Files.PathOf(sourceName, "clsp") is { } own)
            return (sourceName, own);

        // 2) 退而求其次：同分类同部位同性别里任意一份（只是一个可用的碰撞体）
        var suffix = (part == null ? $"_{gender}.clsp" : $"_{part}_{gender}.clsp");
        foreach (var path in host.Files.PathsLike($"/_kit/_equipment/{category}/"))
        {
            var file = path.Replace('\\', '/').Split('/').Last();
            if (!file.Contains(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!path.Contains($"/{category}/", StringComparison.OrdinalIgnoreCase)) continue;
            return (file.Split('.')[0], path);
        }
        return null;
    }

    /// <summary>源网格的原名（`pants_900_wl_f.mesh.260421070` → `pants_900_wl_f`），用来找同名的原版 clsp/chain。</summary>
    private static string? SourceName(string path)
    {
        var file = Path.GetFileName(path);
        var name = file.Split('.')[0];
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>网格自己的分组 id（PartsEnable 位图就是这些位；示例里写的是大整数，不是 ALL）。</summary>
    private static int[]? GidsOf(byte[] meshBytes, string meshPath)
    {
        try { return MeshReader.GroupIds(meshBytes, meshPath); }
        catch (Exception e)
        {
            AppPaths.Log($"gids read failed for {Path.GetFileName(meshPath)}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// 网格里的材质名 → 覆盖它们的 mdf2（要求全覆盖；退而求其次取命中最多那份）。
    /// 与编辑页同一个判据：<see cref="MeshMaterials.IsFullCoverage"/>。
    /// </summary>
    public static string? ResolveMdfName(AppHost host, byte[] meshBytes, string meshPath)
    {
        var materials = MeshReader.MaterialsOf(meshBytes, meshPath);
        if (materials.Length == 0) return null;
        var ranked = host.Materials.Rank(materials).Where(r => !IsImportedCopy(host, r.mdf2)).ToList();
        if (ranked.Count == 0) return null;
        foreach (var (mdf2, hit, total) in ranked)
            if (MeshMaterials.IsFullCoverage(hit, total)) return mdf2;
        return ranked[0].mdf2;
    }

    private static string RelativeParts(string category, string? part) =>
        part == null ? category : $"{category}/{part}";

    /// <summary>源文件的版本后缀（<c>.mesh.260421070</c> → <c>.260421070</c>）；没有就用默认值。</summary>
    private static string VersionOf(string path, string ext)
    {
        var fallback = ext.Equals(".chain", StringComparison.Ordinal) ? ".54" : CrossSlotRefs.DefaultMeshVersion;
        var fileName = Path.GetFileName(path);
        var at = fileName.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return fallback;
        var version = fileName[(at + ext.Length)..];
        // 后缀必须是 `.数字`；空串 / 非数字一律回默认值（写不出无后缀的散文件 —— 那种文件导入索引收不到）
        if (version.Length < 2 || version[0] != '.' || !version[1..].All(char.IsAsciiDigit)) return fallback;
        return version;
    }

    /// <summary>
    /// 壳模板：从游戏 pak 里取同部位、同种类的 pfb（当前游戏版本的格式）。
    /// 示例包的壳是 2024 年版（.pfb.17，RSZ 块尾部 302 B），现版本是 .18（328 B）——
    /// 格式随游戏更新变，所以模板必须跟游戏走，不能跟示例走。
    /// </summary>
    private static (byte[] Bytes, string Version, string From)? GameTemplate(
        AppHost host, string kind, string category, string? part, string gender, string? sourceName)
    {
        var dir = $"/Parts/{RelativeParts(category, part)}/{kind}/";
        var all = host.Files.PathsLike("CharaEdit/ch000" + dir)
            .Where(p => p.Contains(".pfb.", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (all.Count == 0) return null;

        var suffix = part == null ? $"_{gender}.pfb." : $"_{part}_{gender}.pfb.";
        var pick = (sourceName != null ? all.FirstOrDefault(p => Path.GetFileName(p).StartsWith(sourceName + ".pfb.", StringComparison.OrdinalIgnoreCase)) : null)
                   ?? all.FirstOrDefault(p => Path.GetFileName(p).Contains(suffix, StringComparison.OrdinalIgnoreCase))
                   ?? all[0];

        var bytes = host.Files.ReadPath(pick);
        if (bytes == null) return null;

        var name = Path.GetFileName(pick);
        var at = name.IndexOf(".pfb.", StringComparison.OrdinalIgnoreCase);
        var version = at < 0 ? ".18" : name[(at + 4)..];
        return (bytes, version, Path.GetFileNameWithoutExtension(name));
    }

    private static Dictionary<string, byte[]>? LoadTemplates()
    {
        var dir = AppPaths.PfbTemplateDir;
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var kind in new[] { "mesh", "skin", "chain", "clsp" })
        {
            var file = Path.Combine(dir, kind + ".pfb");
            if (!File.Exists(file)) return null;
            result[kind] = File.ReadAllBytes(file);
        }
        return result;
    }
}
