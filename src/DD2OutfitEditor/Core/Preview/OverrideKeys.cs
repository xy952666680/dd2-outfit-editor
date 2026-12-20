namespace DD2OutfitEditor.Core;

/// <summary>
/// 「当前装备」覆盖的键：`分类|部位`（唯一实现）。
/// <para>
/// 为什么必须带分类：`one` 这个部位令牌被 `Helm / Mantle / Facewear / Underwear` 四个分类共用，
/// 只按部位做键时，穿了披风就等于「头盔这一槽也被接管」，槽件被整条跳过
/// （用户报「披风和头盔不能同时穿戴」）。分类为空时退化成 `|部位`，由装配层按部位反查分类。
/// </para>
/// </summary>
public static class OverrideKeys
{
    public static string For(string? category, string part) => (category ?? "") + "|" + part;

    public static (string? Category, string Part) Split(string key)
    {
        var at = key.IndexOf('|');
        if (at < 0) return (null, key);
        var category = key[..at];
        return (string.IsNullOrEmpty(category) ? null : category, key[(at + 1)..]);
    }
}
