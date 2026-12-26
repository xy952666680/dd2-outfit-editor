using System.Text.RegularExpressions;
using ReeLib;

namespace DD2OutfitEditor.Core;

/// <summary>一套 NPC 套装：分类 → 样式 id（0 = 这一部位不穿）。</summary>
public sealed record NpcCostume(int Index, IReadOnlyDictionary<string, uint> Styles);

/// <summary>
/// 一个 NPC（表里一条 `Data` / 一个 `_CharacterID`）：名字（探针抓的游戏内名字，退 `app.CharacterID` 枚举名如 `ch300000`）、
/// 他那几套、发型网格名，以及第一份外观上的 `_Gender` / `_Species`（存**枚举名**：`Male` / `Female` / `Human` / `Beastman`；
/// 读不到就是 null —— 不猜、不写占位符）。
/// <para>
/// `Appearances` = `_Appearances[]` 每一份外观（`P1..Pn`，含自己的名字 / 性别 / 种族 / 发型 / 体型）；`CodeName` = 枚举代号
/// （`ch300377`；没有 `Enums_Internal.hpp` 时是数字 id）—— 外观没真名时按 `{代号}·p{N}` 显示。`Name` / `Hair` / `Gender` /
/// `Species` 保留为第一份外观的便捷值（现有调用方照旧用）。
/// </para>
/// </summary>
public sealed record NpcEntry(
    string Name, uint Id, string? Hair, IReadOnlyList<NpcCostume> Costumes,
    string? Gender = null, string? Species = null, bool HasName = true,
    IReadOnlyList<NpcAppearance>? Appearances = null, string? CodeName = null)
{
    /// <summary>这个 NPC 的外观列表（`_Appearances[]`，P1..Pn）。旧构造没给 `Appearances` 时按单值字段凑一份外观 0。</summary>
    public IReadOnlyList<NpcAppearance> AllAppearances =>
        Appearances is { Count: > 0 } apps
            ? apps
            : [new NpcAppearance(0, HasName ? Name : null, Gender, Species, Hair, [])];

    /// <summary>外观没真名时用的代号（`ch3xxxx`；没填 `CodeName` 的旧构造退 `Name`）。</summary>
    public string CodeLabel => string.IsNullOrEmpty(CodeName) ? Name : CodeName!;
}

/// <summary>体型条目（`_BodyEdit` / `_FaceEdit` 的一项）：`BodyEditID` 哈希（= `body-sliders.json` 的 `hash`）+ 游戏内部值（s16）。</summary>
public sealed record NpcBodyEntry(uint Hash, int Value);

/// <summary>
/// 一份外观（`_Appearances[]` 的一项；界面写作 `·p{N}`，N = Index + 1）：探针名字（`npc.names[].records[]` 里
/// `appearance` 对上的那条，没抓到 = null）、性别 / 种族（枚举名）、发型网格名、体型（`_BodyEdit` 原始条目 —— 顺序与
/// 重复 key 原样保留，不换算）、脸部位置（在 `_FaceEdit` 里，见 <see cref="NpcTable.FacePositionOf"/>；没存 = null）。
/// </summary>
public sealed record NpcAppearance(
    int Index, string? Name, string? Gender, string? Species, string? Hair,
    IReadOnlyList<NpcBodyEntry> Body, int? FacePosition = null);

/// <summary>
/// NPC 列表的一行 = 一个 NPC 的一份外观（P1..Pn）。同一个 NPC 的多行共享它的 `_Costumes[]`（展开的套列表一样、
/// 改装备两份一起变）；`DisplayName` = 有真名用名字（科洛维丝 / 匹斯提亚），没真名 `{代号}·p{N}`（`ch300021·p2`）。
/// </summary>
public sealed record NpcRow(NpcEntry Npc, NpcAppearance Appearance)
{
    public uint Id => Npc.Id;

    /// <summary>这份外观有真名吗（探针按 appearance 下标给的名字）。</summary>
    public bool HasName => !string.IsNullOrEmpty(Appearance.Name);

    /// <summary>行名：有真名 = 名字；没真名 = `{代号}·p{N}`（N 从 1 起）。</summary>
    public string DisplayName => HasName ? Appearance.Name! : $"{Npc.CodeLabel}·p{Appearance.Index + 1}";
}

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
        var display = ProbeNames(files.GameDir);              // 正解：探针抓的游戏内名字，id → 外观下标 → 名字（跟着游戏语言）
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
                IReadOnlyList<NpcCostume> costumes = [];
                IReadOnlyList<NpcAppearance> appearances = [];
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
                        // 外观数组（1~3 份，实测 1 份×537 / 2 份×515 / 3 份×3）：每份自己的名字 / 性别 / 种族 / 发型 / 体型。
                        // `_Appearances` 在 `_CharacterID` 后面，名字要按 id + 外观下标取 —— 先读 id 再进这一支。
                        case "_Appearances" when inst.Values[i] is System.Collections.IList apps:
                            appearances = ReadAppearances(apps, id, display, hairNames, hairMeshes, genderNames, speciesNames, out var mixed);
                            if (mixed) mixedGender++;
                            break;
                    }
                }

                if (id == 0) continue;
                if (appearances.Count == 0)
                    appearances = [new NpcAppearance(0, ProbeNameOf(display, id, 0), null, null, null, [])];
                var primaryName = appearances.Select(a => a.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n));
                var code = names.TryGetValue(id, out var enumName)
                    ? enumName
                    : id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var hasName = primaryName != null && !IsCodeName(primaryName);
                var name = hasName ? primaryName! : code;
                // 兼容旧调用方：Hair / Gender / Species 仍取「第一份读得到的」（与旧 ReadAppearance 同口径）
                var hairOf = appearances.Select(a => a.Hair).FirstOrDefault(h => h != null);
                var genderOf = appearances.Select(a => a.Gender).FirstOrDefault(g => g != null);
                var speciesOf = appearances.Select(a => a.Species).FirstOrDefault(sp => sp != null);
                list.Add(new NpcEntry(name, id, hairOf, costumes, genderOf, speciesOf, hasName, appearances, code));
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 解析失败（{e.GetType().Name}: {e.Message}）");
            return [];
        }

        AppPaths.Log($"npc: {list.Count} 个 NPC / {list.Sum(e => e.Costumes.Count)} 套服装" +
                     $" / {list.Sum(e => e.AllAppearances.Count)} 份外观（{list.Sum(e => e.AllAppearances.Count(a => a.Body.Count > 0))} 份带体型）" +
                     $" / {list.Count(e => e.Hair != null)} 个带发型" +
                     $" / 性别 {list.Count(e => e.Gender != null)} / 种族 {list.Count(e => e.Species != null)}" +
                     $"{(mixedGender > 0 ? $" / {mixedGender} 个多外观性别不一致" : "")}" +
                     $"（名字表 {(names.Count > 0 ? "Enums_Internal.hpp" : "缺，显示数字 id")}）");
        return list;
    }

    /// <summary>
    /// 读一份 `_Appearances`（P1..Pn）：每份自己的探针名字（按 `appearance` 下标）、`_Gender` / `_Species`（枚举名）、
    /// 发型网格名（`_HairStyle` 枚举值 → `hair_NNN`，解析不到 / 网格不在包里 = null）、体型（`_BodyEdit` 原始条目）与
    /// 脸部位置（`_FaceEdit`）。`MixedGender` = 这个 NPC 的多份外观性别不一致（仍按第一份显示，但要计数报出来）。
    /// </summary>
    private static IReadOnlyList<NpcAppearance> ReadAppearances(
        System.Collections.IList apps, uint id, Dictionary<uint, Dictionary<int, string>> probeNames,
        Dictionary<uint, string> hairNames, HashSet<string> meshes,
        Dictionary<uint, string> genders, Dictionary<uint, string> speciesNames, out bool mixedGender)
    {
        var list = new List<NpcAppearance>(apps.Count);
        var seenGenders = new HashSet<uint>();
        var index = 0;
        foreach (var item in apps)
        {
            if (item is not RszInstance row) { index++; continue; }

            var g = UIntField(row, "_Gender");
            string? gender = null;
            if (g != 0)
            {
                seenGenders.Add(g);
                if (genders.TryGetValue(g, out var genderName)) gender = genderName;
            }

            var sp = UIntField(row, "_Species");
            string? species = sp != 0 && speciesNames.TryGetValue(sp, out var speciesName) ? speciesName : null;

            string? hair = null;
            var h = UIntField(row, "_HairStyle");
            if (h != 0 && hairNames.TryGetValue(h, out var hairName) && meshes.Contains(hairName)) hair = hairName;

            list.Add(new NpcAppearance(
                index, ProbeNameOf(probeNames, id, index), gender, species, hair,
                BodyEntriesOf(row), FacePositionOf(row)));
            index++;
        }
        mixedGender = seenGenders.Count > 1;
        return list;
    }

    /// <summary>探针里这个 NPC 这份外观的名字（没记录 / 名字是 `ch3xxxx` 这种编号 = null）。</summary>
    private static string? ProbeNameOf(Dictionary<uint, Dictionary<int, string>> map, uint id, int appearanceIndex)
    {
        if (!map.TryGetValue(id, out var byApp) || !byApp.TryGetValue(appearanceIndex, out var name)) return null;
        return string.IsNullOrWhiteSpace(name) || IsCodeName(name) ? null : name;
    }

    /// <summary>
    /// 一份外观的 `_BodyEdit` 原始条目（顺序、重复 key 原样保留；不换算）。元素是 `app.CharacterEditDefine.EditValueData`
    /// 结构体（`_EditKeyHash` / `_Value`，不是 InstanceList 里的实例）；`List&lt;object&gt;` 或裸 `byte[]`（每项 8 字节）都认。
    /// </summary>
    public static IReadOnlyList<NpcBodyEntry> BodyEntriesOf(RszInstance appearance)
    {
        var at = Array.FindIndex(appearance.Fields, f => f.name == "_BodyEdit");
        if (at < 0 || at >= appearance.Values.Length) return [];
        return ReadBodyList(appearance.Values[at]);
    }

    /// <summary>
    /// 一份外观的「脸部位置」（`Face_General_Face__Up__1__Down`，hash = <see cref="BodySliderCatalog.FacePositionHash"/>）：
    /// 它存在 `_FaceEdit` 里（不在 `_BodyEdit`），没存 = null；重复 key 取最后一条。
    /// </summary>
    public static int? FacePositionOf(RszInstance appearance)
    {
        var hash = BodySliderCatalog.FacePositionHash;
        if (hash == 0) return null;
        var at = Array.FindIndex(appearance.Fields, f => f.name == "_FaceEdit");
        if (at < 0 || at >= appearance.Values.Length) return null;
        int? value = null;
        foreach (var entry in ReadBodyList(appearance.Values[at]))
            if (entry.Hash == hash) value = entry.Value;
        return value;
    }

    /// <summary>`_BodyEdit` / `_FaceEdit` 字段值 → 条目列表；认 `IList`（元素 `RszInstance`）与裸字节（8 字节一项）两种形状。</summary>
    private static IReadOnlyList<NpcBodyEntry> ReadBodyList(object? value)
    {
        var list = new List<NpcBodyEntry>();
        if (value is byte[] raw)
        {
            for (var o = 0; o + 8 <= raw.Length; o += 8)
                list.Add(new NpcBodyEntry(BitConverter.ToUInt32(raw, o), BitConverter.ToInt16(raw, o + 4)));
            return list;
        }
        if (value is not System.Collections.IList items) return list;
        foreach (var item in items)
        {
            if (item is RszInstance entry)
                list.Add(new NpcBodyEntry(UIntField(entry, "_EditKeyHash"), IntField(entry, "_Value")));
            else if (item is byte[] rawItem && rawItem.Length >= 8)
                list.Add(new NpcBodyEntry(BitConverter.ToUInt32(rawItem, 0), BitConverter.ToInt16(rawItem, 4)));
        }
        return list;
    }

    /// <summary>按字段名取一个有符号整数（`_Value` 是 s16）；字段不在 / 值为 null 就回 0。</summary>
    private static int IntField(RszInstance row, string field)
    {
        var at = Array.FindIndex(row.Fields, f => f.name == field);
        if (at < 0 || at >= row.Values.Length || row.Values[at] is not { } raw) return 0;
        try { return Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture); }
        catch { return 0; }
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
    /// <summary>`_HairStyle` 字段名（外观级 `app.HairStyle` 枚举值，不是样式哈希）。</summary>
    public const string HairStyleField = "_HairStyle";

    /// <summary>体型条目数组字段名（外观 `AppearanceData._BodyEdit`，稀疏 `EditValueData` 数组）。</summary>
    public const string BodyEditField = "_BodyEdit";

    /// <summary>脸部条目数组字段名（外观 `AppearanceData._FaceEdit`，结构同 `_BodyEdit`，脸部位置那条在这）。</summary>
    public const string FaceEditField = "_FaceEdit";

    /// <summary>`_BodyEdit` / `_FaceEdit` 这类 `EditValueData` 数组字段的原始条目（顺序原样、重复 key 保留）。</summary>
    public static IReadOnlyList<NpcBodyEntry> FieldEntries(RszInstance row, string field)
    {
        var at = Array.FindIndex(row.Fields, f => f.name == field);
        if (at < 0 || at >= row.Values.Length) return [];
        return ReadBodyList(row.Values[at]);
    }

    /// <summary>发型网格名 → `app.HairStyle` 枚举值（<see cref="ParseHairStyleNames"/> 的逆；缺文件空表）。</summary>
    public static Dictionary<string, uint> HairStyleValues(string? gameDir)
    {
        var rev = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var (value, name) in HairStyleNames(gameDir)) rev[name] = value;
        return rev;
    }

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
    /// 探针抓的 NPC 名字：`reframework/data/dd2_outfit_probe.json` 的 `npc.names[]`（`id` = `_CharacterID` 的值，
    /// `records[]` 每条带 `appearance` / `name`）→ id → 外观下标 → 名字：同一 NPC 的第二份外观（819194497 外观 1 = 匹斯提亚）
    /// 也有自己的名字。拿不到就返回空表，调用方退回枚举名/数字，不编名字。
    /// </summary>
    private static Dictionary<uint, Dictionary<int, string>> ProbeNames(string? gameDir)
    {
        if (string.IsNullOrEmpty(gameDir)) return [];
        var data = Path.Combine(gameDir, "reframework", "data");
        var map = ReadProbeNames(Path.Combine(data, "dd2_outfit_probe.json"));
        // 主 dump 的 npc.names 抓空时（探针在捏人界面跑：get_Normal() 是空的 → records 全 null）退到独立那份
        if (map.Count == 0) map = ReadProbeNames(Path.Combine(data, "dd2_npc_probe.json"));
        if (map.Count == 0)
            AppPaths.Log("npc: 探针 npc.names 没有名字（records 为空）→ 显示名退回枚举名/数字（进游戏重跑探针可恢复）");
        return map;
    }

    private static Dictionary<uint, Dictionary<int, string>> ReadProbeNames(string path)
    {
        if (!File.Exists(path)) return [];
        try { return ParseProbeNames(File.ReadAllText(path)); }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 读探针名字表失败（{e.GetType().Name}）");
            return [];
        }
    }

    /// <summary>
    /// 纯文本解析探针 json 的 <c>npc.names[]</c>：id → 外观下标 → 名字（`records[]` 每条 `appearance` + `name`；
    /// record 没写 appearance 当 0；空名 / `ch3xxxx` 编号跳过）。读不了 / 没这一段回空表（不抛）。
    /// </summary>
    public static Dictionary<uint, Dictionary<int, string>> ParseProbeNames(string json)
    {
        var map = new Dictionary<uint, Dictionary<int, string>>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("npc", out var npc) ||
                !npc.TryGetProperty("names", out var names) || names.ValueKind != System.Text.Json.JsonValueKind.Array)
                return map;
            foreach (var row in names.EnumerateArray())
            {
                if (!row.TryGetProperty("id", out var idEl) || !uint.TryParse(idEl.ToString(), out var id)) continue;
                if (!row.TryGetProperty("records", out var recs) || recs.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                foreach (var rec in recs.EnumerateArray())
                {
                    if (rec.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                    var text = rec.TryGetProperty("name", out var nm) && nm.ValueKind == System.Text.Json.JsonValueKind.String ? nm.GetString() : null;
                    if (string.IsNullOrWhiteSpace(text) || IsCodeName(text!)) continue;
                    var index = rec.TryGetProperty("appearance", out var ap) && int.TryParse(ap.ToString(), out var ai) && ai >= 0 ? ai : 0;
                    if (!map.TryGetValue(id, out var byApp)) map[id] = byApp = [];
                    byApp.TryAdd(index, text!.Trim());
                }
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"npc: 解析探针名字失败（{e.GetType().Name}）");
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
