namespace DD2OutfitEditor.Core;

/// <summary>
/// 编辑页的「当前装备」策略（② 参数层，纯函数）。
/// <para>
/// 选择模型是「先选装备、再选组件」：装备与组件**同时存在**，3D 里显示互斥。
/// 所以这里一次给出整行全部位（`Parts`），再用 `Focus` 标出当前组件所在部位；
/// 哪一份被画出来由岛按假人开关决定（关 → 只画焦点件，开 → 整件穿上）。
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
    /// true = 原始外观：整件装备都取**原件**槽位（网格 / 材质表 / 掩码 / 子件 / 开关），
    /// 正在编的掩码也不参与。false = 现在改的这份（工作副本）。
    /// </param>
    public static PreviewSpec? Build(
        StyleRow? row,
        StyleRow? original,
        bool showOriginal,
        string? part,
        bool showSubMesh,
        string? maskRaw,
        string? maskMode,
        Func<string, string?> nameOf)
    {
        // 「看原件」只换数据来源，不换规则：整件一起换成原件那行的槽位，焦点部位仍是当前这一格
        //（假人关着时只画焦点那条，换了来源也得有焦点）。
        // 原件查不到就退回工作副本——按钮亮着却画个空人，比不切还糟。
        var source = showOriginal ? original ?? row : row;
        if (source == null) return null;
        if (string.IsNullOrEmpty(part) || string.Equals(part, "other", StringComparison.Ordinal)) return null;
        if (!source.Parts.TryGetValue(part, out var focusSlots)) return null;

        var mode = string.Equals(maskMode, "sub", StringComparison.Ordinal) ? "sub" : "main";
        // 掩码一律来自槽位数据：有就原样带，没有就是空（= 不过滤），不再塞 "U" 这种占位符。
        // 焦点部位用编辑器里正在编的那份（`maskRaw` = 槽位 4/5），没有就回落到该部位自己的值。
        // 看原件时**一律取原件槽位**：`maskRaw` 是工作副本上的值，套上去就成了「原件网格 + 改动后的掩码」。
        var mask = showOriginal || string.IsNullOrWhiteSpace(maskRaw)
            ? focusSlots[mode == "sub" ? 5 : 4]
            : maskRaw!;

        var parts = new List<PreviewPart>(source.Parts.Count);
        foreach (var (name, slots) in source.Parts)
        {
            var isFocus = string.Equals(name, part, StringComparison.Ordinal);

            // 焦点部位按当前掩码模式取槽（sub = 子件那套槽），其余部位一律主件槽
            var meshSlot = isFocus && mode == "sub" ? 2 : 0;
            var skinSlot = isFocus && mode == "sub" ? 3 : 1;
            var mesh = nameOf(slots[meshSlot]);
            // 子件模式槽空 → 退回主件槽（不能因为这个模式把整件装备画没了）
            if (string.IsNullOrWhiteSpace(mesh) && mode == "sub")
            {
                meshSlot = 0;
                skinSlot = 1;
                mesh = nameOf(slots[meshSlot]);
            }
            mesh ??= "";

            string? subMesh = null;
            string? subMaterial = null;
            // 子件模式本身就是「只看子件」，不再叠一层子件；其余情况走 `PreviewPair.Sub`
            //（与批量的目标行共用同一份判定：同名不叠）
            if (showSubMesh && !(isFocus && mode == "sub"))
            {
                subMesh = PreviewPair.Sub(nameOf(slots[2]), mesh);
                if (subMesh != null) subMaterial = nameOf(slots[3]);
            }

            // 非焦点部位也要带**这一部位自己的启用掩码**（`PartsEnable`），不能写 "U" 放行全部：
            // 同一件装备在「假人槽位」里要过 PartsEnable 门控、在「当前装备」里却全部放行，
            // 结果就是它在两种身份下长相不同（用户报「裤子不是当前装备时会变」）。
            parts.Add(new PreviewPart(mesh, nameOf(slots[skinSlot]), subMesh, subMaterial, name,
                isFocus ? mask : slots.PartsEnable, isFocus ? mode : "main", source.Category,
                SubMask: slots.SubPartsEnable));
        }
        // 焦点部位**没有网格也要出一条空记录**：那是「不穿」——这一大类由当前装备接管但没有件，
        // 3D 里该部位就得是空的。直接 return null 会让假人自己的槽件留在身上（用户报「不穿裤子也穿着」）。
        if (parts.Count == 0) return null;

        var primary = nameOf(focusSlots[mode == "sub" ? 2 : 0]);
        return new PreviewSpec(
            string.IsNullOrWhiteSpace(primary) ? parts[0].Mesh : primary!,
            parts,
            mode,
            "",
            part);
    }
}
