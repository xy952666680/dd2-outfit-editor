namespace DD2OutfitEditor.Core;

/// <summary>
/// 自绘下拉（<c>UiSelect</c>）的键盘导航：关着时 ↑/↓ 直接切到相邻可选项，只有这里算「下一个是谁」——
/// 组件只把「按了哪个键」交进来，自己不数下标、也不另写一套跳过禁用 / 到界的判定。
/// </summary>
public static class SelectNav
{
    /// <summary>没有可去项（空候选 / 到界停住 / 全是禁用项）。</summary>
    public const int None = -1;

    /// <summary>
    /// 在候选里找 <paramref name="current"/> 的相邻**可选项**。<br/>
    /// 跳过 <c>Disabled</c>；到界**停住不循环**（往下到头回 <see cref="None"/>，往上同理）；
    /// <paramref name="current"/> 不在候选里（含 null / 空串对不上任何一项）时从两端进：↓ 落第一个可选项、↑ 落最后一个可选项。
    /// </summary>
    /// <param name="options">候选（顺序即下拉里的顺序）。</param>
    /// <param name="current">当前值；null 当空串（与 <c>LabelOf(null)</c> 同口径）。</param>
    /// <param name="delta">-1 = 上一项，+1 = 下一项（其它值按符号取）。</param>
    /// <returns>该切到的下标；没有可去项回 <see cref="None"/>。</returns>
    public static int Step(IReadOnlyList<(string Value, bool Disabled)> options, string? current, int delta)
    {
        if (options.Count == 0) return None;
        var down = delta >= 0;
        var key = current ?? "";

        var index = -1;
        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].Value, key, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            if (down)
            {
                for (var i = 0; i < options.Count; i++)
                    if (!options[i].Disabled) return i;
                return None;
            }
            for (var i = options.Count - 1; i >= 0; i--)
                if (!options[i].Disabled) return i;
            return None;
        }

        for (var i = index + (down ? 1 : -1); i >= 0 && i < options.Count; i += down ? 1 : -1)
            if (!options[i].Disabled) return i;
        return None;
    }
}
