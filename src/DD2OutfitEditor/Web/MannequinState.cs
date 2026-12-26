using System.Text.RegularExpressions;

using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// Blazor 假人面板的状态：当前性别 + **男 / 女两套完全独立的穿戴记录**（七个装备槽 + 发型）。
/// <para>
/// 两套记录互不共用：切性别 = 换整套（另一性别原样留着）；某性别第一次切过去 = 空槽 + 无发型。
/// 点装备（<see cref="Wear"/>）先切到那一行的性别那套、再落对应槽位（隐藏状态下也不自动显示假人）。
/// 假人不再锁样式列表 / 字段面板 / 批量栏的男女筛选（<c>FilterScope</c> 里没有 Mannequin 锁了）。
/// 模拟不记步：撤销栈与 NPC编辑 以后再接（NPC编辑 与 模拟完全独立、互斥）。
/// </para>
/// </summary>
public sealed class MannequinState
{
    /// <summary>七个装备槽（顺序 = 分类候选框的固定顺序）。</summary>
    public static readonly string[] Categories = StyleTerms.CategoryOrder;

    /// <summary>
    /// NPC 套装不应用的槽：内衣。表里 1655 套有 1649 套带 `_UnderwearStyle`（1647 个还能解析到
    /// `Underwear_000` / `Underwear_001`），照抄一定会给假人穿上内衣。用户口径：「选了 NPC 之后
    /// 不要给我穿上内衣，内衣槽恒为空」——所以这一槽既不套用、也显式清空（连先前手动选的也清掉）。
    /// </summary>
    public static readonly string[] CostumeSkipCategories = ["Underwear"];

    /// <summary>NPC 套装实际落到的槽（= <see cref="Categories"/> 去掉 <see cref="CostumeSkipCategories"/>）。</summary>
    public static readonly string[] CostumeCategories =
        Categories.Where(c => !CostumeSkipCategories.Contains(c, StringComparer.Ordinal)).ToArray();

    // 与旧 viewer/mannequin.js 的 HIDE_TARGET 完全一致。

    private static readonly Regex HairNamePattern = new(@"^hair_\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>一个性别的一整套穿戴记录（七个槽 + 发型）。</summary>
    private sealed class Outfit
    {
        public readonly Dictionary<string, string?> Slots = new(StringComparer.Ordinal);
        public string? Hair;

        public Outfit()
        {
            foreach (var category in Categories) Slots[category] = null;
        }
    }

    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly object _gate = new();
    /// <summary>男 / 女两套记录（键 = "M" / "F"），互不共用。</summary>
    private readonly Dictionary<string, Outfit> _outfits = new(StringComparer.Ordinal)
    {
        ["M"] = new Outfit(),
        ["F"] = new Outfit(),
    };
    private string _gender = "F";
    /// <summary>假人本体（头身发 + 7 槽件）是否显示。骨树恒在，开关只切显隐（显隐两套共用一份）。</summary>
    private bool _visible = true;
    // 状态1（组件）：这个槽位整件换成指定的网格
    private string? _previewMdf;
    private string? _previewMask;

    public MannequinState(AppHost host, WorkspaceState workspace, SceneAssembler assembler)
    {
        _host = host;
        _workspace = workspace;
        _assembler = assembler;
        // 假人恒定加载：启动就有性别（默认女），开关只切显隐，不再有「没有假人」这个态
        _gender = "F";
    }

    public event Action? Changed;

    public string? Gender
    {
        get
        {
            lock (_gate) return _gender;
        }
    }

    /// <summary>当前性别那套的发型。</summary>
    public string? Hair
    {
        get
        {
            lock (_gate) return CurrentLocked().Hair;
        }
    }

    /// <summary>假人本体显示中？（身体 / 头 / 头发 / 7 槽装备）</summary>
    public bool Visible
    {
        get
        {
            lock (_gate) return _visible;
        }
    }

    public void SetVisible(bool visible)
    {
        lock (_gate)
        {
            if (_visible == visible) return;
            _visible = visible;
        }
        Changed?.Invoke();
    }

    public void ToggleVisible() => SetVisible(!Visible);

    /// <summary>当前性别那套的七个槽（null = 不穿）。</summary>
    public IReadOnlyDictionary<string, string?> Slots
    {
        get
        {
            lock (_gate) return new Dictionary<string, string?>(CurrentLocked().Slots, StringComparer.Ordinal);
        }
    }

    public IReadOnlyList<string> HairOptions =>
        _host.Meshes.Names.Where(name => HairNamePattern.IsMatch(name)).Order(StringComparer.Ordinal).ToArray();

    public IReadOnlyList<StyleRow> SlotStyles(string category)
    {
        var gender = Gender;
        if (gender == null) return Array.Empty<StyleRow>();
        return _workspace.WorkingRows
            .Where(row => string.Equals(row.Category, category, StringComparison.Ordinal) &&
                          string.Equals(row.Gender, gender, StringComparison.Ordinal))
            .OrderBy(row => row.Number)
            .ThenBy(row => row.Style, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>换性别：只切到那个性别自己那套记录（另一套原样留着），不抄槽位、不动 Workspace 选中。</summary>
    public void SetGender(string? gender)
    {
        if (gender is not ("M" or "F")) return;
        var changed = false;
        lock (_gate)
        {
            if (string.Equals(_gender, gender, StringComparison.Ordinal)) return;
            _gender = gender;
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>把一件装备穿到对应槽位——左栏列表、批量面板、换性别都走这一个入口。</summary>
    public void SetPreviewParts(IReadOnlyList<PreviewPart>? parts, string? focus = null)
    {
        lock (_gate)
        {
            // 掩码跟 part 一起走：整件装备里只有焦点部位带掩码，其余 "U"
            // Mesh 为空**也要收**：那表示「这一大类由当前装备接管，但没有件」（不穿）。
            // 过滤掉就等于把接管让回假人自己的槽件——用户改「不穿」时裤子还穿在身上。
            // 键必须带分类：`one` 被 Helm / Mantle / Facewear / Underwear 共用，
            // 只按 Part 做键会让「覆盖了披风」把头盔也当成被接管（槽件整条跳过）。
            var next = parts?
                .Where(p => p.Part != null)
                .GroupBy(p => OverrideKeys.For(p.Category, p.Part!), StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => new SceneAssembler.OverridePart(
                        g.First().Mesh, g.First().Material, g.First().Mask,
                        g.First().SubMesh, g.First().SubMaterial, g.First().SubMask),
                    StringComparer.Ordinal);
            // 同一份 parts 再设一次不发事件：push 里每次都会设，发了就自激成 90ms 一轮
            if (SameParts(_previewParts, next) &&
                string.Equals(_previewFocus, focus, StringComparison.Ordinal)) return;
            _previewParts = next;
            _previewFocus = focus;
        }
        Changed?.Invoke();
    }

    private static bool SameParts(
        IReadOnlyDictionary<string, SceneAssembler.OverridePart>? a,
        IReadOnlyDictionary<string, SceneAssembler.OverridePart>? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.Count != b.Count) return false;
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other)) return false;
            if (other != value) return false;
        }
        return true;
    }

    public void EnsureGender(string? gender)
    {
        if (Gender != null) return;
        if (gender != "F" && gender != "M") return;
        SetGender(gender);
    }

    /// <summary>
    /// 把一件装备穿到对应槽位：先切到 <paramref name="row"/> 的性别那套记录（互不共用），再把这一件落到该槽；
    /// 隐藏状态下只切记录、不自动显示假人。左栏样式列表 / 批量 / NPC 列表的装备行都走这一个入口
    /// （NPC 列表的接线后面再改）。
    /// </summary>
    public void Wear(StyleRow? row)
    {
        if (row == null || row.Gender is not ("M" or "F")) return;
        SetGender(row.Gender);
        SetSlot(row.Category, row.Style);
    }

    /// <summary>这一行属于这个性别？（空行 / 空性别都不算）</summary>
    public static bool SameGender(StyleRow? row, string? gender) =>
        row != null && gender != null &&
        string.Equals(row.Gender, gender, StringComparison.Ordinal);

    /// <summary>改当前性别那套的一个槽位（空 = 不穿）。样式按当前性别查（<see cref="FindStyle"/>）。</summary>
    public void SetSlot(string category, string? styleName)
    {
        if (!SceneAssembler.PartsByCategory.ContainsKey(category)) return;
        var gender = Gender;
        if (gender == null) return;

        StyleRow? picked = null;
        if (!string.IsNullOrWhiteSpace(styleName))
        {
            picked = FindStyle(category, styleName, gender);
            if (picked == null) return;
        }

        lock (_gate)
        {
            CurrentLocked().Slots[category] = picked?.Style;
        }

        if (picked != null) _workspace.Select(picked);
        Changed?.Invoke();
    }

    /// <summary>NPC 的 `Gender`（`Male` / `Female` 枚举名）→ 假人性别的 `M` / `F`；读不到回 null（不猜）。</summary>
    public static string? GenderCode(string? npcGender) => npcGender switch
    {
        "Male" => "M",
        "Female" => "F",
        _ => null,
    };

    /// <summary>
    /// 整套穿上（NPC 列表那套旧入口，现在没人调）：先切到 NPC 本人的性别那套，再一次设多个槽 + 发型；
    /// 不改左侧「当前装备」。
    /// </summary>
    public bool ApplyCostume(NpcEntry? npc, NpcCostume costume)
    {
        var npcGender = GenderCode(npc?.Gender);
        if (npcGender != null && !string.Equals(Gender, npcGender, StringComparison.Ordinal))
            SetGender(npcGender);

        var gender = Gender;
        if (gender == null) return false;

        var resolved = NpcCostumeMap.Resolve(_workspace.WorkingRows, gender, costume);
        var changed = false;
        lock (_gate)
        {
            var outfit = CurrentLocked();
            foreach (var category in CostumeCategories)
            {
                var name = resolved.TryGetValue(category, out var value) ? value : null;
                if (string.Equals(outfit.Slots[category], name, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = name;
                changed = true;
            }

            // 内衣槽恒为空：套 NPC 时连先前手动选的那件也清掉（否则「套完还穿着内衣」）
            foreach (var category in CostumeSkipCategories)
            {
                if (outfit.Slots[category] == null) continue;
                outfit.Slots[category] = null;
                changed = true;
            }

            // 头发：取这个 NPC 第一份外观的 `_HairStyle`（`NpcTable.ReadHair` 已换成发型网格名）。
            // 空 = 这个 NPC 没配头发（`_HairStyle = 0` 或网格不存在），保留用户当前发型，不猜。
            if (!string.IsNullOrWhiteSpace(npc?.Hair) && !string.Equals(outfit.Hair, npc!.Hair, StringComparison.Ordinal))
            {
                outfit.Hair = npc.Hair;
                changed = true;
            }
        }

        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>「NPC 套装」页中栏能编辑的五个槽（顺序 = 界面行序：头盔 / 面饰 / 披风 / 上衣 / 裤子）；背包、内衣被忽略（不列、不克隆）。</summary>
    public static readonly string[] NpcPresetCategories = ["Helm", "Facewear", "Mantle", "Tops", "Pants"];

    /// <summary>
    /// 「NPC 套装」页的假人同步：把性别、发型与那五个槽直接设成中栏那一套（其余槽 = 背包/内衣清空），
    /// **不碰 `Workspace.Selected`**。写的是那个性别自己那套记录（另一性别那套不动）。
    /// 槽值按当前性别查行（`WorkspaceState.RowOf`），查不到/性别未知就置空 = 不穿，不猜。
    /// </summary>
    public bool ApplyNpcPreset(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        var changed = false;
        lock (_gate)
        {
            if (gender is "M" or "F" && !string.Equals(_gender, gender, StringComparison.Ordinal))
            {
                _gender = gender;
                changed = true;
            }
            var g = _gender;
            var outfit = CurrentLocked();
            foreach (var category in Categories)
            {
                string? next = null;
                if (NpcPresetCategories.Contains(category, StringComparer.Ordinal) && g != null &&
                    slots.TryGetValue(category, out var name) && !string.IsNullOrWhiteSpace(name))
                {
                    var row = _workspace.RowOf(name!, g);
                    if (row != null && string.Equals(row.Category, category, StringComparison.Ordinal)) next = name;
                }
                if (string.Equals(outfit.Slots[category], next, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = next;
                changed = true;
            }
            // 头发：同 ApplyCostume——有就设，空 = 不改（没配头发不猜）
            if (!string.IsNullOrWhiteSpace(hair) && !string.Equals(outfit.Hair, hair, StringComparison.Ordinal))
            {
                outfit.Hair = hair;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>清空当前性别那套的所有装备（重置装备）——另一性别那套不动。</summary>
    public void ResetSlots()
    {
        bool changed;
        lock (_gate)
        {
            var outfit = CurrentLocked();
            changed = false;
            foreach (var category in Categories)
            {
                if (outfit.Slots[category] == null) continue;
                outfit.Slots[category] = null;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>改当前性别那套的发型。</summary>
    public void SetHair(string? hair)
    {
        var value = string.IsNullOrWhiteSpace(hair) ? null : hair.Trim();
        lock (_gate)
        {
            var outfit = CurrentLocked();
            if (string.Equals(outfit.Hair, value, StringComparison.Ordinal)) return;
            outfit.Hair = value;
        }
        Changed?.Invoke();
    }

    private readonly SceneAssembler _assembler;

    private IReadOnlyDictionary<string, SceneAssembler.OverridePart>? _previewParts;
    // 编辑页的「当前网格」部位：关假人时岛只画这一条（当前网格优先于当前装备）
    private string? _previewFocus;

    /// <summary>装配运算不在这里：状态归我，运算归 SceneAssembler（纯函数）。</summary>
    public MannequinPayload BuildPayload()
    {
        string? gender, hair;
        Dictionary<string, string?> slots;
        string? previewMdf, previewMask, previewFocus;
        IReadOnlyDictionary<string, SceneAssembler.OverridePart>? previewParts;
        lock (_gate)
        {
            var outfit = CurrentLocked();
            gender = _gender;
            hair = outfit.Hair;
            slots = new Dictionary<string, string?>(outfit.Slots, StringComparer.Ordinal);
            previewMdf = _previewMdf;
            previewMask = _previewMask;
            previewParts = _previewParts;
            previewFocus = _previewFocus;
        }

        return _assembler.Assemble(new SceneAssembler.Request(
            gender, slots, hair,
            OverrideMdf: previewMdf, OverrideMask: previewMask, OverrideParts: previewParts,
            Visible: Visible, FocusPart: previewFocus));
    }

    /// <summary>当前性别那套记录。调用方须持 <see cref="_gate"/>。</summary>
    private Outfit CurrentLocked() => _outfits[_gender];

    /// <summary>按「分类 + 样式名 + 性别」取行：查行的入口统一走 <see cref="WorkspaceState.RowOf"/>。</summary>
    private StyleRow? FindStyle(string category, string styleName, string gender) =>
        _workspace.RowOf(styleName, gender) is { } row &&
        string.Equals(row.Category, category, StringComparison.Ordinal)
            ? row
            : null;
}
