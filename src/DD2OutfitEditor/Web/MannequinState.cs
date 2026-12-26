using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>Blazor 假人面板的状态：性别、头发和六个装备槽位。</summary>
public sealed partial class MannequinState
{
    /// <summary>六个装备槽（顺序 = 分类候选框的固定顺序）。</summary>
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

    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly CharacterPanelModeState _panelMode;
    private readonly object _gate = new();
    private readonly Dictionary<string, string?> _slots = new(StringComparer.Ordinal);
    private string? _gender;
    private string? _hair;
    /// <summary>假人本体（头身发 + 6 槽件）是否显示。骨树恒在，开关只切显隐。</summary>
    private bool _visible = true;
    // 状态1（组件）：这个槽位整件换成指定的网格
    private string? _previewMdf;
    private string? _previewMask;

    public MannequinState(AppHost host, WorkspaceState workspace, SceneAssembler assembler, CharacterPanelModeState panelMode)
    {
        _host = host;
        _workspace = workspace;
        _assembler = assembler;
        _panelMode = panelMode;
        // 假人恒定加载：启动就有性别（默认女），开关只切显隐，不再有「没有假人」这个态
        _gender = "F";
        foreach (var category in Categories) _slots[category] = null;
    }

    public event Action? Changed;

    public string? Gender
    {
        get
        {
            lock (_gate) return _gender;
        }
    }

    public string? Hair
    {
        get
        {
            lock (_gate) return _hair;
        }
    }

    /// <summary>假人本体显示中？（身体 / 头 / 头发 / 6 槽装备）</summary>
    public bool Visible
    {
        get
        {
            lock (_gate) return _visible;
        }
    }

    /// <summary>筛选锁用的性别：只有假人显示着才锁筛选；藏起来时用户在看「剩下的装备」。</summary>
    public string? FilterGender => Visible ? Gender : null;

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

    public IReadOnlyDictionary<string, string?> Slots
    {
        get
        {
            lock (_gate) return new Dictionary<string, string?>(_slots, StringComparer.Ordinal);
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

    public void SetGender(string? gender)
    {
        gender = gender is "M" or "F" ? gender : null;
        var changed = false;

        lock (_gate)
        {
            BeginChangeLocked();
            try
            {
                if (string.Equals(_gender, gender, StringComparison.Ordinal))
                {
                    if (gender != null) return;
                    changed = ClearSlotsLocked();
                }
                else
                {
                    _gender = gender;
                    changed = true;
                    if (gender == null)
                    {
                        ClearSlotsLocked();
                    }
                    // 非空性别**不动槽位**：槽里存的是样式名（不分男女），装配层按当前性别解析
                    // （`SceneAssembler` 找不到就跳过）→ 装备跟着切、对面没有的就脱掉（值留着）、切回去再穿上。
                    // 早先这里会 `RemoveIncompatibleSlotsLocked` 把对面没有的槽删掉，切回去就没了。
                }
            }
            finally
            {
                EndChangeLocked();
            }
        }

        // 换性别后，把当前选中的那件重新穿上（否则切男女后身上是空的）。
        // 只穿同性别的那行：工作区里可能还选着旧性别的行，经 Wear 会把性别又切回去。
        if (gender != null && SameGender(_workspace.Selected, gender)) Wear(_workspace.Selected);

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

    public void Wear(StyleRow? row)
    {
        var gender = Gender;
        if (row == null || gender == null) return;
        lock (_gate) BeginChangeLocked();
        try
        {
            if (!SameGender(row, gender))
            {
                // 另一性别的行（隐藏假人时列表 / 批量的性别筛选解锁，能点到）：假人跟着切性别，
                // 身上的装备按样式名跟着换，对面没有的就脱掉（槽位值留着）。
                SetGender(row.Gender);
                if (Gender != row.Gender) return;   // 数据异常（性别不是 M/F）就不穿
            }
            SetSlot(row.Category, row.Style);
        }
        finally
        {
            lock (_gate) EndChangeLocked();
        }
    }

    /// <summary>这一行属于这个性别？（空行 / 空性别都不算）</summary>
    public static bool SameGender(StyleRow? row, string? gender) =>
        row != null && gender != null &&
        string.Equals(row.Gender, gender, StringComparison.Ordinal);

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
            BeginChangeLocked();
            try { _slots[category] = picked?.Style; }
            finally { EndChangeLocked(); }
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
    /// 整套穿上：套装里的分类直接落到装备槽（空部位 = 置空，不穿），再把 NPC 自带的发型设上。
    /// 与 <see cref="SetSlot"/> 的区别只有两点：一次多个槽一起设、**不改左侧「当前装备」**——
    /// 逐个调 SetSlot 会连着选中几次，最后停在「内衣」那一件上。
    /// </summary>
    public bool ApplyCostume(NpcEntry? npc, NpcCostume costume)
    {
        // 选 NPC 预设 = 「看这个人穿什么」：先把假人性别切到**他本人的**性别。
        // 套装里的样式哈希是按他自己性别的样式表写的：1055 个 NPC 里 275 个的套装在另一性别一条都对不上，
        // 其中 182 个整套都中不了 —— 不切性别的话「女假人 + 男 NPC（如罗德里克：只有男版 Tops_2163/Pants_2063）」
        // 整件解不出来，看上去就是这个 NPC 没有装备。
        var npcGender = GenderCode(npc?.Gender);
        if (npcGender != null && !string.Equals(Gender, npcGender, StringComparison.Ordinal))
            SetGender(npcGender);

        var gender = Gender;
        if (gender == null) return false;

        var resolved = NpcCostumeMap.Resolve(_workspace.WorkingRows, gender, costume);
        var changed = false;
        lock (_gate)
        {
            BeginChangeLocked();
            try
            {
            foreach (var category in CostumeCategories)
            {
                var name = resolved.TryGetValue(category, out var value) ? value : null;
                if (string.Equals(_slots[category], name, StringComparison.Ordinal)) continue;
                _slots[category] = name;
                changed = true;
            }

            // 内衣槽恒为空：套 NPC 时连先前手动选的那件也清掉（否则「套完还穿着内衣」）
            foreach (var category in CostumeSkipCategories)
            {
                if (_slots[category] == null) continue;
                _slots[category] = null;
                changed = true;
            }

            // 头发：取这个 NPC 第一份外观的 `_HairStyle`（`NpcTable.ReadHair` 已换成发型网格名）。
            // 空 = 这个 NPC 没配头发（`_HairStyle = 0` 或网格不存在），保留用户当前发型，不猜。
            if (!string.IsNullOrWhiteSpace(npc?.Hair) && !string.Equals(_hair, npc!.Hair, StringComparison.Ordinal))
            {
                _hair = npc.Hair;
                changed = true;
            }
            }
            finally { EndChangeLocked(); }
        }

        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>「NPC 套装」页中栏能编辑的五个槽（顺序 = 界面行序：头盔 / 面饰 / 披风 / 上衣 / 裤子）；背包、内衣被忽略（不列、不克隆）。</summary>
    public static readonly string[] NpcPresetCategories = ["Helm", "Facewear", "Mantle", "Tops", "Pants"];

    /// <summary>
    /// 「NPC 套装」页的假人同步：把性别、发型与那五个槽直接设成中栏那一套（其余槽 = 背包/内衣清空），
    /// **不碰 `Workspace.Selected`**（与 <see cref="SetSlot"/> 的区别：那里会顺手选中样式行）。
    /// 槽值按当前性别查行（`WorkspaceState.RowOf`），查不到/性别未知就置空 = 不穿，不猜。
    /// </summary>
    public bool ApplyNpcPreset(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        if (gender is not ("M" or "F")) gender = null;
        var changed = false;
        lock (_gate)
        {
            if (gender != null && !string.Equals(_gender, gender, StringComparison.Ordinal))
            {
                _gender = gender;
                changed = true;
            }
            var g = _gender;
            foreach (var category in Categories)
            {
                string? next = null;
                if (NpcPresetCategories.Contains(category, StringComparer.Ordinal) && g != null &&
                    slots.TryGetValue(category, out var name) && !string.IsNullOrWhiteSpace(name))
                {
                    var row = _workspace.RowOf(name!, g);
                    if (row != null && string.Equals(row.Category, category, StringComparison.Ordinal)) next = name;
                }
                if (string.Equals(_slots[category], next, StringComparison.Ordinal)) continue;
                _slots[category] = next;
                changed = true;
            }
            // 头发：同 ApplyCostume——有就设，空 = 不改（没配头发不猜）
            if (!string.IsNullOrWhiteSpace(hair) && !string.Equals(_hair, hair, StringComparison.Ordinal))
            {
                _hair = hair;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>清空身上所有装备（重置装备）。</summary>
    public void ResetSlots()
    {
        bool changed;
        lock (_gate)
        {
            BeginChangeLocked();
            try { changed = ClearSlotsLocked(); }
            finally { EndChangeLocked(); }
        }
        if (changed) Changed?.Invoke();
    }


    /// <summary>拍快照（切状态前调用）。</summary>
    public void SetHair(string? hair)
    {
        var value = string.IsNullOrWhiteSpace(hair) ? null : hair.Trim();
        lock (_gate)
        {
            BeginChangeLocked();
            try
            {
                if (string.Equals(_hair, value, StringComparison.Ordinal)) return;
                _hair = value;
            }
            finally { EndChangeLocked(); }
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
            gender = _gender;
            hair = _hair;
            slots = new Dictionary<string, string?>(_slots, StringComparer.Ordinal);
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

    private bool ClearSlotsLocked()
    {
        var changed = false;
        foreach (var category in Categories)
        {
            if (_slots[category] == null) continue;
            _slots[category] = null;
            changed = true;
        }
        return changed;
    }

    /// <summary>按「分类 + 样式名 + 性别」取行：查行的入口统一走 <see cref="WorkspaceState.RowOf"/>。</summary>
    private StyleRow? FindStyle(string category, string styleName, string gender) =>
        _workspace.RowOf(styleName, gender) is { } row &&
        string.Equals(row.Category, category, StringComparison.Ordinal)
            ? row
            : null;
}
