using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 一张左栏虚拟列表的窗口状态（行数 / 几何 / 展开行 / 滚动位置 / 视口高）：
/// 窗口计算在 <see cref="VirtualWindow"/>（纯逻辑）；行距、展开行高、上下内边距由面板用 JS 量 DOM 实际值喂进来
/// （CSS 是唯一来源，这里不写像素常量——只有首次量到之前的兜底值）。
/// </summary>
public sealed class VirtualListState
{
    /// <summary>首次 JS 量到真实值之前的兜底（--h-md 24 + --sp-2 6）。</summary>
    public const double FallbackPitch = 30;
    public const double FallbackPad = 6;

    public double Pitch { get; private set; } = FallbackPitch;
    public double PadTop { get; private set; } = FallbackPad;
    public double PadBottom { get; private set; } = FallbackPad;
    public int Count { get; set; }
    public int OpenIndex { get; private set; } = -1;
    public double OpenHeight { get; private set; }
    public double ScrollTop { get; set; }
    public double ViewportHeight { get; private set; }
    public int Overscan { get; set; } = 8;

    public VirtualLayout Layout => new(Pitch, OpenIndex, OpenHeight, PadTop, PadBottom);

    public VirtualListRange Range => VirtualWindow.Compute(Count, Layout, ScrollTop, ViewportHeight, Overscan);

    /// <summary>展开行换行（或收起 = -1）：先按行距占位，等 JS 量到实际高度再修正。</summary>
    public void SetOpen(int openIndex)
    {
        if (openIndex == OpenIndex) return;
        OpenIndex = openIndex;
        OpenHeight = openIndex >= 0 ? Pitch : 0;
    }

    /// <summary>JS 量回当前可视 DOM 的实际尺寸；有变化返回 true（调用方要重画）。</summary>
    public bool ApplyMetrics(double pitch, double openHeight, double padTop, double padBottom)
    {
        var changed = false;
        if (pitch > 0 && Math.Abs(pitch - Pitch) > 0.01) { Pitch = pitch; changed = true; }
        if (padTop >= 0 && Math.Abs(padTop - PadTop) > 0.01) { PadTop = padTop; changed = true; }
        if (padBottom >= 0 && Math.Abs(padBottom - PadBottom) > 0.01) { PadBottom = padBottom; changed = true; }
        // openHeight 只在真有展开行时算数（没有展开行时 JS 量回 0，不覆盖）
        if (OpenIndex >= 0 && openHeight > 0 && Math.Abs(openHeight - OpenHeight) > 0.01)
        {
            OpenHeight = openHeight;
            changed = true;
        }
        return changed;
    }

    /// <summary>滚动回调：更新滚动位置与视口高；可视区间有没有变（要重画就 true）。</summary>
    public bool ApplyScroll(double top, double viewport)
    {
        var before = Range;
        ScrollTop = Math.Max(0, top);
        if (viewport > 0) ViewportHeight = viewport;
        var after = Range;
        return before.Start != after.Start || before.End != after.End;
    }

    /// <summary>把 index 滚进可视区所需的 scrollTop（已经可见 = 当前值）。</summary>
    public double ScrollFor(int index) =>
        VirtualWindow.ScrollToShow(index, Count, Layout, ScrollTop, ViewportHeight);

    /// <summary>行数 / 展开高度变了以后把滚动位置夹回合法范围（不然会停在已经不存在的行上）。</summary>
    public void ClampScroll()
    {
        var max = Math.Max(0, VirtualWindow.TotalHeight(Count, Layout) - ViewportHeight);
        if (ScrollTop > max) ScrollTop = max;
    }
}

/// <summary>JS 量回的当前渲染行尺寸（`__dd2VList.measure` 的返回值；CSS 是唯一来源）。</summary>
public sealed class VirtualMeasure
{
    public double Pitch { get; set; }
    public double Open { get; set; }
    public double PadTop { get; set; }
    public double PadBottom { get; set; }
}
