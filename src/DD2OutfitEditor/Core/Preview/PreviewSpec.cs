namespace DD2OutfitEditor.Core;

/// <summary>
/// 当前装备里的一块网格（一条 = 一个部位的主件 + 它的子件）。
/// 掩码挂在 part 上、**一律取自槽位数据**：正在改的那一部位带编辑中的值，其余带各自的 `PartsEnable`；
/// 槽位没有就留空（= 不过滤），不再用 "U" 占位。
/// </summary>
/// <param name="Category">
/// 这一条属于哪个一级分类（Tops / Pants / Helm / Mantle / Facewear / Underwear）。
/// **必须带**：`one` 这个部位令牌被 Helm / Mantle / Facewear / Underwear 四个分类共用，
/// 只按 `Part` 做键会把「覆盖了披风」错当成「覆盖了头盔」，四类里只要有一个被接管，
/// 其余的槽件就一起被跳过（用户报「披风和头盔不能同时穿戴」）。
/// </param>
public sealed record PreviewPart(
    string Mesh,
    string? Material,
    string? SubMesh = null,
    string? SubMaterial = null,
    string? Part = null,
    string Mask = "",
    string Mode = "main",
    string? Category = null,
    /// <summary>
    /// 子网格的启用掩码（槽位 5 = `SubPartsEnable`）。子网格在主件之外单独门控：
    /// 主件 mask 是 `PartsEnable`，子件是 `SubPartsEnable`（实测 `Pants_007` 的 lg 子件只有 bit 33），
    /// 两者混用就会出现「同一件装备当当前装备时多云转晴、当槽件时缺胳膊少腿」。null = 退回 <paramref name="Mask"/>。
    /// </summary>
    string? SubMask = null,
    /// <summary>所属样式名（样式/网格编辑的「当前装备」带它：3D 高亮按 style 精确收窄到当前项，别把同 gid 的其它衣服也点亮）。</summary>
    string? Style = null);

/// <summary>
/// 「当前装备」——3D 里到底画什么：**一组网格 + 每件自己的掩码 + 焦点标记**。
/// <para>
/// 一份数据，两条策略各自算：
/// 编辑页 = 整行全部位（`Parts`）+ `Focus` = 当前编辑的部位（假人关时岛只画它）；
/// 批量页 = 当前焦点那一份（组件 1 条 / 装备全部位），`Focus` 为空（岛照发什么画什么）。
/// </para>
/// <para>
/// 岛只按数据画：有 `Focus` 且假人关 → 只画焦点件；假人开着且假人 payload 覆盖这组网格 → 穿上；
/// 其余照 `Parts` 浮空画。C# 不判断「画单件还是整件」，也不把装备拆成两份数据。
/// </para>
/// </summary>
public sealed record PreviewSpec(
    string Name,
    IReadOnlyList<PreviewPart> Parts,
    string Mode,
    string Badge,
    string? Focus = null)
{
    public string? Material => Parts.Count > 0 ? Parts[0].Material : null;
}

/// <summary>
/// 主件 / 子件这一对的取法（**唯一一份判定**，编辑页与批量共用）。
/// 子件格与主件格同名 = 同一块网格，不叠第二份（全表 1016 条子件槽里有 3 条是这样的槽位）。
/// 只判「子件要不要画」，不参与掩码、不参与换法（那是 `MaskView` 与 `BatchReplace.Resolve` 的事）。
/// </summary>
public static class PreviewPair
{
    public static string? Sub(string? sub, string? main) =>
        string.IsNullOrWhiteSpace(sub) || string.Equals(sub, main, StringComparison.Ordinal) ? null : sub;
}