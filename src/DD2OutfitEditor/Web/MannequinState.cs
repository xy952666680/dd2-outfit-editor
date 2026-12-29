using System.Text.RegularExpressions;

using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// Blazor 假人面板的状态：**模拟 / NPC编辑 各一套记录**，每套里 **男 / 女两套完全独立的穿戴记录**（七个装备槽 + 发型）；
/// 当前用哪套由 `CharacterPanelModeState` 决定（动作模式走模拟那套），两套互不覆盖。
/// <para>
/// 同一套里男女互不共用：切性别 = 换整套（另一性别原样留着）；某性别第一次切过去 = 空槽 + 无发型。
/// 点装备（<see cref="Wear"/>）先切到那一行的性别那套、再落对应槽位（隐藏状态下也不自动显示假人）。
/// 假人不再锁样式列表 / 字段面板 / 批量栏的男女筛选（<c>FilterScope</c> 里没有 Mannequin 锁了）。
/// 模拟不记步（撤销栈是 NPC编辑 自己的 `NpcDraftHistory`）。
/// </para>
/// </summary>
public sealed class MannequinState
{
    /// <summary>七个装备槽（顺序 = 分类候选框的固定顺序：Tops Pants Helm Facewear Mantle Underwear Backpack）。</summary>
    public static readonly string[] Categories = StyleTerms.CategoryOrder;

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

    /// <summary>一套「模式记录」：男 / 女两套穿戴记录（键 = "M" / "F"，互不共用）+ 当前性别。</summary>
    private sealed class OutfitSet
    {
        public readonly Dictionary<string, Outfit> ByGender = new(StringComparer.Ordinal)
        {
            ["M"] = new Outfit(),
            ["F"] = new Outfit(),
        };
        public string? Gender = "F";
    }

    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly CharacterPanelModeState _modes;
    private readonly object _gate = new();
    /// <summary>模拟模式自己那套记录（男女各一份；SetSlot / SetHair / ResetSlots / Wear 写这份）。</summary>
    private readonly OutfitSet _sim = new();
    /// <summary>NPC编辑 的预览记录（男女各一份；`ApplyNpcPreset` 只写这份，切回模拟不丢模拟刚改的装备）。</summary>
    private readonly OutfitSet _npcPreview = new();
    /// <summary>假人本体（头身发 + 7 槽件）是否显示。骨树恒在，开关只切显隐（显隐两套共用一份）。</summary>
    private bool _visible = true;
    // 状态1（组件）：这个槽位整件换成指定的网格
    private string? _previewMdf;
    private string? _previewMask;

    public MannequinState(AppHost host, WorkspaceState workspace, SceneAssembler assembler, CharacterPanelModeState modes)
    {
        _host = host;
        _workspace = workspace;
        _assembler = assembler;
        _modes = modes;
        _modes.Changed += OnPanelModeChanged;
    }

    public event Action? Changed;

    /// <summary>切模式（模拟 ↔ NPC编辑 ↔ 动作）= 换激活的那份记录 / 性别，推一次 3D。</summary>
    private void OnPanelModeChanged() => Changed?.Invoke();

    public string? Gender
    {
        get
        {
            lock (_gate) return ActiveLocked.Gender;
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
            var set = ActiveLocked;
            if (string.Equals(set.Gender, gender, StringComparison.Ordinal)) return;
            set.Gender = gender;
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
                        g.First().SubMesh, g.First().SubMaterial, g.First().SubMask, g.First().Style),
                    StringComparer.Ordinal);
            // 不触发 Changed：这一份只给 3D 预览用（唯一调用方是 ViewerPanel.PushOnceAsync），
            // 在 push 里发 Changed 会让 ViewerPanel 的网关再自激一轮（实测每点一次列表行推两遍、key 相同）
            if (SameParts(_previewParts, next) &&
                string.Equals(_previewFocus, focus, StringComparison.Ordinal)) return;
            _previewParts = next;
            _previewFocus = focus;
        }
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
        if (Array.IndexOf(Categories, category) < 0) return;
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
            foreach (var category in Categories)
            {
                var name = resolved.TryGetValue(category, out var value) ? value : null;
                if (string.Equals(outfit.Slots[category], name, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = name;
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

    /// <summary>NPC 编辑的七个装备槽（顺序 = 装备页签行序：Tops Pants Helm Facewear Mantle Underwear Backpack）；草稿 / 写回 / 预览都按这份。</summary>
    public static readonly string[] NpcPresetCategories = StyleTerms.CategoryOrder;

    /// <summary>
    /// NPC 编辑的假人同步：把性别、发型与七个槽直接设成 **NPC 预览** 那一份（槽值 null = 不穿；<paramref name="hair"/> null / 空 = 不显示头发），
    /// **不碰 `Workspace.Selected`**、也不碰模拟那份记录。写的是那个性别自己那套记录（另一性别那套不动）。
    /// 槽值按当前性别查行（`WorkspaceState.RowOf`），查不到/性别未知就置空 = 不穿，不猜。
    /// **性别未知（null / 非 M/F）**：预览性别置 null（3D 不画身体/头）、两套槽与发型都清空——不能沿用上一个 NPC 的性别模型。
    /// </summary>
    public bool ApplyNpcPreset(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        var changed = false;
        lock (_gate)
        {
            string? nextGender = gender is "M" or "F" ? gender : null;
            if (!string.Equals(_npcPreview.Gender, nextGender, StringComparison.Ordinal))
            {
                _npcPreview.Gender = nextGender;
                changed = true;
            }
            var g = _npcPreview.Gender;
            var outfit = _npcPreview.ByGender[g ?? "F"];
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
            // 头发是外观的一部分：草稿给什么就是什么（null / 空 / 性别未知 = 无发型）
            var hairNext = g == null || string.IsNullOrWhiteSpace(hair) ? null : hair!.Trim();
            if (!string.Equals(outfit.Hair, hairNext, StringComparison.Ordinal))
            {
                outfit.Hair = hairNext;
                changed = true;
            }
            if (g == null)
            {
                // 性别未知：另一性别那套也清掉，别留着旧 NPC 的装备挂在 null 性别的角色上
                foreach (var (key, other) in _npcPreview.ByGender)
                {
                    if (key == "F") continue;
                    foreach (var category in Categories)
                    {
                        if (other.Slots[category] == null) continue;
                        other.Slots[category] = null;
                        changed = true;
                    }
                    if (other.Hair != null) { other.Hair = null; changed = true; }
                }
            }
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>
    /// 清空 NPC 预览那份（两性别的七槽 + 发型）——没选 NPC / 当前 NPC 被重载移除时用，
    /// 不能把上一个 NPC 的外观留在假人身上；性别保留（身体模型照常画，只是不穿）。
    /// </summary>
    public void ClearNpcPreview()
    {
        var changed = false;
        lock (_gate)
        {
            foreach (var outfit in _npcPreview.ByGender.Values)
            {
                foreach (var category in Categories)
                {
                    if (outfit.Slots[category] == null) continue;
                    outfit.Slots[category] = null;
                    changed = true;
                }
                if (outfit.Hair != null)
                {
                    outfit.Hair = null;
                    changed = true;
                }
            }
        }
        if (changed) Changed?.Invoke();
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
            var set = ActiveLocked;
            var outfit = set.ByGender[set.Gender ?? "F"];
            gender = set.Gender;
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

    /// <summary>当前模式激活的那份记录（NPC编辑 = NPC 预览；模拟 / 动作 = 模拟）。</summary>
    private OutfitSet ActiveLocked => _modes.IsNpcEdit ? _npcPreview : _sim;

    /// <summary>激活那份记录里当前性别那套。调用方须持 <see cref="_gate"/>。</summary>
    private Outfit CurrentLocked()
    {
        var set = ActiveLocked;
        return set.ByGender[set.Gender ?? "F"];
    }

    /// <summary>按「分类 + 样式名 + 性别」取行：查行的入口统一走 <see cref="WorkspaceState.RowOf"/>。</summary>
    private StyleRow? FindStyle(string category, string styleName, string gender) =>
        _workspace.RowOf(styleName, gender) is { } row &&
        string.Equals(row.Category, category, StringComparison.Ordinal)
            ? row
            : null;
}