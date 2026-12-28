namespace DD2OutfitEditor.Core;

/// <summary>
/// 样式编辑（装备修改页）的「当前装备」策略（② 参数层，纯函数）。
/// <para>
/// 一次给出整行全部位（`Parts`），再用 `Focus` 标出当前部位；开假人 = 整件穿上，
/// 关假人 = 只画焦点部位（同件其它部位由岛按幽灵白膜显示，见 preview-island）。
/// </para>
/// <para>
/// 主件与子件**同时**预览，不再有主/子模式：每个部位的 `PreviewPart` 总是带主子一对
/// （同名不叠，见 `PreviewPair.Sub`），掩码分别取槽位 4 / 5。
/// </para>
/// <para>
/// 批量页不走这里：它的焦点是「源组件 / 目标组件 / 原装备行 / 目标装备行」四选一，
/// 规则在 `BatchSession.Preview`。两条策略只共用 `PreviewSpec` 这一个数据出口。
/// </para>
/// </summary>
public static class EditorPreview
{
    /// <param name="nameOf">id → 名字的解析（`WorkspaceState.NameOf`；测试里可以给一张表）。</param>
    /// <param name="original">这一行的原件（`WorkspaceState.OriginalOf`）；`showOriginal` 关着时不用，可以给 null。</param>
    /// <param name="showOriginal">
    /// true = 原始外观：整件装备都取**原件**槽位（网格 / 材质表 / 掩码 / 子件 / 开关）。
    /// false = 现在改的这份（工作副本）。
    /// </param>
    public static PreviewSpec? Build(
        StyleRow? row,
        StyleRow? original,
        bool showOriginal,
        string? part,
        Func<string, string?> nameOf)
    {
        // 「看原件」只换数据来源，不换规则：整件一起换成原件那行的槽位，焦点部位仍是当前这一格。
        // 原件查不到就退回工作副本——按钮亮着却画个空人，比不切还糟。
        var source = showOriginal ? original ?? row : row;
        if (source == null) return null;
        if (string.IsNullOrEmpty(part) || string.Equals(part, "other", StringComparison.Ordinal)) return null;
        if (!source.Parts.TryGetValue(part, out var focusSlots)) return null;

        // 掩码一律来自槽位数据：有就原样带，没有就是空（= 不过滤）。
        var parts = new List<PreviewPart>(source.Parts.Count);
        foreach (var (name, slots) in source.Parts)
        {
            var mesh = nameOf(slots[0]) ?? "";
            var subMesh = PreviewPair.Sub(nameOf(slots[2]), mesh);
            var subMaterial = subMesh != null ? nameOf(slots[3]) : null;

            parts.Add(new PreviewPart(mesh, nameOf(slots[1]), subMesh, subMaterial, name,
                slots.PartsEnable, "main", source.Category, SubMask: slots.SubPartsEnable, Style: source.Style));
        }
        // 焦点部位**没有网格也要出一条空记录**：那是「不穿」——这一大类由当前装备接管但没有件，
        // 3D 里该部位就得是空的。直接 return null 会让假人自己的槽件留在身上（用户报「不穿裤子也穿着」）。
        if (parts.Count == 0) return null;

        var primary = nameOf(focusSlots[0]);
        return new PreviewSpec(
            string.IsNullOrWhiteSpace(primary) ? parts[0].Mesh : primary!,
            parts,
            "main",
            "",
            part);
    }
}