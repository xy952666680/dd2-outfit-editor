using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 一次提交改了哪些切片（订阅方按位判断是否需要重绘）。</summary>
[Flags]
public enum AppChange
{
    None = 0,
    /// <summary>左栏列表 / 中栏页 / 批量开关。</summary>
    Nav = 1,
    /// <summary>焦点：样式行 / 网格绑定 / NPC 装备行。</summary>
    Focus = 2,
    /// <summary>角色面板模式 / 假人显示相关。</summary>
    Panel = 4,
    /// <summary>假人切片：显隐 / 性别 / 两套穿戴记录（模拟 / NPC预览）/ 发型 / 槽位。</summary>
    Man = 8,
    /// <summary>样式文档会话切片：选中行 / 部位 / 草稿与落盘 / 步历史 / 对照（值仍由 WorkspaceState 持有，命令经 AppState 提交）。</summary>
    StyleDoc = 16,
    /// <summary>NPC 文档会话切片：选中 NPC/外观/套、草稿/已应用/头发/体型脸部/步历史/克隆/对照。</summary>
    NpcDoc = 32,
    /// <summary>网格文档会话切片：分组草稿 / 树缓存 / 眼睛 / 步历史 / 几何版本。</summary>
    MeshDoc = 64,
    /// <summary>体型切片：模拟 / NPC编辑 × 男女滑块值、NPC 体型跟踪、Revision。</summary>
    Body = 128,
    /// <summary>批量替换会话切片：激活 / 源目标 / 筛选 / 勾选 / 高亮 / 结果状态。</summary>
    Batch = 256,
    All = Nav | Focus | Panel | Man | StyleDoc | NpcDoc | MeshDoc | Body | Batch,
}

/// <summary>体型切片的只读快照（Phase 3C）。</summary>
public sealed record BodyDocSnapshot(
    long Revision,
    uint NpcId,
    int NpcAppearance,
    string? NpcGender);

/// <summary>网格文档会话切片的只读快照（Phase 3B）。</summary>
public sealed record MeshDocSnapshot(
    long GeometryVersion,
    int TreeCount,
    int DraftCount,
    int DirtyCount,
    int HiddenMeshCount,
    int UndoMeshCount);

/// <summary>NPC 文档会话切片的只读快照（Phase 3A；详细存取仍走 NpcPresetState 薄视图方法）。</summary>
public sealed record NpcDocSnapshot(
    uint SelectedId,
    int AppearanceIndex,
    int CostumeIndex,
    int DraftRevision,
    bool CompareOriginal,
    bool CurrentNpcHasDraft,
    bool CurrentNpcHasApplied,
    int StepCount,
    string? SaveError);

/// <summary>样式文档会话切片的只读快照（聚合 WorkspaceState 的界面侧读数）。</summary>
public sealed record StyleDocSnapshot(
    StyleRow? Selected,
    string Part,
    string ExtraPart,
    bool ShowOriginal,
    bool HasDraft,
    bool HasAppliedEdit,
    int DraftStepCount,
    bool CanUndoDraft,
    bool CanRedoDraft,
    int DraftVersion,
    long DataVersion,
    bool Locked);

/// <summary>假人切片的只读快照（当前激活那份记录：NPC编辑 = NPC预览，模拟 / 动作 = 模拟）。</summary>
public sealed record MannequinSnapshot(
    bool Visible,
    string? Gender,
    string? Hair,
    IReadOnlyDictionary<string, string?> Slots);

/// <summary>AppState 的只读快照。</summary>
public sealed record AppSnapshot(
    LeftListKind LeftList,
    CenterPage Center,
    EditLayer ActiveEdit,
    CharacterPanelMode PanelMode,
    StyleRow? StyleRow,
    MeshEditTarget? MeshTarget,
    string? Part,
    bool BatchActive,
    StyleRow? NpcEquipTarget,
    MannequinSnapshot Mannequin,
    StyleDocSnapshot Style);

/// <summary>
/// 界面状态机（Phase 1）：统一持有 **Nav（左栏列表 / 中栏页 / 批量）+ Focus（网格绑定 / NPC 装备行）+ Panel（角色面板模式）**。
/// <para>
/// 一次意图 = 一把锁内把相关切片全改完 → **一次提交**（版本号自增 + 一次 <see cref="Changed"/>），
/// 订阅方只看到最终状态（不再出现左栏改了、中栏没改的中间态）。
/// 旧的 <see cref="LeftListState"/> / <see cref="CharacterPanelModeState"/> 变成薄视图（读这里的状态、由这里的提交统一通知），
/// <see cref="EditorContext"/> 是对外门面（兼容既有组件调用）。
/// </para>
/// <para>假人装备 / 样式工作副本 / NPC 与网格草稿 / 体型值仍归各自文档 store（Phase 2/3 再迁）。</para>
/// </summary>
public sealed partial class AppState : IDisposable
{
    private readonly WorkspaceState _workspace;
    private readonly object _gate = new();

    private LeftListKind _left = LeftListKind.Style;
    private CenterPage _center = CenterPage.StyleEditor;
    private MeshEditTarget? _mesh;
    private StyleRow? _npcEquip;
    private bool _batch;
    private CharacterPanelMode _panelMode = CharacterPanelMode.Simulate;

    private long _navVersion;
    private long _focusVersion;
    private long _panelVersion;
    private long _manVersion;
    private long _styleVersion;
    private long _npcVersion;
    private long _meshVersion;
    private long _bodyVersion;
    private long _batchVersion;
    private bool _disposed;

    // 假人切片：模拟 / NPC编辑 各一套记录（每套男女互不共用七槽 + 发型）；显隐共用一份
    private sealed class Outfit
    {
        public readonly Dictionary<string, string?> Slots = new(StringComparer.Ordinal);
        public string? Hair;

        public Outfit()
        {
            foreach (var category in MannequinState.Categories) Slots[category] = null;
        }
    }

    private sealed class OutfitSet
    {
        public readonly Dictionary<string, Outfit> ByGender = new(StringComparer.Ordinal)
        {
            ["M"] = new Outfit(),
            ["F"] = new Outfit(),
        };
        public string? Gender = "F";
    }

    private readonly OutfitSet _sim = new();
    private readonly OutfitSet _npcPreview = new();
    private bool _manVisible = true;

    internal LeftListState? LeftView;
    internal CharacterPanelModeState? PanelView;
    internal MannequinState? MannequinView;
    internal NpcPresetState? NpcPresetView;
    internal FileEditState? MeshView;

    public AppState(WorkspaceState workspace) : this(workspace, null, null, null, null, null, null) { }

    public AppState(WorkspaceState workspace, AppHost? host, NpcEditStore? store,
        NewAssetState? assets, SceneAssembler? assembler, MeshLookup? lookup, Localizer? localizer = null)
    {
        _workspace = workspace;
        InitBodyState();
        if (host != null && store != null)
        {
            _npcHost = host;
            _npcStore = store;
            LoadApplied();
            _npcHost.Npcs.Loaded += OnTableLoaded;
        }
        if (host != null && assets != null && assembler != null && lookup != null)
            InitializeMeshDoc(host, assets, assembler, lookup);
        if (host != null && lookup != null && localizer != null)
            InitializeBatch(localizer);
    }

    /// <summary>一次提交后发一次；参数是本次改动的切片位。</summary>
    public event Action<AppChange>? Changed;

    public long NavVersion { get { lock (_gate) return _navVersion; } }
    public long FocusVersion { get { lock (_gate) return _focusVersion; } }
    public long PanelVersion { get { lock (_gate) return _panelVersion; } }
    public long ManVersion { get { lock (_gate) return _manVersion; } }
    public long StyleVersion { get { lock (_gate) return _styleVersion; } }
    public long NpcVersion { get { lock (_gate) return _npcVersion; } }
    public long MeshVersion { get { lock (_gate) return _meshVersion; } }
    public long BodyVersion { get { lock (_gate) return _bodyVersion; } }
    public long BatchVersion { get { lock (_gate) return _batchVersion; } }

    public LeftListKind LeftList { get { lock (_gate) return _left; } }
    public CenterPage Center { get { lock (_gate) return _batch ? CenterPage.BatchPanel : _center; } }
    public CharacterPanelMode PanelMode { get { lock (_gate) return _panelMode; } }
    public bool BatchActive { get { lock (_gate) return _batch; } }
    public MeshEditTarget? MeshTarget { get { lock (_gate) return _mesh; } }
    public StyleRow? NpcEquipTarget { get { lock (_gate) return _npcEquip; } }
    public bool IsMeshEditor { get { lock (_gate) return _center == CenterPage.MeshEditor; } }
    public bool IsStyleEditor { get { lock (_gate) return _center == CenterPage.StyleEditor; } }
    public bool IsNpcEquipOpen { get { lock (_gate) return _npcEquip != null; } }

    public bool IsNpcEquip(StyleRow row)
    {
        StyleRow? target;
        lock (_gate) target = _npcEquip;
        return target != null &&
               string.Equals(target.Style, row.Style, StringComparison.Ordinal) &&
               string.Equals(target.Gender, row.Gender, StringComparison.Ordinal);
    }

    public EditLayer ActiveEdit
    {
        get
        {
            lock (_gate)
            {
                if (_batch) return EditLayer.Batch;
                return _center switch
                {
                    CenterPage.MeshEditor => EditLayer.MeshEdit,
                    CenterPage.StyleEditor => EditLayer.StyleEdit,
                    _ => _panelMode == CharacterPanelMode.NpcEdit ? EditLayer.NpcEdit : EditLayer.Simulate,
                };
            }
        }
    }

    public MannequinSnapshot Mannequin
    {
        get
        {
            lock (_gate) return MannequinNoLock();
        }
    }

    private MannequinSnapshot MannequinNoLock()
    {
        var set = ActiveOutfitLocked();
        var outfit = set.ByGender[set.Gender ?? "F"];
        return new MannequinSnapshot(_manVisible, set.Gender, outfit.Hair,
            new Dictionary<string, string?>(outfit.Slots, StringComparer.Ordinal));
    }

    public StyleDocSnapshot StyleDoc
    {
        get
        {
            lock (_gate) return StyleDocNoLock();
        }
    }

    private StyleDocSnapshot StyleDocNoLock()
    {
        var selected = _workspace.Selected;
        return new StyleDocSnapshot(
            selected,
            _workspace.Part,
            _workspace.ExtraPart,
            _workspace.ShowOriginal,
            _workspace.HasDraft,
            _workspace.HasAppliedEdit,
            _workspace.DraftStepCount,
            _workspace.CanUndoDraft,
            _workspace.CanRedoDraft,
            _workspace.DraftVersion,
            _workspace.DataVersion,
            selected != null && _workspace.IsLocked(selected));
    }

    public AppSnapshot Snapshot
    {
        get
        {
            lock (_gate)
                return new AppSnapshot(
                    _left,
                    _batch ? CenterPage.BatchPanel : _center,
                    ActiveEditNoLock(),
                    _panelMode,
                    _workspace.Selected,
                    _mesh,
                    _workspace.Part,
                    _batch,
                    _npcEquip,
                    MannequinNoLock(),
                    StyleDocNoLock());
        }
    }

    private EditLayer ActiveEditNoLock()
    {
        if (_batch) return EditLayer.Batch;
        return _center switch
        {
            CenterPage.MeshEditor => EditLayer.MeshEdit,
            CenterPage.StyleEditor => EditLayer.StyleEdit,
            _ => _panelMode == CharacterPanelMode.NpcEdit ? EditLayer.NpcEdit : EditLayer.Simulate,
        };
    }

    // ── 意图（全部走 Commit：改完一次性提交）──────────────────────────

    /// <summary>只换左栏列表（内部 / 测试用）：不改中栏与模式。</summary>
    public void SetLeftListKind(LeftListKind kind)
    {
        bool leftChanged;
        lock (_gate)
        {
            leftChanged = _left != kind;
            _left = kind;
        }
        Commit(AppChange.Nav, nameof(SetLeftListKind), leftChanged: leftChanged);
    }

    /// <summary>点左栏列表按钮：左栏列表 + 中栏页 + 角色面板模式一次换完。</summary>
    public void SwitchLeftList(LeftListKind kind)
    {
        bool leftChanged, panelChanged;
        lock (_gate)
        {
            leftChanged = _left != kind;
            _left = kind;
            _mesh = null;
            _npcEquip = null;
            switch (kind)
            {
                case LeftListKind.Mesh:
                    _center = CenterPage.MeshEditor;
                    panelChanged = _panelMode != CharacterPanelMode.Simulate;
                    _panelMode = CharacterPanelMode.Simulate;
                    break;
                case LeftListKind.Style:
                    _center = CenterPage.StyleEditor;
                    panelChanged = _panelMode != CharacterPanelMode.Simulate;
                    _panelMode = CharacterPanelMode.Simulate;
                    break;
                default:
                    _center = CenterPage.None;
                    panelChanged = _panelMode != CharacterPanelMode.NpcEdit;
                    _panelMode = CharacterPanelMode.NpcEdit;
                    break;
            }
        }
        using (_workspace.Silence()) _workspace.Select(null);
        var change = AppChange.All;
        if (panelChanged && _npcHost != null)
        {
            ApplyNpcPanelModeChangeNoPublish();
            change |= AppChange.NpcDoc;
        }
        Commit(change, nameof(SwitchLeftList), leftChanged, panelChanged);
    }

    /// <summary>样式列表里点/选装备行：中栏回装备修改页（选中/穿着由调用方做）。</summary>
    public void OpenStyleEdit(StyleRow? row)
    {
        _ = row;
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = null;
            _center = CenterPage.StyleEditor;
        }
        Commit(AppChange.Focus, nameof(OpenStyleEdit));
    }

    /// <summary>NPC 列表里点装备行：中栏进装备修改页，左栏留在 NPC 列表（选中/穿着由调用方做）。</summary>
    public void OpenNpcEquip(StyleRow row)
    {
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = row;
            _center = CenterPage.StyleEditor;
        }
        Commit(AppChange.Focus, nameof(OpenNpcEquip));
    }

    /// <summary>NPC 列表点装备行的一步入口：选中行 + 打开这件的装备修改页（一次提交）。</summary>
    public void OpenNpcEquipFor(StyleRow row)
    {
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = row;
            _center = CenterPage.StyleEditor;
        }
        using (_workspace.Silence()) _workspace.Select(row);
        Commit(AppChange.Focus | AppChange.StyleDoc, nameof(OpenNpcEquipFor));
    }

    /// <summary>回 NPC 套装页（点 NPC 行）：关掉装备编辑态，中栏回空。</summary>
    public void CloseNpcEquip()
    {
        bool changed;
        lock (_gate)
        {
            if (_npcEquip == null && !(_left == LeftListKind.Npc && _center == CenterPage.StyleEditor)) return;
            _npcEquip = null;
            if (_left == LeftListKind.Npc) _center = CenterPage.None;
            changed = true;
        }
        if (changed) Commit(AppChange.Focus, nameof(CloseNpcEquip));
    }

    /// <summary>关 NPC 装备页并清掉当前选中行（一次提交；换槽后跟着假人槽走时用）。</summary>
    public void CloseNpcEquipAndClear()
    {
        lock (_gate)
        {
            _npcEquip = null;
            if (_left == LeftListKind.Npc) _center = CenterPage.None;
        }
        using (_workspace.Silence()) _workspace.Select(null);
        Commit(AppChange.Focus | AppChange.StyleDoc, nameof(CloseNpcEquipAndClear));
    }

    /// <summary>进网格修改页并绑定这张网格：显式关掉 NPC 装备页，不再依赖模式变化事件。</summary>
    public void OpenMeshEdit(MeshEditTarget target)
    {
        bool changed;
        lock (_gate)
        {
            changed = !Equals(_mesh, target) || _center != CenterPage.MeshEditor || _npcEquip != null;
            _mesh = target;
            _npcEquip = null;
            _center = CenterPage.MeshEditor;
        }
        if (changed) Commit(AppChange.Focus, nameof(OpenMeshEdit));
    }

    /// <summary>退出批量：按左栏当前那张列表把中栏模式换回去（不清选中 / 绑定，批量期间的状态照旧）。</summary>
    public void EndBatch()
    {
        lock (_gate)
        {
            _batch = false;
            _center = _left switch
            {
                LeftListKind.Npc => CenterPage.None,
                LeftListKind.Mesh => CenterPage.MeshEditor,
                _ => CenterPage.StyleEditor,
            };
        }
        Commit(AppChange.Nav, nameof(EndBatch));
    }

    /// <summary>批量会话进入/退出（批量页盖住中栏；底层中栏模式记在 [_center]）。</summary>
    public void SetBatchActive(bool active)
    {
        lock (_gate)
        {
            if (_batch == active) return;
            _batch = active;
        }
        Commit(AppChange.Nav, nameof(SetBatchActive));
    }

    /// <summary>
    /// 角色面板装备行「编辑」：模拟 → 左栏切回样式列表 + 中栏装备修改页 + 3D 模拟并选中这件；
    /// NPC编辑 → 中栏开这件的装备修改页，左栏留在 NPC 列表。
    /// </summary>
    public void EditFromMannequin(StyleRow row)
    {
        bool leftChanged, panelChanged;
        lock (_gate)
        {
            if (_panelMode == CharacterPanelMode.NpcEdit)
            {
                _mesh = null;
                _npcEquip = row;
                _center = CenterPage.StyleEditor;
                leftChanged = false;
                panelChanged = false;
            }
            else
            {
                leftChanged = _left != LeftListKind.Style;
                _left = LeftListKind.Style;
                _mesh = null;
                _npcEquip = null;
                _center = CenterPage.StyleEditor;
                panelChanged = _panelMode != CharacterPanelMode.Simulate;
                _panelMode = CharacterPanelMode.Simulate;
            }
        }
        using (_workspace.Silence()) _workspace.Select(row);
        var change = AppChange.All;
        if (panelChanged && _npcHost != null)
        {
            ApplyNpcPanelModeChangeNoPublish();
            change |= AppChange.NpcDoc;
        }
        Commit(change, nameof(EditFromMannequin), leftChanged, panelChanged);
    }

    /// <summary>切角色面板模式（模拟 / NPC编辑 / 动作）。</summary>
    public void SetPanelMode(CharacterPanelMode mode)
    {
        bool panelChanged;
        lock (_gate)
        {
            panelChanged = _panelMode != mode;
            _panelMode = mode;
        }
        if (panelChanged && _npcHost != null) ApplyNpcPanelModeChangeNoPublish();
        var change = AppChange.Panel | (panelChanged ? AppChange.Man : AppChange.None);
        if (panelChanged && _npcHost != null) change |= AppChange.NpcDoc;
        Commit(change, nameof(SetPanelMode), panelChanged: panelChanged);
    }

    /// <summary>假人切片：显隐 / 性别 / 穿戴记录 / 发型 / 槽位（命令全部走一次提交）。</summary>

    public void SetMannequinVisible(bool visible)
    {
        lock (_gate)
        {
            if (_manVisible == visible) return;
            _manVisible = visible;
        }
        Commit(AppChange.Man, nameof(SetMannequinVisible), manChanged: true);
    }

    public void ToggleMannequin()
    {
        lock (_gate)
        {
            _manVisible = !_manVisible;
        }
        Commit(AppChange.Man, nameof(ToggleMannequin), manChanged: true);
    }

    /// <summary>换性别：只切到那个性别自己那套记录（另一套原样留着），不抄槽位、不动 Workspace 选中。</summary>
    public void SetMannequinGender(string? gender)
    {
        if (gender is not ("M" or "F")) return;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            if (string.Equals(set.Gender, gender, StringComparison.Ordinal)) return;
            set.Gender = gender;
        }
        Commit(AppChange.Man, nameof(SetMannequinGender), manChanged: true);
    }

    /// <summary>
    /// 把一件装备穿到对应槽位：先切到那一行的性别那套记录（互不共用），再落对应槽位；
    /// 隐藏状态下不自动显示假人。左栏样式列表 / 批量 / NPC 列表的装备行都走这一个入口。
    /// </summary>
    public void Wear(StyleRow? row)
    {
        if (WearNoCommit(row)) Commit(AppChange.Man | AppChange.StyleDoc, nameof(Wear), manChanged: true);
    }

    /// <summary>穿装备但不提交（批量高亮装备用：Man/StyleDoc 与 Batch 同一次提交）。</summary>
    internal bool WearNoCommit(StyleRow? row)
    {
        if (row == null || row.Gender is not ("M" or "F")) return false;
        if (Array.IndexOf(MannequinState.Categories, row.Category) < 0) return false;
        StyleRow? picked;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            set.Gender = row.Gender;
            picked = FindStyle(row.Category, row.Style, row.Gender);
            if (picked != null) set.ByGender[set.Gender ?? "F"].Slots[row.Category] = picked.Style;
        }
        if (picked != null) using (_workspace.Silence()) _workspace.Select(picked);
        return true;
    }

    /// <summary>改当前性别那套的一个槽位（空 = 不穿）。样式按当前性别查。</summary>
    public void SetMannequinSlot(string category, string? styleName)
    {
        if (Array.IndexOf(MannequinState.Categories, category) < 0) return;
        StyleRow? picked = null;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            var gender = set.Gender;
            if (gender == null) return;
            if (!string.IsNullOrWhiteSpace(styleName))
            {
                picked = FindStyle(category, styleName, gender);
                if (picked == null) return;
            }
            set.ByGender[gender].Slots[category] = picked?.Style;
        }
        if (picked != null) using (_workspace.Silence()) _workspace.Select(picked);
        Commit(AppChange.Man | AppChange.StyleDoc, nameof(SetMannequinSlot), manChanged: true);
    }

    /// <summary>改当前性别那套的发型。</summary>
    public void SetMannequinHair(string? hair)
    {
        var value = string.IsNullOrWhiteSpace(hair) ? null : hair.Trim();
        lock (_gate)
        {
            var outfit = CurrentOutfitLocked();
            if (string.Equals(outfit.Hair, value, StringComparison.Ordinal)) return;
            outfit.Hair = value;
        }
        Commit(AppChange.Man, nameof(SetMannequinHair), manChanged: true);
    }

    /// <summary>清空当前性别那套的所有装备（重置装备）——另一性别那套不动。</summary>
    public void ResetMannequinSlots()
    {
        lock (_gate)
        {
            var outfit = CurrentOutfitLocked();
            var changed = false;
            foreach (var category in MannequinState.Categories)
            {
                if (outfit.Slots[category] == null) continue;
                outfit.Slots[category] = null;
                changed = true;
            }
            if (!changed) return;
        }
        Commit(AppChange.Man, nameof(ResetMannequinSlots), manChanged: true);
    }

    /// <summary>
    /// 整套穿上：先切到 NPC 本人性别那套，再一次设多个槽 + 发型；不改左侧「当前装备」。
    /// </summary>
    public bool ApplyCostume(NpcEntry? npc, NpcCostume costume)
    {
        var npcGender = MannequinState.GenderCode(npc?.Gender);
        var changed = false;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            if (npcGender != null && !string.Equals(set.Gender, npcGender, StringComparison.Ordinal))
            {
                set.Gender = npcGender;
                changed = true;
            }
            var gender = set.Gender;
            if (gender == null) return false;
            var resolved = NpcCostumeMap.Resolve(_workspace.WorkingRows, gender, costume);
            var outfit = set.ByGender[gender];
            foreach (var category in MannequinState.Categories)
            {
                var name = resolved.TryGetValue(category, out var value) ? value : null;
                if (string.Equals(outfit.Slots[category], name, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = name;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(npc?.Hair) && !string.Equals(outfit.Hair, npc!.Hair, StringComparison.Ordinal))
            {
                outfit.Hair = npc.Hair;
                changed = true;
            }
        }
        if (changed) Commit(AppChange.Man, nameof(ApplyCostume), manChanged: true);
        return changed;
    }

    /// <summary>
    /// NPC 编辑的假人同步：把性别、发型与七槽直接设成 NPC 预览 那一份（槽值 null = 不穿；hair null/空 = 无发型），
    /// 不碰 Workspace.Selected、也不碰模拟那份。性别未知（null）→ 预览性别 null、两套槽与发型清空。
    /// </summary>
    public bool ApplyNpcPreset(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        var changed = ApplyNpcPresetNoCommit(gender, hair, slots);
        if (changed) Commit(AppChange.Man, nameof(ApplyNpcPreset), manChanged: true);
        return changed;
    }

    /// <summary>同上但不提交（NpcDoc 的 SyncMannequin 用：改动记到 pending，由 NpcDoc 一次提交带上 Man）。</summary>
    internal bool ApplyNpcPresetNoCommit(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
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
            foreach (var category in MannequinState.Categories)
            {
                string? next = null;
                if (Array.IndexOf(MannequinState.NpcPresetCategories, category) >= 0 && g != null &&
                    slots.TryGetValue(category, out var name) && !string.IsNullOrWhiteSpace(name))
                {
                    var row = _workspace.RowOf(name!, g);
                    if (row != null && string.Equals(row.Category, category, StringComparison.Ordinal)) next = name;
                }
                if (string.Equals(outfit.Slots[category], next, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = next;
                changed = true;
            }
            var hairNext = g == null || string.IsNullOrWhiteSpace(hair) ? null : hair!.Trim();
            if (!string.Equals(outfit.Hair, hairNext, StringComparison.Ordinal))
            {
                outfit.Hair = hairNext;
                changed = true;
            }
            if (g == null)
            {
                foreach (var (key, other) in _npcPreview.ByGender)
                {
                    if (key == "F") continue;
                    foreach (var category in MannequinState.Categories)
                    {
                        if (other.Slots[category] == null) continue;
                        other.Slots[category] = null;
                        changed = true;
                    }
                    if (other.Hair != null) { other.Hair = null; changed = true; }
                }
            }
        }
        return changed;
    }

    /// <summary>清空 NPC 预览那份（两性别的七槽 + 发型），性别保留。</summary>
    public void ClearNpcPreview()
    {
        if (ClearNpcPreviewNoCommit()) Commit(AppChange.Man, nameof(ClearNpcPreview), manChanged: true);
    }

    internal bool ClearNpcPreviewNoCommit()
    {
        lock (_gate)
        {
            var changed = false;
            foreach (var outfit in _npcPreview.ByGender.Values)
            {
                foreach (var category in MannequinState.Categories)
                {
                    if (outfit.Slots[category] == null) continue;
                    outfit.Slots[category] = null;
                    changed = true;
                }
                if (outfit.Hair != null) { outfit.Hair = null; changed = true; }
            }
            return changed;
        }
    }

    // ── StyleDoc 切片命令：静默调 WorkspaceState 做实际改动，改完由 AppState 一次提交 ──

    /// <summary>点样式列表装备行（不含打开编辑页）：选中行 + 假人穿上，一次提交。</summary>
    public void SelectStyleRow(StyleRow row)
    {
        using (_workspace.Silence()) _workspace.Select(row);
        WearRowNoCommit(row);
        Commit(AppChange.StyleDoc | AppChange.Man, nameof(SelectStyleRow), manChanged: true);
    }

    /// <summary>点样式列表装备行并打开中栏装备修改页：选中 + 穿假人 + 焦点一次提交。</summary>
    public void OpenStyleRow(StyleRow row)
    {
        using (_workspace.Silence()) _workspace.Select(row);
        WearRowNoCommit(row);
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = null;
            _center = CenterPage.StyleEditor;
        }
        Commit(AppChange.StyleDoc | AppChange.Man | AppChange.Focus, nameof(OpenStyleRow), manChanged: true);
    }

    private void WearRowNoCommit(StyleRow row)
    {
        if (row.Gender is not ("M" or "F")) return;
        if (Array.IndexOf(MannequinState.Categories, row.Category) < 0) return;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            set.Gender = row.Gender;
            set.ByGender[row.Gender].Slots[row.Category] = row.Style;
        }
    }

    public void ClearStyleSelection()
    {
        using (_workspace.Silence()) _workspace.Select(null);
        Commit(AppChange.StyleDoc, nameof(ClearStyleSelection));
    }

    public void SelectStylePart(string part)
    {
        using (_workspace.Silence()) _workspace.SelectPart(part);
        Commit(AppChange.StyleDoc, nameof(SelectStylePart));
    }

    public void ToggleStyleOriginal()
    {
        using (_workspace.Silence()) _workspace.ToggleOriginal();
        Commit(AppChange.StyleDoc, nameof(ToggleStyleOriginal));
    }

    public void UndoStyleDraft()
    {
        using (_workspace.Silence()) _workspace.UndoDraft();
        Commit(AppChange.StyleDoc, nameof(UndoStyleDraft));
    }

    public void RedoStyleDraft()
    {
        using (_workspace.Silence()) _workspace.RedoDraft();
        Commit(AppChange.StyleDoc, nameof(RedoStyleDraft));
    }

    public void CommitStyleDraft()
    {
        using (_workspace.Silence()) _workspace.CommitDraft();
        Commit(AppChange.StyleDoc, nameof(CommitStyleDraft));
    }

    public void CancelStyleDraft()
    {
        using (_workspace.Silence()) _workspace.CancelDraft();
        Commit(AppChange.StyleDoc, nameof(CancelStyleDraft));
    }

    public void ResetStyleSelected()
    {
        using (_workspace.Silence()) _workspace.ResetSelected();
        Commit(AppChange.StyleDoc, nameof(ResetStyleSelected));
    }

    public void ResetStyleRows(IEnumerable<StyleRow> rows)
    {
        using (_workspace.Silence()) _workspace.ResetRows(rows);
        Commit(AppChange.StyleDoc, nameof(ResetStyleRows));
    }

    /// <summary>全部样式复原到原件（批量页「复原」/ 修改管理「全部还原」）：静默改 Workspace → 一次 StyleDoc 提交。</summary>
    public void ResetStyleAll()
    {
        using (_workspace.Silence()) _workspace.ResetAll();
        Commit(AppChange.StyleDoc, nameof(ResetStyleAll));
    }

    public bool SetStyleSlot(string part, int slot, string? value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetSlot(part, slot, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleSlot));
        return changed;
    }

    public bool SetStyleMask(bool sub, ulong value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetMask(sub, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleMask));
        return changed;
    }

    public void SetStyleMaskBits(IEnumerable<int> gids, bool on, bool sub)
    {
        using (_workspace.Silence()) _workspace.SetMaskBits(gids, on, sub);
        Commit(AppChange.StyleDoc, nameof(SetStyleMaskBits));
    }

    public void ToggleStyleMaskBit(int gid, bool on, bool sub)
    {
        using (_workspace.Silence()) _workspace.ToggleMaskBit(gid, on, sub);
        Commit(AppChange.StyleDoc, nameof(ToggleStyleMaskBit));
    }

    public void ResetStyleMask(bool sub)
    {
        using (_workspace.Silence()) _workspace.ResetMask(sub);
        Commit(AppChange.StyleDoc, nameof(ResetStyleMask));
    }

    public void UnhideStylePart()
    {
        using (_workspace.Silence()) _workspace.UnhidePart();
        Commit(AppChange.StyleDoc, nameof(UnhideStylePart));
    }

    public void HideStylePart()
    {
        using (_workspace.Silence()) _workspace.HideWholePart();
        Commit(AppChange.StyleDoc, nameof(HideStylePart));
    }

    public bool SetStyleExtra(string key, string? value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtra(key, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtra));
        return changed;
    }

    public bool SetStyleExtraMask(string key, ulong value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraMask(key, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraMask));
        return changed;
    }

    public bool SetStyleExtraEnum(string key, int value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraEnum(key, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraEnum));
        return changed;
    }

    public bool SetStyleExtraBitHidden(ExtraField field, int gid, bool hidden)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraBitHidden(field, gid, hidden);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraBitHidden));
        return changed;
    }

    public bool SetStyleExtraMaskBits(ExtraField field, IEnumerable<int> gids, bool hidden)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraMaskBits(field, gids, hidden);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraMaskBits));
        return changed;
    }

    public bool ResetStyleExtra(string key)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.ResetExtra(key);
        if (changed) Commit(AppChange.StyleDoc, nameof(ResetStyleExtra));
        return changed;
    }

    private OutfitSet ActiveOutfitLocked() => _panelMode == CharacterPanelMode.NpcEdit ? _npcPreview : _sim;

    private Outfit CurrentOutfitLocked()
    {
        var set = ActiveOutfitLocked();
        return set.ByGender[set.Gender ?? "F"];
    }

    private StyleRow? FindStyle(string category, string styleName, string gender) =>
        _workspace.RowOf(styleName, gender) is { } row &&
        string.Equals(row.Category, category, StringComparison.Ordinal)
            ? row
            : null;

    private void Commit(AppChange change, string intent, bool leftChanged = false,
        bool panelChanged = false, bool manChanged = false)
    {
        if (_disposed) return;
        // NpcDoc 同步过假人：同一次提交带上 Man 并通知假人视图
        if ((change & AppChange.NpcDoc) != 0 && _pendingNpcManChanged)
        {
            change |= AppChange.Man;
            manChanged = true;
            _pendingNpcManChanged = false;
        }
        // NpcDoc 内同步过体型：同一次提交带上 Body 并通知体型视图
        if ((change & (AppChange.NpcDoc | AppChange.Body)) != 0 && _pendingBodyChanged)
        {
            change |= AppChange.Body;
            _pendingBodyChanged = false;
        }
        // 批量页开着时假人性别变了：批量切片跟着搬源组件与勾选，同一次提交带上 Batch
        if ((change & AppChange.Man) != 0 && (change & AppChange.Batch) == 0 &&
            BatchReady && BatchActive && OnBatchMannequinChangedNoPublish())
            change |= AppChange.Batch;
        lock (_gate)
        {
            if ((change & AppChange.Nav) != 0) _navVersion++;
            if ((change & AppChange.Focus) != 0) _focusVersion++;
            if ((change & AppChange.Panel) != 0) _panelVersion++;
            if ((change & AppChange.Man) != 0) _manVersion++;
            if ((change & AppChange.StyleDoc) != 0) _styleVersion++;
            if ((change & AppChange.NpcDoc) != 0) _npcVersion++;
            if ((change & AppChange.MeshDoc) != 0) _meshVersion++;
            if ((change & AppChange.Body) != 0) _bodyVersion++;
            if ((change & AppChange.Batch) != 0) _batchVersion++;
        }
        // 薄视图事件（旧消费方）与 AppState.Changed 都在最终状态就位后发；每个订阅方只收自己订的那一路
        if (leftChanged) LeftView?.NotifyChanged();
        if (panelChanged) PanelView?.NotifyChanged();
        if (manChanged || panelChanged) MannequinView?.NotifyChanged();
        if ((change & AppChange.NpcDoc) != 0) NpcPresetView?.NotifyChanged();
        if ((change & AppChange.MeshDoc) != 0) MeshView?.NotifyChanged();
        if ((change & AppChange.Body) != 0) BodyView?.NotifyChanged();

        var s = Snapshot;
        AppPaths.Log($"[ctx] {intent} ActiveEdit={s.ActiveEdit} Center={s.Center} Left={s.LeftList} " +
                     $"Panel={s.PanelMode} Row={s.StyleRow?.Style ?? "-"} " +
                     $"Mesh={s.MeshTarget?.Mesh ?? "-"} Part={s.Part ?? "-"} Batch={(s.BatchActive ? 1 : 0)}");
        Changed?.Invoke(change);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeNpcDoc();
        DisposeMeshDoc();
        DisposeBatch();
        NpcPresetView = null;
        MeshView = null;
        BodyView = null;
        Changed = null;
    }
}
