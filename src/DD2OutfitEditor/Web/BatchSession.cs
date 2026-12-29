using System.Globalization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

public enum BatchFocus { Source, Target, Item }

public sealed record BatchComponentOption(BatchComponent Component, int Hits, string Role = "")
{
    public uint Id => Component.Id;
    public string? Name => Component.Name;
    /// <summary>下拉里的一行：名字 · 命中数 · 用法（主 / 子 / 主+子）。</summary>
    public string Label => (Name ?? ("#" + Id.ToString(CultureInfo.InvariantCulture))) + " · " + Hits +
                           (Role.Length == 0 ? "" : " · " + Role);
}

public sealed class BatchGroup
{
    public int Gid { get; init; }
    public string Name { get; init; } = "";
    public int MeshCount { get; init; }
    public bool On { get; set; }
}

public sealed class BatchItem
{
    public StyleRow Row { get; init; } = null!;
    public string Part { get; init; } = "";
    public IReadOnlyList<BatchRef> Refs { get; init; } = Array.Empty<BatchRef>();
    public bool On { get; set; }
    public string Key => Row.Style + "|" + Row.Gender + "|" + Part;
    public string ItemName => Row.Item;
    public bool HasName => !string.IsNullOrEmpty(Row.Item);
    public uint MatOrigId { get; init; }
    public string? MatOrigName { get; init; }
    public uint MatId { get; set; }
    public bool MatTouched { get; set; }
    public List<BatchGroup>? Groups { get; set; }
    public bool GroupsLoading { get; set; }
    public int GroupLoadVersion { get; set; }
    public bool MaskDirty { get; set; }
    public ulong Mask { get; set; }
}

/// <summary>
/// 批量替换的界面会话。Active 期间只操作工作区行；扫描本身包含锁定样式，
/// 但左侧清单、计划与落点都显式跳过 Workspace.IsLocked 的行。
/// </summary>
public sealed partial class BatchSession
{
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly MeshLookup _lookup;
    private readonly Localizer _localizer;
    private readonly MannequinState _mannequin;
    private readonly EditorContext _context;
    private readonly LeftSwitchCoordinator _leftSwitch;

    private BatchScan _scan = BatchScan.Empty;
    private List<BatchComponentOption> _sourceComponents = [];
    private List<BatchComponentOption> _targetComponents = [];
    private List<BatchMaterial> _targetMaterials = [];
    private List<BatchItem> _items = [];
    private BatchComponent? _sourceComponent;
    private BatchComponent? _targetComponent;
    /// <summary>上一次假人的性别：换性别才搬源组件与勾选，别的变化只重算。</summary>
    private string _lastGender = "";

    public BatchSession(AppHost host, WorkspaceState workspace, MeshLookup lookup, Localizer localizer,
        MannequinState mannequin, EditorContext context, LeftSwitchCoordinator leftSwitch)
    {
        _host = host;
        _workspace = workspace;
        _lookup = lookup;
        _localizer = localizer;
        _mannequin = mannequin;
        _context = context;
        _leftSwitch = leftSwitch;
        // 假人换性别 = 源栏的性别锁换值：源组件与勾选按 twin 搬过去（编辑页由 ListState 的 FilterScope 做同一件事）
        _lastGender = mannequin.Gender ?? "";
        _mannequin.Changed += OnMannequinChanged;
        // 数据定稿（启动完成 / 重建数据库 / 换游戏目录）：行集变了，批量页开着就得跟着重建
        _host.StylesChanged += OnStylesChanged;
    }

    /// <summary>
    /// 假人性别变了：源组件换成「同一条裤子腿」的另一性别版本（同名样式的 twin 指向的网格），
    /// 勾选按 twin 跟着换，多出来的候选照常列出、没有对应件的就不出现。
    /// 不走 <see cref="NormalizeSelection"/>——它会因为新性别下候选集不含旧组件而把选择清掉。
    /// </summary>
    private void OnMannequinChanged()
    {
        if (!Active) return;

        var gender = _mannequin.Gender ?? "";
        // 性别没变就别重算：`BuildItemsFromSource` 会重建 BatchItem，勾选（On）跟着被清空——
        // 假人每次高亮/预览也会发 Changed，重算一次就把用户刚勾的框擦掉。
        if (string.Equals(gender, _lastGender, StringComparison.Ordinal)) return;
        if (string.IsNullOrEmpty(gender))
        {
            _lastGender = gender;
            _sourceComponents = BuildSourceOptions();
            BuildItemsFromSource();
            RebuildTargetComponents(forceDefault: false);
            Changed?.Invoke();
            return;
        }

        var keep = RemapSelection(gender);
        _lastGender = gender;

        _sourceComponents = BuildSourceOptions();
        BuildItemsFromSource();
        foreach (var item in _items) item.On = keep.Contains(item.Key);

        RebuildTargetComponents(forceDefault: false);
        Changed?.Invoke();
    }

    /// <summary>
    /// 换性别时把源组件与勾选搬到对应件上，返回「勾选在新性别下的键」。
    /// 找对应件与编辑页同一条规则：<see cref="WorkspaceState.RowOf"/>（样式名 + 目标性别），
    /// 查不到就不出现；组件按命中最多的网格换过去，所以对面多出来的样式也会列出来。
    /// </summary>
    private HashSet<string> RemapSelection(string gender)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        if (_sourceComponent == null) return keep;

        var mirrored = new List<BatchRef>();
        foreach (var reference in _sourceComponent.Refs)
        {
            if (_workspace.RowOf(reference.Style, gender) == null) continue;   // 没有对应件 → 不出现

            var twin = _scan.Refs.FirstOrDefault(candidate =>
                candidate.Style == reference.Style &&
                candidate.Gender == gender &&
                candidate.Part == reference.Part);
            if (twin == null) continue;

            mirrored.Add(twin);
            if (_items.Any(item => item.Key == reference.Style + "|" + reference.Gender + "|" + reference.Part && item.On))
                keep.Add(twin.Style + "|" + twin.Gender + "|" + twin.Part);
        }

        // 组件跟着换：镜像后引用最多的那个网格（按 id 归并 —— 主/子两种用法算同一个网格）
        var best = mirrored
            .GroupBy(reference => reference.Id)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault();
        if (best == null) return keep;

        if (_sourceComponent.Id != best.Key)
        {
            var refs = _scan.RefsOfId(best.Key);   // 并集：换到主件格还是子件格由行自己的槽位决定
            if (refs == null) return keep;
            var kind = refs.Any(reference => reference.Slot == 0) ? BatchKind.Mesh : BatchKind.SubMesh;
            _sourceComponent = new BatchComponent(best.Key, kind, NameOfId(best.Key), refs);
            SrcId = _sourceComponent.Id;
        }

        return keep;
    }

    public event Action? Changed;

    public bool Active { get; private set; }
    public string Part { get; private set; } = "";
    /// <summary>用户显式选了「全部部位」：别自动收窄。</summary>
    private bool _allParts;
    public string? Category { get; private set; }
    public string SrcGender { get; private set; } = "";
    /// <summary>「样式」筛：Tops / Pants / …，空 = 全部。</summary>
    public string? SrcCategory { get; private set; }
    public string DstGender { get; private set; } = "";

    /* 目标组件那三个筛选框显示「已选目标件自己的」分类 / 部位 / 性别：
       跨装备锁定 —— 选的是哪件装备就锁到哪件的值，不跟着左栏的源筛选走。 */
    /// <summary>当前三筛（分类 / 部位 / 性别），UI 组件与扫描共用同一形状。</summary>
    public StyleFilterState Filter => new(SrcCategory ?? "", Part, SrcGender);

    /// <summary>原组件那栏的筛选条：值 + 锁 + 候选，全由 Core 的 FilterScope 算（假人不再锁性别）。</summary>
    public FilterScope SourceScope =>
        FilterScope.ForBatchSource(SrcCategory, Part, SrcGender, Categories, Parts);

    /// <summary>「跨装备锁定」开关：批量目标栏锁不锁就由它决定（与字段面板同一个开关，不另造一套锁）。</summary>
    public bool CrossEquipLock => _host.Settings.CrossEquipLock;

    /// <summary>目标栏的三个筛选值（用户意图）；只有解锁时才用得上，锁定时显示的是目标件自己的值。</summary>
    public string? DstCategory { get; private set; }
    public string DstPart { get; private set; } = "";

    /// <summary>目标那栏的筛选条：锁定时只读镜像（目标件自己的分类/部位/性别），解锁时可改、可跨装备挑。</summary>
    public FilterScope TargetScope => CrossEquipLock
        ? FilterScope.ForBatchTarget(DstCategoryShown, DstPartShown, DstGenderShown, crossEquipLock: true, Categories, Parts)
        : FilterScope.ForBatchTarget(DstCategory, DstPart, DstGender, crossEquipLock: false, Categories,
            PartsOfCategory(DstCategory));

    /// <summary>目标栏的单字段意图（锁定态是只读镜像，这里直接不认）。</summary>
    public void ApplyTargetFilterField(FilterField field, string? value)
    {
        if (!Active || CrossEquipLock) return;

        switch (field)
        {
            case FilterField.Category:
                DstCategory = string.IsNullOrEmpty(value) ? null : value;
                DstPart = "";
                break;
            case FilterField.Part:
                DstPart = value ?? "";
                break;
            case FilterField.Gender:
                DstGender = NormalizeGenderOption(value);
                break;
            default:
                return;
        }

        // 部位必须属于所选分类（和源栏同一条规则，只是这里的分类是目标栏自己的）
        if (DstPart.Length > 0 && !PartsOfCategory(DstCategory).Contains(DstPart, StringComparer.Ordinal))
        {
            DstPart = "";
        }

        RebuildTargetComponents(forceDefault: true);
        ResetTargetDependentState();
        SetHighlight(BatchFocus.Target);
        OpenIndex = -1;
        ClearStatus();
        Changed?.Invoke();
    }

    /// <summary>跨装备锁定开关变了：锁上清掉自由值；解锁把目标筛选落到当前目标件上（免得框里是空的）。</summary>
    public void OnCrossEquipLockChanged()
    {
        if (!Active) return;

        if (CrossEquipLock)
        {
            DstCategory = null;
            DstPart = "";
        }
        else if (_targetComponent?.Refs.FirstOrDefault() is { } reference)
        {
            DstCategory = _scan.CategoryOf(reference);
            DstPart = reference.Part;
            DstGender = reference.Gender;
        }

        RebuildTargetComponents(forceDefault: false);
        Changed?.Invoke();
    }

    /// <summary>某个分类下出现过的部位（顺序固定）；分类为空 = 全部。</summary>
    public IReadOnlyList<string> PartsOfCategory(string? category)
    {
        var present = PartsFor(category);
        return PartOrder.Where(present.Contains).ToArray();
    }

    private BatchRef? DstFirstRef => _targetComponent?.Refs.FirstOrDefault();
    public string DstPartShown => DstFirstRef?.Part ?? Part;
    public string? DstCategoryShown => DstFirstRef is { } first ? (_scan.CategoryOf(first) ?? SrcCategory) : SrcCategory;
    public string DstGenderShown =>
        !string.IsNullOrEmpty(DstFirstRef?.Gender) ? DstFirstRef!.Gender : DstGender;
    public uint? SrcId { get; private set; }
    public uint? DstId { get; private set; }
    public int OpenIndex { get; private set; } = -1;
    public BatchFocus Focus { get; private set; } = BatchFocus.Source;
    /// <summary>原组件候选下拉是否展开（两个面板共用一个状态）。</summary>
    public bool SrcCandsOpen { get; private set; }
    /// <summary>目标组件候选下拉是否展开。</summary>
    public bool DstCandsOpen { get; private set; }
    public int FocusItem { get; private set; } = -1;
    /// <summary>左（原组件）列表高亮行，-1 = 无。</summary>
    public int SrcHl { get; private set; } = -1;
    /// <summary>右（目标组件）列表高亮行，-1 = 无。</summary>
    public int DstHl { get; private set; } = -1;
    public string StatusKey { get; private set; } = "";
    public int StatusStyleCount { get; private set; }
    public int StatusRefCount { get; private set; }

    public BatchComponent? SourceComponent => _sourceComponent;
    public BatchComponent? TargetComponent => _targetComponent;
    // 三个列表都从同一条补建路走：面板渲染顺序不定，谁先被读到谁触发重建（幂等，戳没变就直接返回）
    public IReadOnlyList<BatchComponentOption> SourceComponents { get { EnsureFreshItems(); return _sourceComponents; } }
    public IReadOnlyList<BatchComponentOption> TargetComponents { get { EnsureFreshItems(); return _targetComponents; } }
    public IReadOnlyList<BatchMaterial> TargetMaterials { get { EnsureFreshItems(); return _targetMaterials; } }
    public IReadOnlyList<BatchItem> Items
    {
        get
        {
            // 行集可能在页面开着的时候被换掉（重建数据库 / 换目录 / 勾 MOD）。这里补建，
            // 用户不必「退出去再进来」。
            EnsureFreshItems();
            return _items;
        }
    }

    public string PartLabel
    {
        get
        {
            if (string.IsNullOrEmpty(Part)) return _localizer.T("batch.allParts");
            var text = _localizer.T("batch.partFixed", PartName(Part));
            if (Part == "one" && !string.IsNullOrEmpty(Category))
                text += " · " + CategoryName(Category!);
            return text;
        }
    }

    // 会话进度：离开批量不清数据，回到批量接着上次的源/目标/勾选。
    // 只有当底层行集变了（换了 MOD / 重新加载）才重建——用行数+首尾样式做戳。
    private bool _hasSession;
    private string _sessionStamp = "";

    private static string StampOf(IReadOnlyList<StyleRow> rows) =>
        rows.Count == 0
            ? "0"
            : rows.Count.ToString(CultureInfo.InvariantCulture) + "|" + rows[0].Style + "|" + rows[^1].Style;

    /// <summary>
    /// 能不能进批量：**数据定稿了**才许进。载入中 / 重建库 / 换目录时行集是空的，
    /// 那时进去会建出一个「0 行」的会话（还会把 0 行当成基线记下来），
    /// 表现就是「列表空的，退出来再进才行」。判据只在这一处。
    /// </summary>
    public bool CanEnter => _host.Phase == AppHost.LoadPhase.Ready && _workspace.WorkingRows.Count > 0;

    public bool Enter()
    {
        if (Active) return true;

        // 数据还没定稿就别建会话：宁可让按钮灰着（组件绑 CanEnter），也不要留一个空会话
        if (!CanEnter) return false;

        // 批量替换是 MME 模式里的独立功能：不看当前选中装备，也不借用它的部位/性别。
        var rows = _workspace.WorkingRows;
        var stamp = StampOf(rows);

        Active = true;

        // 同一份数据、上次没做完 → 直接恢复进度，不重扫不重建
        if (_hasSession && stamp == _sessionStamp)
        {
            _context.SetBatchActive(true);   // 批量页盖住中栏
            // 快照里带的「预览件」未必还是当前选中的源：没选源就别让它挂在假人身上
            // （以前会穿着上一次/编辑页的那件，面板却是空的）
            ClearStatus();
            SetHighlight(BatchFocus.Source);
            OpenIndex = -1;
            Changed?.Invoke();
            return true;
        }

        // 首次进入：全部部位 + 空源，用户自己在批量面板里选源
        Part = "";
        _allParts = true;
        Category = null;
        ClearStatus();
        SrcGender = "";
        DstGender = "";
        DstCategory = null;
        DstPart = "";

        _scan = BatchReplace.Scan(rows, _host.Meshes);

        _sessionStamp = stamp;
        _hasSession = true;

        SrcId = null;
        NormalizeSelection();
        _context.SetBatchActive(true);
        AlignTargetGenderToSource();
        RebuildTargetComponents(forceDefault: true);
        BuildItemsFromSource();
        SetHighlight(BatchFocus.Source);
        OpenIndex = -1;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// 数据定稿了：只在批量页开着时通知面板重渲染。真正的重建放在 <see cref="EnsureFreshItems"/>，
    /// 由 `Items` 的 getter 在 UI 线程上做——这个事件是在载入线程上发的，不能在这里改正在渲染的集合。
    /// </summary>
    private void OnStylesChanged()
    {
        if (Active) Changed?.Invoke();
    }

    /// <summary>
    /// 行集戳变了（重建数据库 / 换游戏目录 / 勾 MOD）就按当前筛选重扫重建成现在的样子：
    /// 源组件能留住就留、勾选清空（行集变了，旧勾选已经没有意义）、目标栏重算。
    /// 只在读 <see cref="Items"/> 时跑，所以永远在 UI 线程上。
    /// </summary>
    private void EnsureFreshItems()
    {
        if (!Active || !_hasSession) return;

        var rows = _workspace.WorkingRows;
        var stamp = StampOf(rows);
        if (string.Equals(stamp, _sessionStamp, StringComparison.Ordinal)) return;

        var keepSource = SrcId;
        _scan = BatchReplace.Scan(rows, _host.Meshes);
        _sessionStamp = stamp;
        RebuildSourceComponents(keepSource);
        BuildItemsFromSource();
        foreach (var item in _items) item.On = false;
        RebuildTargetComponents(forceDefault: keepSource == null);
        OpenIndex = -1;
        ClearStatus();
        AppPaths.Log($"batch: rows changed ({_items.Count} items), rebuilt in place");
    }

    public void Exit()
    {
        if (!Active) return;
        // 只退出界面，不清会话：源/目标/勾选/材质改动都留着，下次进来接着干
        Active = false;
        ClearStatus();
        OpenIndex = -1;
        SetHighlight(BatchFocus.Source);
        // 中栏按左栏当前列表换回对应页（网格 / 样式 / NPC 置空）
        _leftSwitch.RestoreCenterAfterBatch();
        Changed?.Invoke();
    }

    /// <summary>彻底丢掉批量会话（换数据源时调用）。</summary>
    public void Reset()
    {
        Active = false;
        _hasSession = false;
        _sessionStamp = "";
        _allParts = false;
        _items = [];
        _sourceComponents = [];
        _targetComponents = [];
        _targetMaterials = [];
        _sourceComponent = null;
        _targetComponent = null;
        SrcId = null;
        DstId = null;
        DstCategory = null;
        DstPart = "";
        OpenIndex = -1;
        // 假人穿什么是假人自己的状态（跨状态共享），退出批量不再丢快照
        Changed?.Invoke();
    }

    private static readonly string[] PartOrder = ["one", "am", "bd", "bt", "wb", "lg", "wl"];









    public bool Apply()
    {
        if (!Active) return false;
        var plan = CurrentPlan();
        if (!plan.HasChanges)
        {
            StatusKey = "batch.noChanges";
            StatusStyleCount = 0;
            StatusRefCount = 0;
            Changed?.Invoke();
            return false;
        }

        var styleCount = plan.StyleCount;
        var refCount = plan.RefCount;
        // 批量页读完计划后再看保存结果：落盘失败不能报「已应用」（StatusKey 据此区分）。
        var (written, saved) = _workspace.ApplyBatch(plan.Changes);

        _scan = BatchReplace.Scan(_workspace.WorkingRows, _host.Meshes);

        var sourceId = SrcId;
        RebuildSourceComponents(sourceId);
        RebuildTargetComponents(forceDefault: sourceId == null);
        BuildItemsFromSource();
        SetHighlight(BatchFocus.Target);
        OpenIndex = -1;
        StatusKey = written == 0 ? "batch.noChanges" : saved ? "batch.applied" : "batch.saveFailed";
        StatusStyleCount = styleCount;
        StatusRefCount = refCount;
        Changed?.Invoke();
        return written > 0;
    }



    private void RebuildSourceComponents(uint? preferredId)
    {
        _sourceComponents = BuildSourceOptions();
        var option = preferredId is { } id
            ? _sourceComponents.FirstOrDefault(item => item.Id == id)
            : null;
        option ??= _sourceComponents.FirstOrDefault();
        _sourceComponent = option?.Component;
        SrcId = option?.Id;
        // 还没定部位时，按当前源组件收窄，目标候选才不会被跨部位污染
        if (_allParts) Part = "";
        // 部位由 NormalizeSelection 统一处理（跟着选中的组件走）
    }

    /// <summary>从网格名尾部取性别：pants_001_wl_f → F。</summary>
    private static string? GenderFromName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (name.EndsWith("_f", StringComparison.Ordinal)) return "F";
        if (name.EndsWith("_m", StringComparison.Ordinal)) return "M";
        return null;
    }

    /// <summary>
    /// 统一规则（所有筛选框共用）：三筛 ↔ 已选组件必须一致。
    /// 1) 先按当前三筛取候选，选中的组件不在里面就退回第一个；
    /// 2) 再把三筛改写成这个组件本身的（样式 / 部位 / 性别），所以只要选了装备就不会停在「全部」。
    /// </summary>
    /// <summary>
    /// 筛选是用户意图：这里只判断「已选组件还在不在新候选集里」，不在就清空。
    /// 不自动挑第一个，也不拿组件反写筛选 —— 否则一进批量三个筛就被填满（默认应是空的）。
    /// 「组件决定部位/分类/性别」走 SelectSource → AdoptSelection，那是用户点选之后的事。
    /// </summary>
    private void NormalizeSelection()
    {
        _sourceComponents = BuildSourceOptions();

        var option = SrcId is { } id ? _sourceComponents.FirstOrDefault(item => item.Id == id) : null;
        _sourceComponent = option?.Component;
        SrcId = option?.Id;

        if (_sourceComponent != null) AdoptSelection();

        AlignTargetGenderToSource();
        RebuildTargetComponents(forceDefault: _sourceComponent != null);
        BuildItemsFromSource();
    }

    /// <summary>已选中的组件仍在候选集里：部位 / 分类 / 性别跟它走（只有用户点选过才会到这里）。</summary>
    private void AdoptSelection()
    {
        if (_sourceComponent == null || _sourceComponent.Refs.Count == 0) return;
        var refs = _sourceComponent.Refs;

        var part = refs.GroupBy(reference => reference.Part, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault();
        var gender = GenderFromName(_sourceComponent.Name)
                     ?? refs.GroupBy(reference => reference.Gender, StringComparer.Ordinal)
                         .OrderByDescending(group => group.Count())
                         .Select(group => group.Key)
                         .FirstOrDefault();
        var category = refs
            .Select(reference => _scan.CategoryOf(reference))
            .Where(value => !string.IsNullOrEmpty(value))
            .GroupBy(value => value!, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault();

        var changed = false;
        if (!string.IsNullOrEmpty(part) && !string.Equals(Part, part, StringComparison.Ordinal))
        {
            Part = part!;
            _allParts = false;
            changed = true;
        }
        if (!string.Equals(SrcCategory, category, StringComparison.Ordinal))
        {
            SrcCategory = category;
            changed = true;
        }
        if (!string.Equals(SrcGender, gender ?? "", StringComparison.Ordinal))
        {
            SrcGender = gender ?? "";
            changed = true;
        }

        if (changed) _sourceComponents = BuildSourceOptions();
    }

    /// <summary>
    /// 导入/删除资产后调用：重建源候选与目标候选，**保留用户已选的源/目标与勾选**。
    /// 导入的网格没有任何样式引用，只能靠 `_host.ImportedMeshes` 并进候选；
    /// 不重建的话批量面板要等到下次改筛选才看得见它。
    /// </summary>
    public void RefreshImports()
    {
        if (!Active) return;
        var keepSrc = SrcId;
        var keepDst = DstId;

        _sourceComponents = BuildSourceOptions();
        if (keepSrc is { } srcId)
        {
            var option = _sourceComponents.FirstOrDefault(item => item.Id == srcId);
            if (option != null) _sourceComponent = option.Component;
        }

        _targetComponents = BuildTargetOptions();
        if (keepDst is { } dstId)
        {
            var option = _targetComponents.FirstOrDefault(item => item.Id == dstId);
            _targetComponent = option?.Component;
            DstId = option?.Id;
        }

        KickTargetMask();
        Changed?.Invoke();
    }

    private void RebuildTargetComponents(bool forceDefault)
    {
        var previous = forceDefault ? null : DstId;
        _targetComponents = BuildTargetOptions();
        // 目标只能由用户点：没有 previous 就留空（以前这里会自动挑「候选里第一个不同的」，
        // 等于替用户决定了要换成什么，执行按钮当场可用）
        var option = previous is { } id
            ? _targetComponents.FirstOrDefault(item => item.Id == id)
            : null;
        _targetComponent = option?.Component;
        DstId = option?.Id;
        RebuildTargetMaterials();
    }

    /// <summary>源候选：生效值（含假人锁性别）直接取 FilterScope，不在这里重算一遍。</summary>
    private List<BatchComponentOption> BuildSourceOptions() => BuildOptions(SourceScope.Value);

    /// <summary>目标候选：锁定时跟源的分类/部位（只换性别），解锁时按目标栏自己挑的分类/部位（可跨装备）。</summary>
    private List<BatchComponentOption> BuildTargetOptions() => BuildOptions(CrossEquipLock
        ? new StyleFilterState(SrcCategory ?? "", Part, DstGender)
        : new StyleFilterState(DstCategory ?? "", DstPart, DstGender));

    private List<BatchComponentOption> BuildOptions(StyleFilterState filter)
    {
        // 传 _host.ImportedMeshes：新导入的网格还没有任何样式引用，靠它才会出现在源/目标栏里
        var components = _scan.Components(filter,
            id => _workspace.NameOf(id.ToString(CultureInfo.InvariantCulture)),
            _host.ImportedMeshes);
        return components
            .Select(component => new BatchComponentOption(
                component,
                _scan.HitsFor(component, filter.Part, filter.Gender, IsLockedRef),
                RoleOf(component)))
            .ToList();
    }

    /// <summary>
    /// 候选后面标用法：只在子件槽当过 → `子`；主/子都当过 → `主/子`（327 个网格是这样）；只当过主件 → 不标。
    /// 换哪一格不看这个标签（看这一行的槽位），它只帮人判断「选它会把子件换掉」。
    /// </summary>
    private string RoleOf(BatchComponent component)
    {
        var main = component.Refs.Any(reference => reference.Slot == 0);
        var sub = component.Refs.Any(reference => reference.Slot == 2);
        if (!sub) return "";
        var subText = _localizer.T("mask.subShort");
        return main ? _localizer.T("mask.mainShort") + "/" + subText : subText;
    }

    /// <summary>锁定样式既不能当源也不会被改，计数与清单同口径。</summary>
    private bool IsLockedRef(BatchRef reference) =>
        _workspace.IsLocked(reference.Style, reference.Gender);

    /// <summary>目标网格能用的材质表 = 真正含它材质名的 mdf2（按命中数），id 走资源名反查。</summary>
    private void RebuildTargetMaterials()
    {
        _targetMaterials = [];
        if (_targetComponent?.Name is not { } meshName) return;

        var info = MeshMaterials.Resolve(_host, meshName);
        if (info == null) return;

        foreach (var candidate in info.Candidates)
        {
            var id = MeshMaterials.ParseId(_workspace.IdOf(candidate.Mdf2));
            if (id == null) continue;                 // 资源里查不到这个名字就不给写，别编 id
            _targetMaterials.Add(new BatchMaterial(id.Value, candidate.Mdf2, candidate.Hit));
        }
    }

    private void ResetTargetDependentState()
    {
        var defaultMaterial = _targetMaterials.FirstOrDefault();
        foreach (var item in _items)
        {
            item.GroupLoadVersion++;
            item.Groups = null;
            item.GroupsLoading = false;
            item.MaskDirty = false;
            item.Mask = ReadMask(item);
            if (item.MatTouched) continue;
            item.MatId = defaultMaterial?.Id ?? item.MatOrigId;
        }
        KickTargetMask();
    }

    /// <summary>
    /// 目标掩码预铺：异步算，异常只记日志（渲染靠 Changed 刷新，失败也不能把界面打断）。
    /// </summary>
    private void KickTargetMask()
    {
        _ = Task.Run(async () =>
        {
            try { await ApplyTargetMaskAsync().ConfigureAwait(false); }
            catch (Exception e) { AppPaths.Log($"target mask prewarm failed: {e.Message}"); }
        });
    }

    private void BuildItemsFromSource()
    {
        var items = new List<BatchItem>();
        if (_sourceComponent != null)
        {
            // 性别吃生效值（`SourceScope.Value` 已经把假人性别算进去）：直接铺 refs 会把另一性别的
            // 引用也列出来，列表就和筛选框里的性别对不上。部位 / 分类不在这里判——组件已经把它们钉死了。
            var effectiveGender = SourceScope.Value.Gender;
            foreach (var group in _sourceComponent.Refs
                         .Where(reference => effectiveGender.Length == 0 ||
                                             string.Equals(reference.Gender, effectiveGender, StringComparison.Ordinal))
                         .GroupBy(reference => reference.Style + "|" + reference.Gender + "|" + reference.Part,
                             StringComparer.Ordinal))
            {
                var first = group.First();
                var row = _scan.RowOf(first);
                if (row == null || _workspace.IsLocked(row)) continue;
                if (!row.Parts.TryGetValue(first.Part, out var slots)) continue;

                var originalId = BatchScan.ToId(slots[1]);
                items.Add(new BatchItem
                {
                    Row = row,
                    Part = first.Part,
                    Refs = group.OrderBy(reference => reference.Slot).ToArray(),
                    // 默认全不勾：改哪些件由用户决定，别替他勾好（一进来就能点执行是老行为）
                    On = false,
                    MatOrigId = originalId,
                    MatOrigName = NameOfId(originalId),
                    MatId = originalId,
                    Groups = null,
                    Mask = ReadMask(row, first.Part),
                });
            }
        }

        // 按列表序号（[003] 这种）排，序号相同再按性别
        items.Sort((left, right) =>
        {
            var byNumber = left.Row.Number.CompareTo(right.Row.Number);
            if (byNumber != 0) return byNumber;
            var byGender = StringComparer.Ordinal.Compare(left.Row.Gender, right.Row.Gender);
            return byGender != 0 ? byGender : StringComparer.Ordinal.Compare(left.Part, right.Part);
        });
        _items = items;

        var defaultMaterial = _targetMaterials.FirstOrDefault();
        foreach (var item in _items)
        {
            item.MatId = defaultMaterial?.Id ?? item.MatOrigId;
            item.MatTouched = false;
        }
        KickTargetMask();   // 列表重建后掩码又变回源网格的，重新铺一遍
    }

    private void AlignTargetGenderToSource()
    {
        var suffix = SourceGenderSuffix();
        if (suffix == "_f") DstGender = "F";
        else if (suffix == "_m") DstGender = "M";
    }

    private string? SourceGenderSuffix()
    {
        var name = _sourceComponent?.Name;
        if (name != null && name.EndsWith("_f", StringComparison.Ordinal)) return "_f";
        if (name != null && name.EndsWith("_m", StringComparison.Ordinal)) return "_m";

        var gender = _sourceComponent?.Refs.FirstOrDefault()?.Gender;
        if (IsGender(gender)) return gender == "M" ? "_m" : "_f";
        if (IsGender(SrcGender)) return SrcGender == "M" ? "_m" : "_f";
        return null;
    }

    private static ulong ReadMask(StyleRow row, string part)
    {
        if (!row.Parts.TryGetValue(part, out var slots)) return 0;
        return WorkspaceState.TryParseMask(slots[4], out var mask) ? mask : 0;
    }

    private string? NameOfId(uint id) =>
        id == 0 ? null : _workspace.NameOf(id.ToString(CultureInfo.InvariantCulture));

    private void ClearStatus()
    {
        StatusKey = "";
        StatusStyleCount = 0;
        StatusRefCount = 0;
    }

    private static string PartName(string part) => StyleTerms.Part(part);

    private static string CategoryName(string category) => StyleTerms.Category(category);

    private static bool IsGender(string? gender) =>
        string.Equals(gender, "F", StringComparison.Ordinal) ||
        string.Equals(gender, "M", StringComparison.Ordinal);

    private static string NormalizeGenderOption(string? gender)
    {
        if (string.Equals(gender, "F", StringComparison.OrdinalIgnoreCase)) return "F";
        if (string.Equals(gender, "M", StringComparison.OrdinalIgnoreCase)) return "M";
        return "";
    }

}