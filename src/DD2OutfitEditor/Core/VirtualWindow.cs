namespace DD2OutfitEditor.Core;

/// <summary>
/// 左栏虚拟列表的几何参数（纯数据）：行距 <paramref name="Pitch"/>、可选单行展开（<paramref name="OpenIndex"/> + <paramref name="OpenHeight"/>）、
/// 滚动容器上下内边距。行高 / 展开高度 / 内边距的真实来源都是 CSS，由面板用 JS 量 DOM 后喂进来（这里只存数值）。
/// </summary>
public readonly record struct VirtualLayout(
    double Pitch,
    int OpenIndex = -1,
    double OpenHeight = 0,
    double PadTop = 0,
    double PadBottom = 0)
{
    public bool HasOpen(int count) => OpenIndex >= 0 && OpenIndex < count;

    public double HeightOf(int index, int count) =>
        HasOpen(count) && index == OpenIndex ? Math.Max(OpenHeight, 0) : Pitch;
}

/// <summary>一次窗口计算的结果：渲染 [Start, End) 这段行，上/下各垫一个多高的 spacer，以及内容总高。</summary>
public readonly record struct VirtualListRange(int Start, int End, double TopSpacer, double BottomSpacer, double Total)
{
    public int VisibleCount => End - Start;
}

/// <summary>
/// 定高行 + 至多一行展开的虚拟列表窗口计算（纯逻辑、可单测；三张左栏列表共用）。
/// 坐标系：容器滚动内容顶部 = 0；行内容从 <see cref="VirtualLayout.PadTop"/> 之后开始。
/// </summary>
public static class VirtualWindow
{
    /// <summary>第 index 行在滚动内容里的顶部 y（含 PadTop）。</summary>
    public static double OffsetOf(int index, int count, VirtualLayout layout)
    {
        var y = layout.PadTop + index * layout.Pitch;
        if (layout.HasOpen(count) && layout.OpenIndex < index)
            y += Math.Max(layout.OpenHeight, 0) - layout.Pitch;
        return y;
    }

    /// <summary>全部行内容 + 上下内边距的总高度。</summary>
    public static double TotalHeight(int count, VirtualLayout layout)
    {
        var total = Math.Max(layout.PadTop, 0) + Math.Max(layout.PadBottom, 0) + count * layout.Pitch;
        if (layout.HasOpen(count)) total += Math.Max(layout.OpenHeight, 0) - layout.Pitch;
        return Math.Max(total, 0);
    }

    /// <summary>y（滚动内容坐标）落在第几行；越界夹到 0..count-1。</summary>
    public static int IndexAt(double y, int count, VirtualLayout layout)
    {
        if (count <= 0) return 0;
        if (y <= layout.PadTop) return 0;
        var itemY = y - layout.PadTop;
        var itemsHeight = TotalHeight(count, layout) - layout.PadTop - layout.PadBottom;
        if (itemY >= itemsHeight) return count - 1;

        var lo = 0;
        var hi = count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (OffsetOf(mid, count, layout) - layout.PadTop <= itemY) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    public static VirtualListRange Compute(int count, VirtualLayout layout, double scrollTop, double viewportHeight, int overscan = 6)
    {
        if (count <= 0 || layout.Pitch <= 0) return new VirtualListRange(0, 0, 0, 0, 0);

        scrollTop = Math.Max(0, scrollTop);
        var total = TotalHeight(count, layout);
        var topY = scrollTop;
        var bottomY = scrollTop + Math.Max(viewportHeight, 0);

        int start;
        int end;
        if (viewportHeight <= 0)
        {
            // 还没量到视口高（首帧 / 隐藏）：围着 scrollTop 给一屏兜底行数
            start = IndexAt(topY, count, layout);
            start = Math.Max(0, start - overscan);
            end = Math.Min(count, start + overscan * 2 + 1);
        }
        else
        {
            start = IndexAt(topY, count, layout);
            end = IndexAt(Math.Max(topY, bottomY - 1e-6), count, layout) + 1;
            start = Math.Max(0, start - overscan);
            end = Math.Min(count, end + overscan);
        }
        if (end < start) end = start;

        // 容器自身上下内边距（PadTop/PadBottom）由 CSS 的 padding 自己占掉，spacer 只垫「行」的高度
        var top = OffsetOf(start, count, layout) - Math.Max(layout.PadTop, 0);
        var bottom = total - Math.Max(layout.PadBottom, 0) - OffsetOf(end, count, layout);
        return new VirtualListRange(start, end, Math.Max(0, top), Math.Max(0, bottom), total);
    }

    /// <summary>把 index 滚进可视区（已经可见不动）：返回新的 scrollTop。</summary>
    public static double ScrollToShow(int index, int count, VirtualLayout layout, double scrollTop, double viewportHeight)
    {
        if (count <= 0 || index < 0 || index >= count) return Math.Max(0, scrollTop);
        scrollTop = Math.Max(0, scrollTop);
        var top = OffsetOf(index, count, layout);
        var bottom = top + layout.HeightOf(index, count);
        if (top < scrollTop) return top;
        if (viewportHeight > 0 && bottom > scrollTop + viewportHeight) return Math.Max(0, bottom - viewportHeight);
        return scrollTop;
    }
}
