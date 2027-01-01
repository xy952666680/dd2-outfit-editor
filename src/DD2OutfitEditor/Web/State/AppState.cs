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
    /// <summary>界面态切片：三张列表查询 / 角色面板页签 / 字段面板筛选。</summary>
    Ui = 512,
    All = Nav | Focus | Panel | Man | StyleDoc | NpcDoc | MeshDoc | Body | Batch | Ui,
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
    IReadOnlyDictionary<string, string?> Slots,
    bool GearHidden);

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
    /// <summary>进动作页之前那个模式（模拟 / NPC编辑）；「动作」按钮再点一次退出时回到它。</summary>
    private CharacterPanelMode _panelBeforeAction = CharacterPanelMode.Simulate;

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
        /// <summary>隐藏外观（3D 预览开关）：激活那份为 true 时七槽装备不画，头身发照常；纯视图、不写盘。</summary>
        public bool HideGear;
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
        NewAssetState? assets, SceneAssembler? assembler, MeshLookup? lookup, Localizer? localizer = null,
        BodyPresetStore? bodyPresets = null)
    {
        _workspace = workspace;
        _bodyPresets = bodyPresets;
        InitBodyState();
        if (host != null && store != null)
        {
            _npcHost = host;
            _npcStore = store;
            LoadApplied();
            _npcHost.DataChanged += OnTableLoaded;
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
            new Dictionary<string, string?>(outfit.Slots, StringComparer.Ordinal), set.HideGear);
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

    private OutfitSet ActiveOutfitLocked() => _panelMode == CharacterPanelMode.NpcEdit ? _npcPreview : _sim;

    /// <summary>
    /// 状态机唯一的「假人性别跟谁」规则：只看当前编辑目标（批量 = 穿着的那一行、网格修改 = 绑定的网格、
    /// 样式编辑 = 打开 / 选中的样式行；NPC 预览那份的性别是整套预设一起写的文档值，不在这里推导）。
    /// 返回 `M` / `F`，没有目标或目标无性别 → null（不切）。
    /// </summary>
    private string? TargetGenderNoLock()
    {
        switch (ActiveEditNoLock())
        {
            case EditLayer.Batch:
                return GenderOfRow(_workspace.Selected);
            case EditLayer.MeshEdit when _mesh is { } target:
                if (target.Gender is "M" or "F") return target.Gender;
                var fromMesh = MeshCatalog.SplitName(target.Mesh).Gender;
                return fromMesh is "M" or "F" ? fromMesh : null;
            case EditLayer.StyleEdit:
                var row = _panelMode == CharacterPanelMode.NpcEdit ? _npcEquip : null;
                return GenderOfRow(row ?? _workspace.Selected);
            default:
                return null;
        }
    }

    private static string? GenderOfRow(StyleRow? row) => row is { Gender: "M" or "F" } ? row.Gender : null;

    /// <summary>把激活那份穿戴记录（模拟 / NPC预览）的性别跟到当前编辑目标；返回是否真的变了。</summary>
    private bool ApplyTargetGenderNoLock()
    {
        var gender = TargetGenderNoLock();
        return gender != null && SetOutfitGenderNoCommit(ActiveOutfitLocked(), gender);
    }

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
        // 假人性别由状态机统一控制：当前编辑目标带性别 → 激活那份穿戴记录切到那一性别（各命令不自己设）
        lock (_gate)
        {
            if (ApplyTargetGenderNoLock())
            {
                change |= AppChange.Man;
                manChanged = true;
            }
            // 角色面板页签规范化：离开 NPC编辑 面板时停在克隆页 → 自动落回装备页（克隆只属于 NPC编辑）
            if (_panelMode != CharacterPanelMode.NpcEdit && _mannequinTab == "clone")
            {
                _mannequinTab = "gear";
                change |= AppChange.Ui;
            }
        }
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
