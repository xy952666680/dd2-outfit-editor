using System.Globalization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// AppState 的 Batch 切片（第2批）：原 BatchSession 的状态层（激活 / 源目标组件 / 筛选 / 勾选 / 高亮 / 材料与掩码 /
/// 应用结果）与扫描计划逻辑全部归 AppState；每次改动经 <see cref="PublishBatch"/> 一次提交 AppChange.Batch
/// （进入 / 退出同时带 Nav；高亮装备同时带 Man / StyleDoc；假人换性别由 Commit 在 Man 变化时同步批量切片）。
/// BatchSession 退成薄视图，组件只订 Context.Changed。
/// </summary>
public sealed partial class AppState
{
    private Localizer _batchLocalizer = null!;

    private AppChange _pendingBatchChange = AppChange.None;
    private bool _pendingBatchManChanged;

    private void InitializeBatch(Localizer localizer)
    {
        _batchLocalizer = localizer;
        _lastGender = Mannequin.Gender ?? "";
        _feHost.StylesChanged += OnBatchStylesChanged;
    }

    private void DisposeBatch()
    {
        if (_feHost != null) _feHost.StylesChanged -= OnBatchStylesChanged;
    }

    private bool BatchReady => _feHost != null && _batchLocalizer != null;

    /// <summary>批量切片提交（默认只带 AppChange.Batch；进入/退出/高亮等由调用方附上相关切片位）。</summary>
    private void PublishBatch(AppChange change = AppChange.Batch, string intent = "BatchDoc", bool manChanged = false)
    {
        Commit(change, intent, manChanged: manChanged);
    }

    private void SetBatchActiveNoCommit(bool active)
    {
        lock (_gate) _batch = active;
    }

    private void EndBatchNoCommit()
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
    }



    private BatchScan _scan = BatchScan.Empty;
    private List<BatchComponentOption> _sourceComponents = [];
    private List<BatchComponentOption> _targetComponents = [];
    private List<BatchMaterial> _targetMaterials = [];
    private List<BatchItem> _items = [];
    private BatchComponent? _sourceComponent;
    private BatchComponent? _targetComponent;
    /// <summary>上一次假人的性别：换性别才搬源组件与勾选，别的变化只重算。</summary>
    private string _lastGender = "";

    /// <summary>
    /// 假人性别变了：源组件换成「同一条裤子腿」的另一性别版本（同名样式的 twin 指向的网格），
    /// 勾选按 twin 跟着换，多出来的候选照常列出、没有对应件的就不出现。
    /// 不走 <see cref="NormalizeSelection"/>——它会因为新性别下候选集不含旧组件而把选择清掉。
    /// </summary>
    private bool OnBatchMannequinChangedNoPublish()
    {
        if (!BatchActive) return false;

        var gender = Mannequin.Gender ?? "";
        // 性别没变就别重算：`BuildItemsFromSource` 会重建 BatchItem，勾选（On）跟着被清空——
        // 假人每次高亮/预览也会发 Changed，重算一次就把用户刚勾的框擦掉。
        if (string.Equals(gender, _lastGender, StringComparison.Ordinal)) return false;
        if (string.IsNullOrEmpty(gender))
        {
            _lastGender = gender;
            _sourceComponents = BuildSourceOptions();
            BuildItemsFromSource();
            RebuildTargetComponents(forceDefault: false);
            return true;
        }

        var keep = RemapSelection(gender);
        _lastGender = gender;

        _sourceComponents = BuildSourceOptions();
        BuildItemsFromSource();
        foreach (var item in _items) item.On = keep.Contains(item.Key);

        RebuildTargetComponents(forceDefault: false);
        return true;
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
    public bool CrossEquipLock => _feHost.Settings.CrossEquipLock;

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
        if (!BatchActive || CrossEquipLock) return;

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
        PublishBatch();
    }

    /// <summary>跨装备锁定开关变了：锁上清掉自由值；解锁把目标筛选落到当前目标件上（免得框里是空的）。</summary>
    public void OnCrossEquipLockChanged()
    {
        if (!BatchActive) return;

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
        PublishBatch();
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
            if (string.IsNullOrEmpty(Part)) return _batchLocalizer.T("batch.allParts");
            var text = _batchLocalizer.T("batch.partFixed", PartName(Part));
            if (Part == "one" && !string.IsNullOrEmpty(Category))
                text += " · " + CategoryName(Category!);
            return text;
        }
    }

    // 会话进度：离开批量不清数据，回到批量接着上次的源/目标/勾选。
    // 只有当底层行集变了（换了 MOD / 重新加载）才重建——用数据代次 DataVersion 做戳
    // （行内容可能一模一样，但 Reload 换了新克隆行，旧引用必须作废）。
    private bool _hasSession;
    private long _sessionStamp;

    private long SessionStamp => _workspace.DataVersion;

    /// <summary>
    /// 能不能进批量：**数据定稿了**才许进。载入中 / 重建库 / 换目录时行集是空的，
    /// 那时进去会建出一个「0 行」的会话（还会把 0 行当成基线记下来），
    /// 表现就是「列表空的，退出来再进才行」。判据只在这一处。
    /// </summary>
    public bool CanEnter => _feHost.Phase == AppHost.LoadPhase.Ready && _workspace.WorkingRows.Count > 0;

    public bool Enter()
    {
        if (BatchActive) return true;

        // 数据还没定稿就别建会话：宁可让按钮灰着（组件绑 CanEnter），也不要留一个空会话
        if (!CanEnter) return false;

        // 批量替换是 MME 模式里的独立功能：不看当前选中装备，也不借用它的部位/性别。
        var rows = _workspace.WorkingRows;
        var stamp = SessionStamp;
        // 同一份数据、上次没做完 → 直接恢复进度，不重扫不重建
        if (_hasSession && stamp == _sessionStamp)
        {
            SetBatchActiveNoCommit(true);   // 批量页盖住中栏
            // 快照里带的「预览件」未必还是当前选中的源：没选源就别让它挂在假人身上
            // （以前会穿着上一次/编辑页的那件，面板却是空的）
            ClearStatus();
            SetHighlight(BatchFocus.Source);
            OpenIndex = -1;
            PublishBatch(AppChange.Nav | AppChange.Batch, nameof(Enter));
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

        _scan = BatchReplace.Scan(rows, _feHost.Meshes);

        _sessionStamp = stamp;
        _hasSession = true;

        SrcId = null;
        NormalizeSelection();
        SetBatchActiveNoCommit(true);
        AlignTargetGenderToSource();
        RebuildTargetComponents(forceDefault: true);
        BuildItemsFromSource();
        SetHighlight(BatchFocus.Source);
        OpenIndex = -1;
        PublishBatch(AppChange.Nav | AppChange.Batch, nameof(Enter));
        return true;
    }

    /// <summary>
    /// 数据定稿了：只在批量页开着时通知面板重渲染。真正的重建放在 <see cref="EnsureFreshItems"/>，
    /// 由 `Items` 的 getter 在 UI 线程上做——这个事件是在载入线程上发的，不能在这里改正在渲染的集合。
    /// </summary>
    private void OnBatchStylesChanged()
    {
        if (BatchActive) PublishBatch();
    }

    /// <summary>
    /// 行集戳变了（重建数据库 / 换游戏目录 / 勾 MOD）就按当前筛选重扫重建成现在的样子：
    /// 源组件能留住就留、勾选清空（行集变了，旧勾选已经没有意义）、目标栏重算。
    /// 只在读 <see cref="Items"/> 时跑，所以永远在 UI 线程上。
    /// </summary>
    private void EnsureFreshItems()
    {
        if (!BatchActive || !_hasSession) return;

        var rows = _workspace.WorkingRows;
        var stamp = SessionStamp;
        if (stamp == _sessionStamp) return;

        var keepSource = SrcId;
        _scan = BatchReplace.Scan(rows, _feHost.Meshes);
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
        if (!BatchActive) return;
        // 只退出界面，不清会话：源/目标/勾选/材质改动都留着，下次进来接着干
        ClearStatus();
        OpenIndex = -1;
        SetHighlight(BatchFocus.Source);
        // 中栏按左栏当前列表换回对应页（网格 / 样式 / NPC 置空）；状态机一次提交
        EndBatchNoCommit();
        PublishBatch(AppChange.Nav | AppChange.Batch, nameof(Exit));
    }

    /// <summary>彻底丢掉批量会话（换数据源时调用）。</summary>
    public void Reset()
    {
        _hasSession = false;
        _sessionStamp = 0;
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
        PublishBatch(AppChange.Nav | AppChange.Batch, nameof(Reset));
    }

    private static readonly string[] PartOrder = ["one", "am", "bd", "bt", "wb", "lg", "wl"];









    public bool Apply()
    {
        if (!BatchActive) return false;
        var plan = CurrentPlan();
        if (!plan.HasChanges)
        {
            StatusKey = "batch.noChanges";
            StatusStyleCount = 0;
            StatusRefCount = 0;
            PublishBatch();
            return false;
        }

        var styleCount = plan.StyleCount;
        var refCount = plan.RefCount;
        // 批量页读完计划后再看保存结果：落盘失败不能报「已应用」（StatusKey 据此区分）。
        int written; bool saved;
        using (_workspace.Silence()) (written, saved) = _workspace.ApplyBatch(plan.Changes);

        _scan = BatchReplace.Scan(_workspace.WorkingRows, _feHost.Meshes);

        var sourceId = SrcId;
        RebuildSourceComponents(sourceId);
        RebuildTargetComponents(forceDefault: sourceId == null);
        BuildItemsFromSource();
        SetHighlight(BatchFocus.Target);
        OpenIndex = -1;
        StatusKey = written == 0 ? "batch.noChanges" : saved ? "batch.applied" : "batch.saveFailed";
        StatusStyleCount = styleCount;
        StatusRefCount = refCount;
        PublishBatch(AppChange.Batch | AppChange.StyleDoc, nameof(Apply));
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
    /// 导入的网格没有任何样式引用，只能靠 `_feHost.ImportedMeshes` 并进候选；
    /// 不重建的话批量面板要等到下次改筛选才看得见它。
    /// </summary>
    public void RefreshImports()
    {
        if (!BatchActive) return;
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
        PublishBatch();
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
        // 传 _feHost.ImportedMeshes：新导入的网格还没有任何样式引用，靠它才会出现在源/目标栏里
        var components = _scan.Components(filter,
            id => _workspace.NameOf(id.ToString(CultureInfo.InvariantCulture)),
            _feHost.ImportedMeshes);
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
        var subText = _batchLocalizer.T("mask.subShort");
        return main ? _batchLocalizer.T("mask.mainShort") + "/" + subText : subText;
    }

    /// <summary>锁定样式既不能当源也不会被改，计数与清单同口径。</summary>
    private bool IsLockedRef(BatchRef reference) =>
        _workspace.IsLocked(reference.Style, reference.Gender);

    /// <summary>目标网格能用的材质表 = 真正含它材质名的 mdf2（按命中数），id 走资源名反查。</summary>
    private void RebuildTargetMaterials()
    {
        _targetMaterials = [];
        if (_targetComponent?.Name is not { } meshName) return;

        var info = MeshMaterials.Resolve(_feHost, meshName);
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





    /// <summary>
    /// 三筛一次性落地（UI 三个下拉共用）：先校验「部位属于所选分类」，再统一 NormalizeSelection。
    /// 分开调单字段 setter 会让两个 setter 互相改写（选了裤子又被旧部位拽回上衣的组件）。
    /// </summary>
    public void ApplyFilter(StyleFilterState filter)
    {
        if (!BatchActive) return;

        var category = string.IsNullOrEmpty(filter.Category) ? null : filter.Category;
        var part = filter.Part ?? "";
        var gender = NormalizeGenderOption(filter.Gender);

        // 部位必须属于所选分类（分类 = 全部时不强制）
        if (category != null && !string.IsNullOrEmpty(part) &&
            !PartsFor(category).Contains(part, StringComparer.Ordinal))
        {
            part = "";
        }

        // 只选了部位、没选分类：只有唯一归属时才回填分类，否则留在「全部」
        if (category == null && !string.IsNullOrEmpty(part))
        {
            var owners = CategoriesOf(part);
            if (owners.Count == 1) category = owners[0];
        }

        SrcCategory = category;
        Part = part;
        _allParts = string.IsNullOrEmpty(part);
        Category = null;
        SrcGender = gender;

        NormalizeSelection();
        FocusItem = -1;
        OpenIndex = -1;
        SrcCandsOpen = false;
        ClearStatus();
        PublishBatch();
    }

    /// <summary>UI 的单字段意图：合成成一份完整三筛后走 ApplyFilter（唯一的落地点）。</summary>
    public void ApplyFilterField(FilterField field, string? value)
    {
        if (!BatchActive) return;

        var current = Filter;
        var next = field switch
        {
            FilterField.Category => current with { Category = value ?? "" },
            FilterField.Part => current with { Part = value ?? "" },
            FilterField.Gender => current with { Gender = value ?? "" },
            _ => current,
        };
        if (next == current) return;
        ApplyFilter(next);
    }

    public void SelectSource(uint id)
    {
        if (!BatchActive) return;
        var option = _sourceComponents.FirstOrDefault(item => item.Id == id);
        if (option == null) return;

        _sourceComponent = option.Component;
        SrcId = id;
        ClearItemHighlight();
        NormalizeSelection();
        SetHighlight(BatchFocus.Source);
        OpenIndex = -1;
        ClearStatus();
        PublishBatch();
    }

    public void SelectTarget(uint id)
    {
        if (!BatchActive) return;
        var option = _targetComponents.FirstOrDefault(item => item.Id == id);
        if (option == null) return;

        _targetComponent = option.Component;
        DstId = id;
        RebuildTargetMaterials();
        ResetTargetDependentState();
        SetHighlight(BatchFocus.Target);
        OpenIndex = -1;
        ClearStatus();
        PublishBatch();
    }

    public void ToggleItem(int index)
    {
        if (!BatchActive || index < 0 || index >= _items.Count) return;
        var item = _items[index];
        item.On = !item.On;

        if (item.On)
        {
            SetHighlight(BatchFocus.Item, index);
        }
        else if (Focus == BatchFocus.Item && FocusItem == index)
        {
            SetHighlight(BatchFocus.Target);
            if (OpenIndex == index) OpenIndex = -1;
        }

        if (!item.On && OpenIndex == index) OpenIndex = -1;
        ClearStatus();
        PublishBatch();
    }

    public void SetAll(bool on)
    {
        if (!BatchActive) return;
        foreach (var item in _items) item.On = on;
        OpenIndex = -1;
        if (!on && Focus == BatchFocus.Item)
        {
            SetHighlight(BatchFocus.Target);
        }
        ClearStatus();
        PublishBatch();
    }

    /// <summary>点列表行 = 高亮（3D 只看这一件）；勾选只由复选框决定。</summary>
    public void HighlightItem(int index, bool target = false)
    {
        if (!BatchActive) return;
        SetHighlight(BatchFocus.Item, index, target);

        // 假人开着的时候，点原组件栏的装备 = 直接穿上（和左栏列表一致）
        // 状态2：装备 —— 原组件行穿这件装备；目标行 = 同一件装备，但该槽位换成目标组件
        var worn = false;
        if (index >= 0 && index < _items.Count)
        {
            var item = _items[index];
            // 装备行：「这件装备长什么样」由当前装备（PreviewSpec.Parts）统一给，
            // 假人那边用 SetPreviewParts 原样套上去。这里只换槽位（Wear），不再额外塞一件。
            worn = WearNoCommit(item.Row);   // Gender 为 null 时 Wear 自己 no-op
        }

        PublishBatch(worn ? (AppChange.Batch | AppChange.Man | AppChange.StyleDoc) : AppChange.Batch,
            nameof(HighlightItem), manChanged: worn);
    }

    /// <summary>点原组件/目标组件的选择框 = 高亮这个组件（列表高亮同时清掉）。</summary>
    public void HighlightComponent(bool target)
    {
        if (!BatchActive) return;
        SetHighlight(target ? BatchFocus.Target : BatchFocus.Source);
        PublishBatch();
    }

    /// <summary>
    /// 某一栏能走到的行下标：左栏 = 全部引用样式行；右栏 = **只走勾选过的**（右栏本来就只画勾选行）。
    /// 纯函数，键盘导航与测试共用这一份顺序（= 列表顺序）。
    /// </summary>
    public static List<int> NavSpace(IReadOnlyList<BatchItem> items, bool checkedOnly)
    {
        var space = new List<int>(items.Count);
        for (var i = 0; i < items.Count; i++)
            if (!checkedOnly || items[i].On) space.Add(i);
        return space;
    }

    /// <summary>
    /// 键盘 ↑/↓ 的唯一入口。键跟着**最后碰过的那一处**走（谁有焦点谁吃键，绝不漏到别的列表去）：
    /// <list type="bullet">
    /// <item>候选弹层开着 → 在候选里换（`StepComponent`）</item>
    /// <item>组件框是当前焦点（点过「原组件 / 目标组件」框）→ **直接在候选里换，不展开弹层**</item>
    /// <item>否则 → 走装备行两栏（`HighlightItem`，右栏只走勾选过的行）</item>
    /// </list>
    /// 勾选状态一个字都不动：勾选只由复选框决定。「下一个是谁」全由 `Core/ListNav.Step` 算（到头停住、不循环）。
    /// </summary>
    public void StepItem(int delta)
    {
        if (!BatchActive) return;
        if (SrcCandsOpen) { StepComponent(source: true, delta); return; }
        if (DstCandsOpen) { StepComponent(source: false, delta); return; }
        if (Focus == BatchFocus.Source) { StepComponent(source: true, delta); return; }
        if (Focus == BatchFocus.Target) { StepComponent(source: false, delta); return; }

        var right = DstHl >= 0 && SrcHl < 0;
        var space = NavSpace(_items, checkedOnly: right);
        if (space.Count == 0) return;

        var pos = space.IndexOf(right ? DstHl : SrcHl);
        var next = ListNav.Step(pos, space.Count, delta);
        if (next < 0) return;

        HighlightItem(space[next], target: right);
    }

    /// <summary>
    /// 在某一侧的组件候选里换一个：**不展开弹层**（用户口径：「不需要展开弹窗，直接在选择框上上下切」）。
    /// 落点走与点候选同一条 <see cref="SelectSource"/> / <see cref="SelectTarget"/>，所以 3D 与行集跟点选一样。
    /// 候选为空时什么都不做，但键**仍然算被这里吃掉**——不能漏到背后的装备行列表。
    /// </summary>
    public void StepComponent(bool source, int delta)
    {
        var list = source ? SourceComponents : TargetComponents;
        if (list.Count == 0) return;

        var pos = PosOfId(list, source ? SrcId : DstId);
        var next = ListNav.Step(pos, list.Count, delta);
        if (next < 0) return;

        if (source) SelectSource(list[next].Id);
        else SelectTarget(list[next].Id);
    }

    /// <summary>当前选中的组件 id 在候选里的下标；没选 / 不在这份候选里回 -1（= 从两端进）。</summary>
    public static int PosOfId(IReadOnlyList<BatchComponentOption> options, uint? id)
    {
        if (id is not { } value) return -1;
        for (var i = 0; i < options.Count; i++)
            if (options[i].Id == value) return i;
        return -1;
    }

    /// <summary>全局只有一个高亮：设这一处，其他三处自动清掉。</summary>
    private void SetHighlight(BatchFocus focus, int index = -1, bool target = false)
    {
        Focus = focus;
        FocusItem = index;
        SrcHl = focus == BatchFocus.Item && !target ? index : -1;
        DstHl = focus == BatchFocus.Item && target ? index : -1;
    }

    /// <summary>清掉列表高亮，保留当前焦点（重建列表时用）。</summary>
    private void ClearItemHighlight()
    {
        FocusItem = -1;
        SrcHl = -1;
        DstHl = -1;
    }

    public void ToggleSourceCands()
    {
        if (!BatchActive) return;
        DstCandsOpen = false;
        SrcCandsOpen = !SrcCandsOpen;
        PublishBatch();
    }

    public void ToggleTargetCands()
    {
        if (!BatchActive) return;
        SrcCandsOpen = false;
        DstCandsOpen = !DstCandsOpen;
        PublishBatch();
    }

    public void CloseCands()
    {
        if (!SrcCandsOpen && !DstCandsOpen) return;
        SrcCandsOpen = false;
        DstCandsOpen = false;
        PublishBatch();
    }

    public async Task ToggleOpenAsync(int index)
    {
        if (!BatchActive || index < 0 || index >= _items.Count) return;
        if (OpenIndex == index)
        {
            OpenIndex = -1;
            ClearStatus();
            PublishBatch();
            return;
        }

        OpenIndex = index;   // 展开不抢高亮：看的是原组件时 3D 不该被带走
        ClearStatus();
        PublishBatch();
        await EnsureGroupsAsync(index);
    }

    /// <summary>
    /// 选中目标组件后立刻把「按目标网格重算的掩码」铺到所有行，**不要等用户展开那一行**。
    /// 源掩码里是按源网格的 gid 编的位，套到目标网格上 `visible` 全 false → 整件不渲染
    /// （用户报「目标装备要展开才渲染出对应部位」——展开才会走 EnsureGroupsAsync 重算）。
    /// 掩码只跟网格有关，算一次铺全表；用户手动勾过组的行（MaskDirty）不覆盖。
    /// </summary>
    public async Task ApplyTargetMaskAsync()
    {
        var targetName = _targetComponent?.Name;
        if (!BatchActive || string.IsNullOrEmpty(targetName)) return;

        var info = await _feLookup.GroupInfoAsync(targetName);
        if (!BatchActive || !string.Equals(_targetComponent?.Name, targetName, StringComparison.Ordinal)) return;

        ulong targetMask = 0;
        foreach (var entry in info)
            if (entry.Gid is >= 0 and < 64) targetMask |= 1UL << entry.Gid;

        var touched = false;
        foreach (var item in _items)
        {
            if (item.MaskDirty || item.Mask == targetMask) continue;
            item.Mask = targetMask;
            item.MaskDirty = true;   // 与 EnsureGroupsAsync 同口径：目标组集合 ≠ 源掩码，写回时要落
            touched = true;
        }

        if (touched && BatchActive) PublishBatch();
    }

    public async Task EnsureGroupsAsync(int index)
    {
        if (!BatchActive || index < 0 || index >= _items.Count) return;
        var item = _items[index];
        if (item.Groups != null || item.GroupsLoading) return;

        var targetName = _targetComponent?.Name;
        if (string.IsNullOrEmpty(targetName))
        {
            item.Groups = [];
            PublishBatch();
            return;
        }

        var version = ++item.GroupLoadVersion;
        item.GroupsLoading = true;
        PublishBatch();

        var info = await _feLookup.GroupInfoAsync(targetName);
        if (!BatchActive || item.GroupLoadVersion != version ||
            !string.Equals(_targetComponent?.Name, targetName, StringComparison.Ordinal))
        {
            return;
        }

        // 组名按「目标组件这个网格自己所属的部位」查分组掩码表：
        // 跨部位换组件时它和装备行自己的 item.Part 不是同一个表（例：wl 行里换上 tops_001_wb_m 这个 wb 网格，
        // 按 wl 的 PantsWlPartFlags 查 G14/G55 查不到 → 退回「组 14 / 组 55」；按 wb 的 TopsWbPartFlags 就能得到
        // RightArmLower / Fastener1）。item.Part 也在目标组件用到的部位里时就用 item.Part（同一张表）。
        var meshPart = item.Part;
        if (_targetComponent?.Refs is { Count: > 0 } targetRefs)
        {
            var parts = targetRefs
                .Where(r => !string.IsNullOrEmpty(r.Part))
                .GroupBy(r => r.Part, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .ToList();
            if (parts.Count > 0 && !parts.Contains(item.Part, StringComparer.Ordinal)) meshPart = parts[0];
        }

        // 组的勾选状态以「目标网格自己的组」为准：换上来默认全开，
        // 源装备掩码里那些目标没有的位不继承（否则会残留、也关不掉）
        var mask = ReadMask(item);
        item.Groups = info.Select(entry => new BatchGroup
        {
            Gid = entry.Gid,
            Name = _workspace.GroupName(meshPart, entry.Gid),
            MeshCount = entry.Count,
            On = true,
        }).ToList();
        item.GroupsLoading = false;

        // 目标组集合 ≠ 源掩码的组集合时，掩码要重算，写回时只保留目标的组位
        var targetMask = 0UL;
        foreach (var entry in item.Groups)
            if (entry.Gid is >= 0 and < 64) targetMask |= 1UL << entry.Gid;

        if (!item.MaskDirty)
        {
            item.Mask = targetMask;
            item.MaskDirty = targetMask != mask;
        }

        if (BatchActive) PublishBatch();
    }

    public void SetMaterial(int index, uint materialId)
    {
        if (!BatchActive || index < 0 || index >= _items.Count) return;
        var item = _items[index];
        item.MatId = materialId;
        item.MatTouched = true;
        // 只改这一行的状态：材质已经进 PreviewSpec（Request 里读 MatTouched / MatId），
        // 别再去调 PreviewComponent——那是「类别级覆盖」，会把整件装备降级成一个组件，
        // 假人 payload 覆盖不到 -> 岛回落到浮空单件（用户看到「换材质假人没了」）。
        SetHighlight(BatchFocus.Item, index, target: true);
        ClearStatus();
        PublishBatch();
    }

    public void ToggleGroup(int index, int gid, bool on)
    {
        if (!BatchActive || index < 0 || index >= _items.Count || gid is < 0 or > 63) return;
        var item = _items[index];
        if (item.Groups == null) return;

        var group = item.Groups.FirstOrDefault(entry => entry.Gid == gid);
        if (group == null) return;
        group.On = on;

        ulong mask = 0;
        foreach (var entry in item.Groups)
            if (entry.On) mask |= 1UL << entry.Gid;
        item.Mask = mask;
        item.MaskDirty = true;
        // 组勾选同理：掩码挂在「这一行的部位」上，spec 会跟着变；不走类别级覆盖
        ClearStatus();
        PublishBatch();
    }

    /// <summary>某个一级分类下有哪些部位。</summary>
    private HashSet<string> PartsFor(string? category)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in _workspace.WorkingRows)
        {
            if (category != null && !string.Equals(row.Category, category, StringComparison.Ordinal)) continue;
            foreach (var part in row.Parts.Keys) set.Add(part);
        }
        return set;
    }

    /// <summary>哪些一级分类含这个部位（腰 → 只有 Pants）。</summary>
    private List<string> CategoriesOf(string part)
    {
        var set = new List<string>();
        foreach (var row in _workspace.WorkingRows)
        {
            if (string.IsNullOrEmpty(row.Category)) continue;
            if (!row.Parts.ContainsKey(part)) continue;
            if (!set.Contains(row.Category)) set.Add(row.Category);
        }
        return set;
    }

    /// <summary>当前「样式」下真实存在的部位（上衣没有腰，裤子没有手臂）。</summary>
    public IReadOnlyList<string> Parts
    {
        get
        {
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in _workspace.WorkingRows)
            {
                if (SrcCategory != null && !string.Equals(row.Category, SrcCategory, StringComparison.Ordinal)) continue;
                foreach (var part in row.Parts.Keys) present.Add(part);
            }
            return PartOrder.Where(present.Contains).ToArray();
        }
    }

    /// <summary>样式筛的可选项（按固定顺序）。</summary>
    public IReadOnlyList<string> Categories
    {
        get
        {
            var present = new List<string>();
            foreach (var row in _workspace.WorkingRows)
            {
                if (!string.IsNullOrEmpty(row.Category)) present.Add(row.Category);
            }
            return StyleTerms.SortCategories(present);
        }
    }


    /// <summary>
    /// 当前装备（3D 该画什么）：**唯一出口**，只产出数据（一组网格 + 掩码 + 角标）。
    /// 画成单件还是穿到假人身上是岛（JS）的事，这里不判断。
    /// </summary>
    public PreviewSpec? Preview => CurrentEquipment();

    /// <summary>
    /// 会话态 → 请求记录的薄翻译。「看什么」的规则住在 Core/Preview/BatchPreview（和编辑页那条策略并排），
    /// 这里只组装数据：只有 Web 知道「BatchActive / 焦点在哪 / 选中了哪个组件 / 焦点是哪一行」。
    /// </summary>
    private PreviewSpec? CurrentEquipment()
    {
        // 会话态而不是视觉规则：没进批量就没有「当前装备」这回事，Core 不该知道编辑器开没开批量。
        if (!BatchActive) return null;

        var focus = Focus == BatchFocus.Source ? BatchPreviewFocus.ComponentSource
            : Focus == BatchFocus.Target ? BatchPreviewFocus.ComponentTarget
            : BatchPreviewFocus.Item;
        var item = FocusedItem();
        var request = new BatchPreviewRequest(
            focus,
            ToPreviewComponent(_sourceComponent),
            ToPreviewComponent(_targetComponent),
            item == null ? null : ToPreviewItem(item));
        var labels = new BatchPreviewLabels(
            _batchLocalizer.T("batch.srcBadge"), _batchLocalizer.T("batch.dstBadge"), _batchLocalizer.T("editor.noName"));
        return BatchPreview.Build(request, labels, _workspace.NameOf);
    }

    /// <summary>
    /// 会话里的组件 → 请求记录：部位 / 分类 / 材质 / 掩码是**取数**，在 Web 这边一次取齐，
    /// Core 只拿着结果做视觉规则（不回查样式表，也就没有第二份「组件长什么样」的解释）。
    /// `Refs.FirstOrDefault()` 只取一次：同一条引用取两遍会白扫一遍引用列表。
    /// </summary>
    private BatchPreviewComponent? ToPreviewComponent(BatchComponent? component)
    {
        if (component == null) return null;
        var firstRef = component.Refs.FirstOrDefault();
        return new BatchPreviewComponent(component.Name ?? "", component.Id,
            firstRef?.Part, firstRef == null ? null : _scan.CategoryOf(firstRef),
            PrimaryMaterial(component), PrimaryMask(component));
    }

    /// <summary>焦点装备行 → 请求记录：左/右栏高亮与「改过材质 / 勾过掩码」都是会话态，Core 不认识 BatchItem。</summary>
    private BatchPreviewItem ToPreviewItem(BatchItem item) =>
        new(item.Row.Style, item.Row.Item, item.Row.Category, item.Part, item.Row.Parts,
            FocusItem == SrcHl, FocusItem == DstHl,
            item.MatTouched, item.MatId, item.MaskDirty, item.Mask);

    /// <summary>底栏左边的 JSON 差异：所有勾选项 + 材质/掩码改动的合计。</summary>
    public string DiffJson()
    {
        var plan = CurrentPlan();
        var rows = plan.Changes.Select(change => new Dictionary<string, object>
        {
            ["style"] = change.Row.Style,
            ["gender"] = change.Row.Gender,
            ["part"] = change.Part,
            ["slot"] = change.Slot,
            ["from"] = change.OldValue,
            ["to"] = change.NewValue,
        }).ToList();
        // 缩进 + 中文不转义是「给人看」的统一口径（JsonStyle.Readable），别在这里再写一遍选项
        var json = System.Text.Json.JsonSerializer.Serialize(rows, JsonStyle.Readable);
        // Razor 把 \r\n 原样塞进 <pre> 会多出空行，统一成 \n
        return json.Replace("\r\n", "\n");
    }

    public BatchPlan CurrentPlan()
    {
        if (!BatchActive || SrcId is not { } sourceId || DstId is not { } targetId)
            return BatchPlan.Empty;

        var picks = _items
            .Where(item => item.On)
            .Select(item => new BatchPlanPick(item.Row, item.Part, item.MatId, item.MaskDirty, item.Mask));
        return BatchReplace.Plan(picks, sourceId, targetId, _workspace.IsLocked);
    }

    /// <summary>
    /// 当前这一行（焦点行）。**不看勾没勾** —— 勾选只决定执行时改哪些件，
    /// 决定不了「这一行长什么样」。以前这里返回 item.On ? item : null，
    /// 结果未勾选的行预览时材质拿不到（material="" ），3D 退回分组色块 = 用户报的「丢材质」。
    /// </summary>
    /// <summary>
    /// 当前焦点是「组件框」（原组件 / 目标组件）。组件框显示组件（单件预览），
    /// 装备行显示装备（假人穿上这件装备）。
    /// </summary>
    public bool ComponentFocused => BatchActive && Focus != BatchFocus.Item;

    private BatchItem? FocusedItem()
    {
        if (Focus != BatchFocus.Item || FocusItem < 0 || FocusItem >= _items.Count) return null;
        return _items[FocusItem];
    }

    private ulong ReadMask(BatchItem item) => ReadMask(item.Row, item.Part);

    /// <summary>
    /// 组件该用哪份 mdf：**先取数据**——引用这个组件的样式，它那个槽位配的材质表就是游戏自己配的那份
    /// （主件引用取 slot1、子件引用取 slot3：主/子是两种用法，材质也是两份）；
    /// 只有样式表里根本没人引用这块网格时才兜底扫候选（`MeshMaterials.BestMdf2`）。
    /// </summary>
    private string? PrimaryMaterial(BatchComponent? component) =>
        FirstRefValue(component, (reference, slots) => NameOfId(BatchScan.ToId(slots[reference.Slot == 2 ? 3 : 1])))
        ?? (component == null ? null : MeshMaterials.Resolve(_feHost, component.Name)?.BestMdf2);

    /// <summary>
    /// 组件自己的掩码——同样来自「引用它的样式」，不是猜的：主件那条引用取槽位 4 `PartsEnable`，
    /// 子件那条取槽位 5 `SubPartsEnable`（两个掩码是两份，混用会让子件整片消失）。
    /// 目标装备行把这一格换成目标组件之后，**掩码必须跟着新网格走**：
    /// 原来的掩码是按原网格的 gid 编号写的，套到新网格上 gid 对不上 → `visible` 全 false →
    /// 那一格不渲染（用户报「选中装备行不显示，点开下拉框之后才出现」）。
    /// </summary>
    private string? PrimaryMask(BatchComponent? component) =>
        FirstRefValue(component, (reference, slots) => slots[reference.Slot == 2 ? 5 : 4]);

    /// <summary>沿 `component.Refs` 找第一条「能在样式表里查到、且这个槽位非空且不是 0」的值。</summary>
    private string? FirstRefValue(BatchComponent? component, Func<BatchRef, PartSlots, string?> pick)
    {
        if (component == null) return null;
        foreach (var reference in component.Refs)
        {
            var row = _scan.RowOf(reference);
            if (row == null || !row.Parts.TryGetValue(reference.Part, out var slots)) continue;
            var value = pick(reference, slots);
            if (!string.IsNullOrEmpty(value) && value != "0") return value;
        }
        return null;
    }

    /// <summary>当前高亮的是「目标装备行」（3D 用单网格 + 掩码，不走假人）。</summary>
    public bool TargetRowHighlighted =>
        Focus == BatchFocus.Item && FocusItem >= 0 && FocusItem == DstHl;

    public bool HasSelection => _items.Any(item => item.On);
}
