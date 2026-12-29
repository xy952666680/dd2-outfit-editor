using System.Globalization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 的 Batch 切片（预览与计划）：部位/分类候选、当前装备预览、DiffJson、CurrentPlan 与选择高亮派生。</summary>
public sealed partial class AppState
{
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
