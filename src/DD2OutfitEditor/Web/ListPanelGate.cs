using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 三张左栏列表（样式 / 网格 / NPC）共用的显隐与渲染闸门：
/// 常驻挂载、只切 <c>Visible</c>；隐藏面板不重渲染；首轮参数设置不算父组件驱动（首帧必须产出 DOM）。
/// 子类只管自己的数据重算（Rebuild / RebuildFilter），闸门逻辑只有这一份。
/// </summary>
public abstract class ListPanelGate : ComponentBase
{
    /// <summary>显隐切换那一帧必须渲染一次（根的 .lp / .lp.off class 要改）。</summary>
    protected bool _visibilityRender;
    /// <summary>本面板自己要求的重渲染（RequestRender 置位）。</summary>
    protected bool _selfRender;
    /// <summary>父组件（Home）驱动的一次重渲染：参数没变时跳过掉。</summary>
    protected bool _parentRender;
    protected bool _wasVisible;
    /// <summary>首轮参数设置不算「父组件驱动的重渲染」：首帧必须放行（否则首屏不产出 DOM）。</summary>
    protected bool _firstParameters = true;
    protected bool _needAttach;
    protected bool _disposed;

    /// <summary>当前是不是显示的那张（由各面板的 [Parameter] Visible 提供）。</summary>
    protected abstract bool GateVisible { get; }

    protected void InitGate(bool visible)
    {
        _wasVisible = visible;
        _needAttach = visible;
    }

    /// <summary>参数设置时由 OnParametersSet 调：显隐切换（切回显示跑 onBecameVisible）或记一次父组件驱动渲染。</summary>
    protected void BeginParametersSet(bool visible, Action onBecameVisible)
    {
        if (visible != _wasVisible)
        {
            _visibilityRender = true;
            if (visible)
            {
                onBecameVisible();
                _needAttach = true;
            }
        }
        else if (!_firstParameters)
        {
            _parentRender = true;
        }
        _firstParameters = false;
        _wasVisible = visible;
    }

    /// <summary>本面板自己要求的一次重渲染（事件回调 / 数据变化）；和父组件驱动的渲染分开记，别被吞掉。</summary>
    protected void RequestRender()
    {
        _selfRender = true;
        StateHasChanged();
    }

    /// <summary>统一虚拟列表窗口（三张列表共用一份基类字段；行距/展开行高/内边距由 JS 量当前 DOM）。</summary>
    protected readonly VirtualListState _vlist = new();
    protected ElementReference _listRef;

    /// <summary>虚拟列表滚动回写：滚动位置记进查询状态（跨重建恢复）+ 窗口；可视区间变了才需重画。</summary>
    protected bool ApplyScroll(ListQueryState view, double top, double height)
    {
        view.ScrollTop = Math.Max(0, top);
        return _vlist.ApplyScroll(top, height);
    }

    protected static string Px(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    /// <summary>虚拟列表接管：建 DotNetObjectReference 并 attach；keyboard=true 时接管键盘 ↑/↓ 委托，否则摘掉上一张列表的委托。</summary>
    protected async Task<DotNetObjectReference<TSelf>> AttachVirtualAsync<TSelf>(IJSRuntime js, ElementReference listRef,
        DotNetObjectReference<TSelf>? selfRef, TSelf self, bool keyboard) where TSelf : class
    {
        selfRef ??= DotNetObjectReference.Create(self);
        await js.InvokeVoidAsync("__dd2VList.attach", listRef, selfRef, _vlist.ScrollTop);
        if (keyboard) await js.InvokeVoidAsync("__dd2Keys.attach", "list", selfRef);
        else await js.InvokeVoidAsync("__dd2Keys.detach", "list");
        return selfRef;
    }

    /// <summary>量当前渲染出来的行距 / 展开行高 / 内边距（CSS 是唯一来源），变了就返回 true（调用方 RequestRender）。</summary>
    protected async Task<bool> MeasureVirtualAsync(IJSRuntime js, string rowSelector, string? openSelector)
    {
        var m = await js.InvokeAsync<VirtualMeasure>("__dd2VList.measure", rowSelector, openSelector);
        return _vlist.ApplyMetrics(m.Pitch, m.Open, m.PadTop, m.PadBottom);
    }

    /// <summary>把某一可见行下标滚进可视区（不在当前切片里先按窗口偏移滚过去，否则 revealSel 拉到可视区）。</summary>
    protected async Task RevealIndexAsync(IJSRuntime js, int index, string selector)
    {
        var range = _vlist.Range;
        if (index < range.Start || index >= range.End)
            await js.InvokeVoidAsync("__dd2VList.scrollTo", _vlist.ScrollFor(index));
        else
            await js.InvokeVoidAsync("__dd2List.revealSel", selector);
    }

    /// <summary>把当前展开行 / 选中行拉回可视区（openIndex 不在切片里先滚到展开行）。</summary>
    protected async Task RevealOpenAsync(IJSRuntime js, string selector)
    {
        var range = _vlist.Range;
        var open = _vlist.OpenIndex;
        if (open >= 0 && (open < range.Start || open >= range.End))
            await js.InvokeVoidAsync("__dd2VList.scrollTo", _vlist.ScrollFor(open));
        else if (open >= 0)
            await js.InvokeVoidAsync("__dd2List.revealSel", selector);
    }

    /// <summary>清理：摘掉虚拟列表滚动监听 / 键盘委托（keyboard=true 时）并释放 DotNetObjectReference。</summary>
    protected static void DetachVirtual(IJSRuntime js, IDisposable? selfRef, bool keyboard)
    {
        try { _ = js.InvokeVoidAsync("__dd2VList.detach"); } catch (JSDisconnectedException) { } catch (JSException) { }
        if (keyboard)
        {
            try { _ = js.InvokeVoidAsync("__dd2Keys.detach", "list"); } catch (JSDisconnectedException) { } catch (JSException) { }
        }
        selfRef?.Dispose();
    }

    protected override bool ShouldRender()
    {
        if (_visibilityRender)
        {
            _visibilityRender = false;
            _selfRender = false;
            _parentRender = false;
            return true;      // 显隐切换这一帧必须画（根的 .off class 要变）
        }
        if (!GateVisible)
        {
            _selfRender = false;
            _parentRender = false;
            return false;
        }
        if (_selfRender)
        {
            _selfRender = false;
            _parentRender = false;
            return true;
        }
        if (_parentRender)
        {
            _parentRender = false;
            return false;
        }
        return true;          // 框架（事件回调结束后的自动渲染）只走这里
    }
}
