using System.Globalization;
using DD2OutfitEditor.Core;
namespace DD2OutfitEditor.Web;

/// <summary>
/// ② 状态层：批量面板的 UI 状态与状态变更（选中/勾选/高亮/筛选/展开/组与材质）。
/// 这里只改状态并发 Changed，不装配、不渲染、不做计划。
/// </summary>
public sealed partial class BatchSession
{


    /// <summary>
    /// 三筛一次性落地（UI 三个下拉共用）：先校验「部位属于所选分类」，再统一 NormalizeSelection。
    /// 分开调单字段 setter 会让两个 setter 互相改写（选了裤子又被旧部位拽回上衣的组件）。
    /// </summary>
    public void ApplyFilter(StyleFilterState filter)
    {
        if (!Active) return;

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
        Changed?.Invoke();
    }

    /// <summary>UI 的单字段意图：合成成一份完整三筛后走 ApplyFilter（唯一的落地点）。</summary>
    public void ApplyFilterField(FilterField field, string? value)
    {
        if (!Active) return;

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
        if (!Active) return;
        var option = _sourceComponents.FirstOrDefault(item => item.Id == id);
        if (option == null) return;

        _sourceComponent = option.Component;
        SrcId = id;
        ClearItemHighlight();
        NormalizeSelection();
        SetHighlight(BatchFocus.Source);
        OpenIndex = -1;
        ClearStatus();
        Changed?.Invoke();
    }

    public void SelectTarget(uint id)
    {
        if (!Active) return;
        var option = _targetComponents.FirstOrDefault(item => item.Id == id);
        if (option == null) return;

        _targetComponent = option.Component;
        DstId = id;
        RebuildTargetMaterials();
        ResetTargetDependentState();
        SetHighlight(BatchFocus.Target);
        OpenIndex = -1;
        ClearStatus();
        Changed?.Invoke();
    }

    public void ToggleItem(int index)
    {
        if (!Active || index < 0 || index >= _items.Count) return;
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
        Changed?.Invoke();
    }

    public void SetAll(bool on)
    {
        if (!Active) return;
        foreach (var item in _items) item.On = on;
        OpenIndex = -1;
        if (!on && Focus == BatchFocus.Item)
        {
            SetHighlight(BatchFocus.Target);
        }
        ClearStatus();
        Changed?.Invoke();
    }

    /// <summary>点列表行 = 高亮（3D 只看这一件）；勾选只由复选框决定。</summary>
    public void HighlightItem(int index, bool target = false)
    {
        if (!Active) return;
        SetHighlight(BatchFocus.Item, index, target);

        // 假人开着的时候，点原组件栏的装备 = 直接穿上（和左栏列表一致）
        // 状态2：装备 —— 原组件行穿这件装备；目标行 = 同一件装备，但该槽位换成目标组件
        if (index >= 0 && index < _items.Count)
        {
            var item = _items[index];
            // 装备行：「这件装备长什么样」由当前装备（PreviewSpec.Parts）统一给，
            // 假人那边用 SetPreviewParts 原样套上去。这里只换槽位（Wear），不再额外塞一件。
            _mannequin.Wear(item.Row);   // Gender 为 null 时 Wear 自己 no-op
        }

        Changed?.Invoke();
    }

    /// <summary>点原组件/目标组件的选择框 = 高亮这个组件（列表高亮同时清掉）。</summary>
    public void HighlightComponent(bool target)
    {
        if (!Active) return;
        SetHighlight(target ? BatchFocus.Target : BatchFocus.Source);
        Changed?.Invoke();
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
        if (!Active) return;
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
        if (!Active) return;
        DstCandsOpen = false;
        SrcCandsOpen = !SrcCandsOpen;
        Changed?.Invoke();
    }

    public void ToggleTargetCands()
    {
        if (!Active) return;
        SrcCandsOpen = false;
        DstCandsOpen = !DstCandsOpen;
        Changed?.Invoke();
    }

    public void CloseCands()
    {
        if (!SrcCandsOpen && !DstCandsOpen) return;
        SrcCandsOpen = false;
        DstCandsOpen = false;
        Changed?.Invoke();
    }

    public async Task ToggleOpenAsync(int index)
    {
        if (!Active || index < 0 || index >= _items.Count) return;
        if (OpenIndex == index)
        {
            OpenIndex = -1;
            ClearStatus();
            Changed?.Invoke();
            return;
        }

        OpenIndex = index;   // 展开不抢高亮：看的是原组件时 3D 不该被带走
        ClearStatus();
        Changed?.Invoke();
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
        if (!Active || string.IsNullOrEmpty(targetName)) return;

        var info = await _lookup.GroupInfoAsync(targetName);
        if (!Active || !string.Equals(_targetComponent?.Name, targetName, StringComparison.Ordinal)) return;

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

        if (touched && Active) Changed?.Invoke();
    }

    public async Task EnsureGroupsAsync(int index)
    {
        if (!Active || index < 0 || index >= _items.Count) return;
        var item = _items[index];
        if (item.Groups != null || item.GroupsLoading) return;

        var targetName = _targetComponent?.Name;
        if (string.IsNullOrEmpty(targetName))
        {
            item.Groups = [];
            Changed?.Invoke();
            return;
        }

        var version = ++item.GroupLoadVersion;
        item.GroupsLoading = true;
        Changed?.Invoke();

        var info = await _lookup.GroupInfoAsync(targetName);
        if (!Active || item.GroupLoadVersion != version ||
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

        if (Active) Changed?.Invoke();
    }

    public void SetMaterial(int index, uint materialId)
    {
        if (!Active || index < 0 || index >= _items.Count) return;
        var item = _items[index];
        item.MatId = materialId;
        item.MatTouched = true;
        // 只改这一行的状态：材质已经进 PreviewSpec（Request 里读 MatTouched / MatId），
        // 别再去调 PreviewComponent——那是「类别级覆盖」，会把整件装备降级成一个组件，
        // 假人 payload 覆盖不到 -> 岛回落到浮空单件（用户看到「换材质假人没了」）。
        SetHighlight(BatchFocus.Item, index, target: true);
        ClearStatus();
        Changed?.Invoke();
    }

    public void ToggleGroup(int index, int gid, bool on)
    {
        if (!Active || index < 0 || index >= _items.Count || gid is < 0 or > 63) return;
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
        Changed?.Invoke();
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
            string[] order = ["Tops", "Pants", "Helm", "Mantle", "Facewear", "Underwear", "Backpack"];
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in _workspace.WorkingRows)
            {
                if (!string.IsNullOrEmpty(row.Category)) present.Add(row.Category);
            }
            var list = new List<string>();
            foreach (var c in order) if (present.Remove(c)) list.Add(c);
            list.AddRange(present.OrderBy(c => c, StringComparer.Ordinal));
            return list;
        }
    }
}
