namespace DD2OutfitEditor.Core;

/// <summary>
/// 界面上的分类 / 部位文案：硬编码原始值（Tops / Pants …、AM / BD …），不翻译、不加注释。
/// 分类候选框统一按 <see cref="CategoryOrder"/> 的固定顺序排（所有候选框同一套规则）。
/// </summary>
public static class StyleTerms
{
    /// <summary>分类固定顺序（所有候选框 / 装备页签共用）：Tops Pants Helm Facewear Mantle Underwear Backpack（背包补最后）。</summary>
    public static readonly string[] CategoryOrder =
    [
        "Tops", "Pants", "Helm", "Facewear", "Mantle", "Underwear", "Backpack",
    ];

    /// <summary>分类显示 = 硬编码原值。</summary>
    public static string Category(string category) => category;

    /// <summary>部位显示 = 硬编码大写代码（am → AM）。</summary>
    public static string Part(string part) => part.ToUpperInvariant();

    /// <summary>把一批分类按固定顺序排好；不在表里的（如 Backpack）按原顺序补在最后。</summary>
    public static List<string> SortCategories(IEnumerable<string> categories)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in categories)
            if (!string.IsNullOrEmpty(c)) seen.Add(c);
        var list = new List<string>();
        foreach (var c in CategoryOrder)
            if (seen.Remove(c)) list.Add(c);
        foreach (var c in categories)
            if (!string.IsNullOrEmpty(c) && seen.Remove(c)) list.Add(c);
        return list;
    }
}
