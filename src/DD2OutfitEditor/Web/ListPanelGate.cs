using Microsoft.AspNetCore.Components;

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
