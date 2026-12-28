using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 左栏统一虚拟列表（Core/VirtualWindow）：定高行 + 至多一行展开 ----
    private static void VirtualWindowTests()
    {
        // 全部收起：行距 30、上下内边距 6
        var flat = new VirtualLayout(30, PadTop: 6, PadBottom: 6);
        Eq("vwin.total.flat", 3012d, VirtualWindow.TotalHeight(100, flat));
        var r0 = VirtualWindow.Compute(100, flat, scrollTop: 0, viewportHeight: 300, overscan: 0);
        Eq("vwin.flat.start", 0, r0.Start);
        Eq("vwin.flat.end", 10, r0.End);
        Eq("vwin.flat.top", 0d, r0.TopSpacer);
        Eq("vwin.flat.bottom", 2700d, r0.BottomSpacer);
        // spacer 拼起来 + CSS padding(6+6) == 总高（DOM 高度对账）
        Eq("vwin.flat.sum", 3012d, r0.TopSpacer + (r0.End - r0.Start) * flat.Pitch + r0.BottomSpacer + 12);

        // 第 3 行展开 120 高：偏移跳变 90、总高 690
        var opened = new VirtualLayout(30, OpenIndex: 3, OpenHeight: 120);
        Eq("vwin.open.total", 690d, VirtualWindow.TotalHeight(20, opened));
        Eq("vwin.open.offset0", 0d, VirtualWindow.OffsetOf(0, 20, opened));
        Eq("vwin.open.offset3", 90d, VirtualWindow.OffsetOf(3, 20, opened));
        Eq("vwin.open.offset4", 210d, VirtualWindow.OffsetOf(4, 20, opened));
        Eq("vwin.open.indexAt-before", 2, VirtualWindow.IndexAt(89d, 20, opened));
        Eq("vwin.open.indexAt-inside", 3, VirtualWindow.IndexAt(150d, 20, opened));
        Eq("vwin.open.indexAt-after", 4, VirtualWindow.IndexAt(210d, 20, opened));
        Eq("vwin.open.indexAt-clamp", 19, VirtualWindow.IndexAt(99999d, 20, opened));
        Eq("vwin.open.indexAt-lowclamp", 0, VirtualWindow.IndexAt(-50d, 20, opened));

        // 窗口：滚动到展开行中间 → 切片包含展开行、高度账对得上
        var r1 = VirtualWindow.Compute(20, opened, scrollTop: 110, viewportHeight: 100, overscan: 0);
        Eq("vwin.open.start", 3, r1.Start);
        Eq("vwin.open.end", 4, r1.End);
        Eq("vwin.open.top", 90d, r1.TopSpacer);
        Eq("vwin.open.bottom", 480d, r1.BottomSpacer);
        Eq("vwin.open.sum", 690d, r1.TopSpacer + opened.HeightOf(3, 20) + r1.BottomSpacer);

        // 展开行在末尾也不越界（总高 6 + 150 + 60 + 6 = 222）
        var tail = new VirtualLayout(30, OpenIndex: 4, OpenHeight: 90, PadTop: 6, PadBottom: 6);
        Eq("vwin.tail.total", 222d, VirtualWindow.TotalHeight(5, tail));
        Eq("vwin.tail.offset", 126d, VirtualWindow.OffsetOf(4, 5, tail));
        var r2 = VirtualWindow.Compute(5, tail, scrollTop: 0, viewportHeight: 300, overscan: 0);
        Eq("vwin.tail.start", 0, r2.Start);
        Eq("vwin.tail.end", 5, r2.End);
        Eq("vwin.tail.bottom", 0d, r2.BottomSpacer);
        Eq("vwin.tail.sum", 222d, r2.TopSpacer + 4 * 30 + 90 + r2.BottomSpacer + 12);

        // overscan + 越界滚动夹在最后一行
        var r3 = VirtualWindow.Compute(100, flat, scrollTop: 3000, viewportHeight: 300, overscan: 5);
        Eq("vwin.edge.start", 94, r3.Start);
        Eq("vwin.edge.end", 100, r3.End);
        Eq("vwin.edge.bottom", 0d, r3.BottomSpacer);

        // 还没量到视口高（首帧 / 隐藏）：围着 scrollTop 给一屏兜底行数
        var r4 = VirtualWindow.Compute(100, flat, scrollTop: 0, viewportHeight: 0, overscan: 5);
        Eq("vwin.fallback.end", 11, r4.End);

        // 把行滚进可视区：上面挡住 → 对齐行顶；下面挡住 → 对齐行底；已经可见 → 不动
        Eq("vwin.scroll.show-top", 210d,
            VirtualWindow.ScrollToShow(4, 20, opened, scrollTop: 250, viewportHeight: 100));
        Eq("vwin.scroll.show-bottom", 320d,
            VirtualWindow.ScrollToShow(10, 20, opened, scrollTop: 0, viewportHeight: 100));
        Eq("vwin.scroll.show-visible", 0d,
            VirtualWindow.ScrollToShow(1, 20, opened, scrollTop: 0, viewportHeight: 100));
        Eq("vwin.scroll.show-open", 110d,
            VirtualWindow.ScrollToShow(3, 20, opened, scrollTop: 0, viewportHeight: 100));

        // 空列表 / 非法行距：不炸、给空窗口
        var empty = VirtualWindow.Compute(0, flat, 0, 300);
        Eq("vwin.empty", 0, empty.End - empty.Start);

        // VirtualListState：展开行先按行距占位，量到真实高度后修正；行数变少把 scrollTop 夹回来
        var st = new VirtualListState();
        st.Count = 200;
        st.SetOpen(3);
        Eq("vliststate.open-placeholder", VirtualListState.FallbackPitch, st.OpenHeight);
        Check("vliststate.metrics-changed", st.ApplyMetrics(30, 120, 6, 6));
        Eq("vliststate.open-height", 120d, st.OpenHeight);
        Check("vliststate.metrics-same", !st.ApplyMetrics(30, 120, 6, 6));          // 量到没变：不重画
        Check("vliststate.metrics-open-changed", st.ApplyMetrics(30, 150, 6, 6));   // 展开行内容变高：要重画
        st.ApplyScroll(5000, 300);
        st.Count = 10;
        st.ClampScroll();
        Check("vliststate.clamp", st.ScrollTop <= VirtualWindow.TotalHeight(10, st.Layout), $"scroll={st.ScrollTop}");
    }
}
