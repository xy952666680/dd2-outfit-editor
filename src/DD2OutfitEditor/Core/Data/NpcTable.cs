using System.Text.RegularExpressions;
using ReeLib;

namespace DD2OutfitEditor.Core;

/// <summary>一套 NPC 套装：分类 → 样式 id（0 = 这一部位不穿）。</summary>
public sealed record NpcCostume(int Index, IReadOnlyDictionary<string, uint> Styles);

/// <summary>
/// 一个 NPC：名字（探针抓的游戏内名字，退 `app.CharacterID` 枚举名如 `ch300000`）、他那几套、发型网格名，
/// 以及第一份外观上的 `_Gender` / `_Species`（存**枚举名**：`Male` / `Female` / `Human` / `Beastman`；
/// 读不到就是 null —— 不猜、不写占位符）。
/// </summary>
public sealed record NpcEntry(
    string Name, uint Id, string? Hair, IReadOnlyList<NpcCostume> Costumes,
    string? Gender = null, string? Species = null, bool HasName = true);

/// <summary>
/// NPC 穿法表：pak 里的 `AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3`（`via.UserData` + RSZ）。
/// <code>
/// app.charaedit.ch000.EditDataTable
///   _EditDatas : Data[]
///     Data._CharacterID : app.CharacterID        ← 哪个 NPC
///     Data._Costumes    : CostumeData[]          ← 他有哪些套（1~6 套）
///       CostumeData._TopsStyle / _PantsStyle / _HelmStyle / _MantleStyle /
///                   _BackpackStyle / _FacewearStyle / _UnderwearStyle   ← 每类的样式哈希
/// </code>
/// 只给「他有哪些套」：游戏按时间段/任务挑哪一套（`QuestNpcOverride._Costume`），这层没有读数，不猜。
/// </summary>
public sealed class NpcTable
{
    /// <summary>NPC 那张表在 pak 里的路径（`ch000` = 人形；兽人在 `ch220/EditDataTable_Master`）。</summary>
    public const string TablePath = "natives/STM/AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3";

    /// <summary>每个 NPC 一条的 RSZ 类名（`_CharacterID` / `_Costumes` / `_Appearances` 所在）。</summary>
    public const string DataClassName = "app.charaedit.ch000.EditDataTable.Data";

    /// <summary>
    /// 把一份 `EditDataTable_Npc.user.3` 的字节解析成 REE-Lib 的 <see cref="UserFile"/>（`FileVersion = 3`）。
    /// 读不了（<c>Read()</c> 回 false）回 null，不抛出 null 以外的兜底。读表（<see cref="Read"/>）与写回
    /// （<c>NpcPresetEdit</c>）共用这一处；返回的 UserFile 握着底层 MemoryStream（不 Dispose，随对象回收——
    /// 写回要拿 <c>RSZ.FileHandler</c> 复放定位偏移，关了就不行）。
    /// **只用于解析 / 定位**：别拿它的 <c>WriteTo</c> 整份写回——那会把实例信息表的类 CRC 换成内置
    /// 类型库那份（与当前游戏文件对不上），见 <c>NpcPresetEdit</c>。
    /// </summary>
    public static UserFile? ReadTable(byte[] bytes, RszParser parser)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(parser);
        var ms = new MemoryStream(bytes, writable: false);
        var fh = new FileHandler(ms, "EditDataTable_Npc.user") { FileVersion = 3 };
        var user = new UserFile(new RszFileOption(GameName.dd2, parser), fh);
        return user.Read() ? user : null;
    }

    /// <summary>CostumeData 的字段 → 样式分类。顺序即下拉里的顺序。</summary>
    public static readonly (string Field, string Category)[] SlotFields =
    [
        ("_TopsStyle", "Tops"), ("_PantsStyle", "Pants"), ("_HelmStyle", "Helm"),
        ("_MantleStyle", "Mantle"), ("_BackpackStyle", "Backpack"),
        ("_FacewearStyle", "Facewear"), ("_UnderwearStyle", "Underwear"),
    ];

    private readonly object _gate = new();
    private IReadOnlyList<NpcEntry> _entries = [];

    public IReadOnlyList<NpcEntry> Entries
    {
        get { lock (_gate) return _entries; }
    }

    /// <summary>读完通知（面板据此刷新下拉）；每轮载入发一次。</summary>
    public event Action? Loaded;

    /// <summary>
    /// 按当前文件读 NPC 表。**只在 AppHost.LoadGame 里调**（与样式表同一轮载入、_loadGate 串行化），
    /// 别在面板首帧另起一条路径 —— 以前那样「只读一次」，探针补抓到名字后界面不刷新（要重启程序）。
    /// </summary>
    public bool Load(GameFiles files)
    {
        var entries = Read(files);
        lock (_gate) _entries = entries;
        Loaded?.Invoke();
        return entries.Count > 0;
    }

    private static IReadOnlyList<NpcEntry> Read(GameFiles files)
    {
        var parser = PfbBuilder.SharedParser;
        if (parser == null)
        {
            AppPaths.Log("npc: 没有 REE-Lib 类型库（res/rsz/rsz_template.json.gz），NPC 表读不了");
            return [];
        }

        var hit = files.ProbePath(TablePath);
        if (hit == null)
        {
            AppPaths.Log("npc: pak 里找不到 " + TablePath);
            return [];
        }

        var names = CharacterIdNames(files.GameDir);          // 兜底：ch300000 这种枚举名
        var display = ProbeNames(files.GameDir);              // 正解：探针抓的游戏内名字（跟着游戏语言）
        var hairNames = HairStyleNames(files.GameDir);         // app.HairStyle 取值 → 发型网格名
        // 性别 / 种族：`app.Gender` / `app.Species` 的值是**名字哈希**（不是 0/1 下标），
        // 实测 Male=2776536455 / Female=1910070090、Human=2501532887 / Beastman=3666037007，
        // 所以只能拿枚举表比对。表来自游戏根 `Enums_Internal.hpp`，缺文件就留空。
        var genderNames = EnumNames(files.GameDir, "Gender");
        var speciesNames = EnumNames(files.GameDir, "Species");
        var mixedGender = 0;
        var hairMeshes = files.MeshNames
            .Where(n => n.StartsWith("hair_", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<NpcEntry>();
        try
        {
            var user = ReadTable(hit.Value.data, parser);
            if (user == null)
            {
                AppPaths.Log("npc: REE-Lib 读不了 " + TablePath);
                return [];
            }

            foreach (var inst in user.RSZ.InstanceList)
            {
                if (inst.RszClass?.name != DataClassName) continue;

                uint id = 0;
                string? hairOf = null;
                string? genderOf = null;
                string? speciesOf = null;
                IReadOnlyList<NpcCostume> costumes = [];
                for (var i = 0; i < inst.Fields.Length && i < inst.Values.Length; i++)
                {
                    switch (inst.Fields[i].name)
                    {
                        case "_CharacterID" when inst.Values[i] is { } raw:
                            id = Convert.ToUInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
                            break;
                        case "_Costumes" when inst.Values[i] is System.Collections.IList rows:
                            costumes = ReadCostumes(rows);
                            break;
                        // 发型 / 性别 / 种族都在 _Appearances 里（不在 _Costumes 里）：一个 NPC 最多 3 份外观，
                        // 实测 1 份×537 / 2 份×515 / 3 份×3，第一份就是主外观。
                        case "_Appearances" when inst.Values[i] is System.Collections.IList apps:
                        {
                            var ap = ReadAppearance(apps, hairNames, hairMeshes, genderNames, speciesNames);
                            hairOf = ap.Hair;
                            genderOf = ap.Gender;
                            speciesOf = ap.Species;
                            if (ap.MixedGender) mixedGender++;
                            break;
                        }
                    }
                }

                if (id == 0) continue;
                var hasName = display.ContainsKey(id) || names.ContainsKey(id);
                var name = display.TryGetValue(id, out var displayName)
                    ? displayName
                    : names.TryGetValue(id, out var enumName)
                        ? enumName
                        : id.ToString(System.Globalization.CultureInfo.InvariantCulture);

                // 名字表里有条目、但内容就是编号本身（`Enums_Internal.hpp` 里 `ch300936` 这种枚举名）→ 不算真名
                if (IsCodeName(name)) hasName = false;
                list.Add(new NpcEntry(name, id, hairOf, costumes, genderOf, speciesOf, hasName));
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 解析失败（{e.GetType().Name}: {e.Message}）");
            return [];
        }

        AppPaths.Log($"npc: {list.Count} 个 NPC / {list.Sum(e => e.Costumes.Count)} 套服装 / {list.Count(e => e.Hair != null)} 个带发型" +
                     $" / 性别 {list.Count(e => e.Gender != null)} / 种族 {list.Count(e => e.Species != null)}" +
                     $"{(mixedGender > 0 ? $" / {mixedGender} 个多外观性别不一致" : "")}" +
                     $"（名字表 {(names.Count > 0 ? "Enums_Internal.hpp" : "缺，显示数字 id")}）");
        return list;
    }

    /// <summary>
    /// 读一份 `_Appearances`：**取第一份外观**的 `_Gender` / `_Species`，发型取「第一份能解析到真网格的」
    /// （外观里存的是 `app.HairStyle` 的哈希，不是网格名；0 = None 即这个 NPC 没配头发，
    /// 枚举里查不到或网格不在包里 —— 实测 `Style_038` / `Style_300` / `Style_301` —— 一律 null，不编一个出来）。
    /// `MixedGender` = 这个 NPC 的多份外观性别不一致 —— 那时「NPC 性别」本身不是单值，
    /// 仍按第一份显示，但要计数报出来（数据事实，不猜）。
    /// </summary>
    private static (string? Hair, string? Gender, string? Species, bool MixedGender) ReadAppearance(
        System.Collections.IList apps, Dictionary<uint, string> hairNames, HashSet<string> meshes,
        Dictionary<uint, string> genders, Dictionary<uint, string> speciesNames)
    {
        string? hair = null, gender = null, species = null;
        var seenGenders = new HashSet<uint>();
        foreach (var item in apps)
        {
            if (item is not RszInstance row) continue;

            var g = UIntField(row, "_Gender");
            if (g != 0)
            {
                seenGenders.Add(g);
                if (gender == null && genders.TryGetValue(g, out var genderName)) gender = genderName;
            }

            var sp = UIntField(row, "_Species");
            if (species == null && sp != 0 && speciesNames.TryGetValue(sp, out var speciesName)) species = speciesName;

            if (hair == null)
            {
                var h = UIntField(row, "_HairStyle");
                if (h != 0 && hairNames.TryGetValue(h, out var hairName) && meshes.Contains(hairName)) hair = hairName;
            }
        }
        return (hair, gender, species, seenGenders.Count > 1);
    }

    /// <summary>按字段名取一个无符号整数；字段不在 / 值为 null 就回 0。</summary>
    public static uint UIntField(RszInstance row, string field)
    {
        var at = Array.FindIndex(row.Fields, f => f.name == field);
        if (at < 0 || at >= row.Values.Length || row.Values[at] is not { } raw) return 0;
        try { return Convert.ToUInt32(raw, System.Globalization.CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    /// <summary>
    /// `app.HairStyle` 枚举值 → 发型网格名，规则是「枚举名 `Style_028` 对应网格 `hair_028`」。
    /// 实测 88 个 `Style_*` 里 85 个能在包里找到同名网格（`Style_038` / `Style_300` / `Style_301` 没有）。
    /// **不是哈希**：`app.HairStyle` 的取值和 `hair_000` 的 murmur3 是两套空间（实测 68 种取值 0 命中），
    /// 只能按枚举编号拼名字。
    /// </summary>
    public static Dictionary<uint, string> ParseHairStyleNames(string hppText)
    {
        var map = new Dictionary<uint, string>();
        var at = hppText.IndexOf("enum HairStyle {", StringComparison.Ordinal);
        if (at < 0) return map;
        var end = hppText.IndexOf('}', at);
        if (end < 0) return map;
        foreach (Match m in Regex.Matches(hppText[at..end], @"^\s*Style_(\d+)\s*=\s*(\d+)", RegexOptions.Multiline))
        {
            if (uint.TryParse(m.Groups[2].Value, out var value)) map[value] = "hair_" + m.Groups[1].Value;
        }
        return map;
    }

    private static Dictionary<uint, string> HairStyleNames(string? gameDir)
    {
        if (string.IsNullOrEmpty(gameDir)) return [];
        var path = Path.Combine(gameDir, "Enums_Internal.hpp");
        if (!File.Exists(path)) return [];
        try { return ParseHairStyleNames(File.ReadAllText(path)); }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 读 HairStyle 名字表失败（{e.GetType().Name}）");
            return [];
        }
    }

    private static IReadOnlyList<NpcCostume> ReadCostumes(System.Collections.IList rows)
    {
        var costumes = new List<NpcCostume>(rows.Count);
        foreach (var item in rows)
        {
            if (item is not RszInstance row) continue;
            var styles = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var (field, category) in SlotFields)
            {
                var at = Array.FindIndex(row.Fields, f => f.name == field);
                if (at < 0 || at >= row.Values.Length) continue;
                try
                {
                    styles[category] = Convert.ToUInt32(row.Values[at], System.Globalization.CultureInfo.InvariantCulture);
                }
                catch
                {
                    styles[category] = 0;   // 读不出来就当「不穿」——不编一个值
                }
            }
            costumes.Add(new NpcCostume(costumes.Count + 1, styles));
        }
        return costumes;
    }

    /// <summary>
    /// 探针抓的 NPC 名字：`reframework/data/dd2_outfit_probe.json` 的 `npc.names[]`
    /// （`id` = `_CharacterID` 的值，`records[0].name` = 游戏当前语言的显示名）。
    /// 拿不到就返回空表，调用方退回枚举名/数字，不编名字。
    /// </summary>
    private static Dictionary<uint, string> ProbeNames(string? gameDir)
    {
        var map = new Dictionary<uint, string>();
        if (string.IsNullOrEmpty(gameDir)) return map;
        var data = Path.Combine(gameDir, "reframework", "data");
        map = ReadProbeNames(Path.Combine(data, "dd2_outfit_probe.json"));
        // 主 dump 的 npc.names 抓空时（探针在捏人界面跑：get_Normal() 是空的 → records 全 null）退到独立那份
        if (map.Count == 0) map = ReadProbeNames(Path.Combine(data, "dd2_npc_probe.json"));
        if (map.Count == 0)
            AppPaths.Log("npc: 探针 npc.names 没有名字（records 为空）→ 显示名退回枚举名/数字（进游戏重跑探针可恢复）");
        return map;
    }

    /// <summary>读一份探针 json 的 <c>npc.names[]</c>（<c>id</c> + <c>records[].name</c>）；读不了/为空都返回空表。</summary>
    private static Dictionary<uint, string> ReadProbeNames(string path)
    {
        var map = new Dictionary<uint, string>();
        if (!File.Exists(path)) return map;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("npc", out var npc) ||
                !npc.TryGetProperty("names", out var names) || names.ValueKind != System.Text.Json.JsonValueKind.Array)
                return map;
            foreach (var row in names.EnumerateArray())
            {
                if (!row.TryGetProperty("id", out var idEl) ||
                    !uint.TryParse(idEl.ToString(), out var id)) continue;
                if (!row.TryGetProperty("records", out var recs) || recs.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                foreach (var rec in recs.EnumerateArray())
                {
                    var text = rec.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(text)) { map[id] = text!; break; }
                }
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 读探针名字表失败（{e.GetType().Name}）");
        }
        return map;
    }

    /// <summary>
    /// `app.CharacterID` 的枚举名（`ch300000` 这种）：游戏根目录的 `Enums_Internal.hpp` 是最省事的来源。
    /// 没有这份文件的机器 → 返回空表，界面显示数字 id（不猜名字）。
    /// </summary>
    private static Dictionary<uint, string> CharacterIdNames(string? gameDir) => EnumNames(gameDir, "CharacterID");

    /// <summary>
    /// 从游戏根 `Enums_Internal.hpp` 读 `enum <Name> { A = 1, B = 2 }` 的「值 → 名字」表。
    /// 这些枚举的值是**名字的哈希**（`app.Gender`：None=0 / Male=2776536455 / Female=1910070090；
    /// `app.Species`：Human=2501532887 / Beastman=3666037007），所以「0=男、1=女」这种猜法一律是错的。
    /// 文件不在 / 解析失败就回空表，调用方按「读不到」处理（留空，不写占位符）。
    /// </summary>
    private static Dictionary<uint, string> EnumNames(string? gameDir, string enumName)
    {
        if (string.IsNullOrEmpty(gameDir)) return new Dictionary<uint, string>();
        var path = Path.Combine(gameDir, "Enums_Internal.hpp");
        if (!File.Exists(path)) return new Dictionary<uint, string>();
        try
        {
            return ParseEnumNames(File.ReadAllText(path), enumName);
        }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 读 {enumName} 名字表失败（{e.GetType().Name}）");
            return new Dictionary<uint, string>();
        }
    }

    /// <summary>
    /// 名字内容就是编号本身吗（`ch300936`）：`Enums_Internal.hpp` 的 `CharacterID` 里既有人名
    /// （`丝莉` 这种由探针给的中文名）也有「枚举名 = ch 编号」的条目，后者算不上真名——
    /// 搜索不搜它、首字母排序也把它归到「没抓到名字」那一批。
    /// </summary>
    public static bool IsCodeName(string name)
    {
        if (name.Length < 4) return false;
        if (name[0] is not ('c' or 'C') || name[1] is not ('h' or 'H')) return false;
        for (var i = 2; i < name.Length; i++)
        {
            if (!char.IsAsciiDigit(name[i])) return false;
        }
        return true;
    }

    /// <summary>同上，纯文本解析（测试拿一段头文件片段直接打，不需要真游戏目录）。</summary>
    public static Dictionary<uint, string> ParseEnumNames(string text, string enumName)
    {
        var map = new Dictionary<uint, string>();
        var at = text.IndexOf("enum " + enumName + " {", StringComparison.Ordinal);
        if (at < 0) return map;
        var end = text.IndexOf('}', at);
        if (end < 0) return map;
        foreach (Match m in Regex.Matches(text[at..end], @"^\s*([A-Za-z0-9_]+)\s*=\s*(\d+)", RegexOptions.Multiline))
        {
            if (uint.TryParse(m.Groups[2].Value, out var value)) map[value] = m.Groups[1].Value;
        }
        return map;
    }
}

/// <summary>
/// 套装 → 「这一格穿哪件」。查行只认 <see cref="StyleRow"/>，由哈希反查样式名（<see cref="StylesBuilder.HashName"/>）。
/// 套装里没给的分类、以及样式表里查不到的分类都给 <c>null</c> = 不穿（空部位置空，不编值）。
/// </summary>
public static class NpcCostumeMap
{
    public static IReadOnlyDictionary<string, string?> Resolve(
        IEnumerable<StyleRow> rows, string gender, NpcCostume costume)
    {
        var byHash = new Dictionary<uint, string>();
        foreach (var row in rows)
        {
            if (!string.Equals(row.Gender, gender, StringComparison.Ordinal)) continue;
            byHash[StylesBuilder.HashName(row.Style)] = row.Style;
        }

        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (_, category) in NpcTable.SlotFields)
        {
            result[category] = null;
            if (!costume.Styles.TryGetValue(category, out var id) || id == 0) continue;
            if (byHash.TryGetValue(id, out var name)) result[category] = name;
        }
        return result;
    }
}
