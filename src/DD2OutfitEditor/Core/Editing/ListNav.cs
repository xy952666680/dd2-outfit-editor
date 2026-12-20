namespace DD2OutfitEditor.Core;

/// <summary>
/// 样式列表的键盘导航（↑/↓ 移动一格）。只有这里算「下一个该选谁」——
/// 组件只把「按了哪个键」交进来，自己不数下标、也不另写一套到头的判定。
/// </summary>
public static class ListNav
{
    /// <summary>没有选中项（列表还没选过东西）。</summary>
    public const int None = -1;

    /// <summary>
    /// 在**当前筛选后的行**里移动一格。<br/>
    /// 到顶 / 到底**停住不循环**（按 ↑ 停在第一条、按 ↓ 停在最后一条）；
    /// 没有当前项时从两端进：↓ 落第一条、↑ 落最后一条（一次按键就有东西可看）。
    /// </summary>
    /// <param name="current">当前选中行在筛选后列表里的下标；没选给 <see cref="None"/>。</param>
    /// <param name="count">筛选后的行数。</param>
    /// <param name="delta">-1 = 上一条，+1 = 下一条（其它值按符号取）。</param>
    /// <returns>该选中的下标；空列表回 <see cref="None"/>。</returns>
    public static int Step(int current, int count, int delta)
    {
        if (count <= 0) return None;
        var down = delta >= 0;
        if (current < 0 || current >= count) return down ? 0 : count - 1;

        var next = current + (down ? 1 : -1);
        if (next < 0) return 0;
        if (next >= count) return count - 1;
        return next;
    }
}
