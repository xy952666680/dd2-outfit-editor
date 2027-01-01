using System.Text.RegularExpressions;

using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 假人面板的**薄视图**：穿戴记录 / 显隐 / 性别 / 发型 / 槽位全部归 <see cref="AppState"/> 的假人切片
/// （模拟 / NPC编辑 各一套记录，每套男女互不共用）；这里只读快照、把写操作转发给 AppState 命令，
/// 并保留预览专用字段（`SetPreviewParts` 不进状态机、不发 Changed）与装配运算（`BuildPayload` → `SceneAssembler`）。
/// <see cref="Changed"/> 由 AppState 提交统一通知（含切面板模式导致激活记录变化）。
/// </summary>
public sealed class MannequinState
{
    /// <summary>七个装备槽（顺序 = 分类候选框的固定顺序：Tops Pants Helm Facewear Mantle Underwear Backpack）。</summary>
    public static readonly string[] Categories = StyleTerms.CategoryOrder;

    private static readonly Regex HairNamePattern = new(@"^hair_\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly AppState _app;
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly SceneAssembler _assembler;
    private readonly object _gate = new();

    public MannequinState(AppState app, AppHost host, WorkspaceState workspace, SceneAssembler assembler)
    {
        _app = app;
        _host = host;
        _workspace = workspace;
        _assembler = assembler;
        _app.MannequinView = this;
    }

    public event Action? Changed;

    internal void NotifyChanged() => Changed?.Invoke();

    public string? Gender => _app.Mannequin.Gender;

    /// <summary>当前性别那套的发型。</summary>
    public string? Hair => _app.Mannequin.Hair;

    /// <summary>假人本体显示中？（身体 / 头 / 头发 / 7 槽装备）</summary>
    public bool Visible => _app.Mannequin.Visible;

    public void SetVisible(bool visible) => _app.SetMannequinVisible(visible);

    /// <summary>当前激活那份的「隐藏外观」开关（NPC编辑 装备页按钮）：七槽装备不在 3D 里画。</summary>
    public bool GearHidden => _app.Mannequin.GearHidden;

    public void ToggleGearHidden() => _app.ToggleMannequinGearHidden();

    public void ToggleVisible() => _app.ToggleMannequin();

    /// <summary>当前性别那套的七个槽（null = 不穿）。</summary>
    public IReadOnlyDictionary<string, string?> Slots => _app.Mannequin.Slots;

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
    public void SetGender(string? gender) => _app.SetMannequinGender(gender);

    /// <summary>
    /// 把一件装备穿到对应槽位：先切到 <paramref name="row"/> 的性别那套记录（互不共用），再把这一件落到该槽；
    /// 隐藏状态下只切记录、不自动显示假人。
    /// </summary>
    public void Wear(StyleRow? row) => _app.Wear(row);

    /// <summary>这一行属于这个性别？（空行 / 空性别都不算）</summary>
    public static bool SameGender(StyleRow? row, string? gender) =>
        row != null && gender != null &&
        string.Equals(row.Gender, gender, StringComparison.Ordinal);

    /// <summary>改当前性别那套的一个槽位（空 = 不穿）。样式按当前性别查。</summary>
    public void SetSlot(string category, string? styleName) => _app.SetMannequinSlot(category, styleName);

    /// <summary>NPC 的 `Gender`（`Male` / `Female` 枚举名）→ 假人性别的 `M` / `F`；读不到回 null（不猜）。</summary>
    public static string? GenderCode(string? npcGender) => npcGender switch
    {
        "Male" => "M",
        "Female" => "F",
        _ => null,
    };

    /// <summary>整套穿上（NPC 列表那套旧入口）：先切到 NPC 本人的性别那套，再一次设多个槽 + 发型；不改左侧「当前装备」。</summary>
    public bool ApplyCostume(NpcEntry? npc, NpcCostume costume) => _app.ApplyCostume(npc, costume);

    /// <summary>NPC 编辑的七个装备槽（顺序 = 装备页签行序：Tops Pants Helm Facewear Mantle Underwear Backpack）；草稿 / 写回 / 预览都按这份。</summary>
    public static readonly string[] NpcPresetCategories = StyleTerms.CategoryOrder;

    /// <summary>
    /// NPC 编辑的假人同步：把性别、发型与七个槽直接设成 NPC 预览 那一份（槽值 null = 不穿；hair null / 空 = 无发型），
    /// 不碰 Workspace.Selected、也不碰模拟那份。性别未知（null）→ 预览性别 null、两套槽与发型清空。
    /// </summary>
    public bool ApplyNpcPreset(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots) =>
        _app.ApplyNpcPreset(gender, hair, slots);

    /// <summary>清空 NPC 预览那份（两性别的七槽 + 发型），性别保留。</summary>
    public void ClearNpcPreview() => _app.ClearNpcPreview();

    /// <summary>清空当前性别那套的所有装备（重置装备）——另一性别那套不动。</summary>
    public void ResetSlots() => _app.ResetMannequinSlots();

    /// <summary>改当前性别那套的发型。</summary>
    public void SetHair(string? hair) => _app.SetMannequinHair(hair);

    // ── 仅 3D 预览用：不进状态机、不发 Changed（避免网关自激）─────────────────

    private IReadOnlyDictionary<string, SceneAssembler.OverridePart>? _previewParts;
    private string? _previewFocus;

    /// <summary>把一件装备的预览覆盖写进来（唯一调用方是 ViewerPanel.PushOnceAsync）。</summary>
    public void SetPreviewParts(IReadOnlyList<PreviewPart>? parts, string? focus = null)
    {
        lock (_gate)
        {
            // 掩码跟 part 一起走：整件装备里只有焦点部位带掩码，其余 "U"
            // Mesh 为空也要收：表示「这一大类由当前装备接管，但没有件」（不穿）。
            // 键必须带分类：`one` 被 Helm / Mantle / Facewear / Underwear 共用。
            var next = parts?
                .Where(p => p.Part != null)
                .GroupBy(p => OverrideKeys.For(p.Category, p.Part!), StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => new SceneAssembler.OverridePart(
                        g.First().Mesh, g.First().Material, g.First().Mask,
                        g.First().SubMesh, g.First().SubMaterial, g.First().SubMask, g.First().Style),
                    StringComparer.Ordinal);
            // 不触发 Changed：这一份只给 3D 预览用，在 push 里发 Changed 会让网关自激一轮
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

    /// <summary>装配运算不在这里：状态归 AppState，运算归 SceneAssembler（纯函数）。</summary>
    public MannequinPayload BuildPayload()
    {
        var man = _app.Mannequin;
        IReadOnlyDictionary<string, SceneAssembler.OverridePart>? previewParts;
        string? previewFocus;
        lock (_gate)
        {
            previewParts = _previewParts;
            previewFocus = _previewFocus;
        }
        return _assembler.Assemble(new SceneAssembler.Request(
            man.Gender, man.Slots, man.Hair,
            OverrideParts: previewParts,
            Visible: man.Visible, HideGear: man.GearHidden, FocusPart: previewFocus));
    }
}
