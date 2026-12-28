namespace DD2OutfitEditor.Core;

/// <summary>
/// 网格修改页（`FileEdit`）的「当前装备」策略（纯函数）。
/// <para>
/// 只画**绑定的那一张网格**：`Parts` 只有一条（`Category|Part` 取自 `MeshEditTarget`），
/// `Focus` = 它的部位。假人的着装不在本 spec 里（来自假人槽位），开假人时照画、
/// 关假人时随 mannequin 源一起隐藏，正好只剩这张网格。
/// </para>
/// <para>
/// 材质与掩码：有样式上下文（`row` + 部位槽位）时取该槽位本侧（主件槽 1 / 子件槽 3）的皮肤与
/// 本侧掩码（槽 4 / 槽 5）；没有上下文（网格列表直接点进来）时材质用 `fallbackMaterial`、
/// 掩码留空（全 gid 可见）。
/// </para>
/// </summary>
public static class FileEditPreview
{
    public static PreviewSpec? Build(
        string? mesh,
        string? part,
        bool sub,
        StyleRow? row,
        string? fallbackMaterial,
        Func<string, string?> nameOf)
    {
        if (string.IsNullOrWhiteSpace(mesh)) return null;

        var info = MeshCatalog.SplitName(mesh);
        var category = row?.Category ?? info.Category;
        var partKey = ResolvePart(part, row, info.Part);

        var material = fallbackMaterial;
        var mask = "";
        if (row != null && row.Parts.TryGetValue(partKey, out var slots))
        {
            material = nameOf(slots[sub ? 3 : 1]);
            mask = sub ? slots.SubPartsEnable : slots.PartsEnable;
        }

        var previewPart = new PreviewPart(mesh, material, Part: partKey, Mask: mask,
            Mode: "main", Category: category, Style: row?.Style);
        return new PreviewSpec(mesh, [previewPart], "main", "", partKey);
    }

    private static string ResolvePart(string? part, StyleRow? row, string fromMesh)
    {
        if (!string.IsNullOrEmpty(part) && !string.Equals(part, "other", StringComparison.Ordinal))
        {
            if (row == null || row.Parts.ContainsKey(part)) return part!;
        }
        if (!string.IsNullOrEmpty(fromMesh)) return fromMesh;
        if (row != null)
        {
            foreach (var (key, slots) in row.Parts)
            {
                if (!PartSlots.IsEmpty(slots[0]) || !PartSlots.IsEmpty(slots[2])) return key;
            }
            if (row.Parts.Count > 0) return row.Parts.Keys.First();
        }
        return "one";
    }
}