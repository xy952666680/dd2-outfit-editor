using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 一次推送的「显示态键」：决定 3D 要不要重新取景的那几个事实。
/// 假人本体显示中 → 只有 <see cref="BodyVisible"/>；隐藏态 → 加上可见单件签名（focus + 可见 current 网格名/部位/主子）。
/// 掩码与材质不在键里：数据编辑不动镜头。
/// </summary>
public sealed record PreviewDisplayKey(bool BodyVisible, string HiddenContentKey)
{
    public static PreviewDisplayKey FromPayload(MannequinPayload payload)
    {
        if (payload.Visible) return new PreviewDisplayKey(true, "");
        var names = payload.Meshes
            .Where(m => string.Equals(m.Source, "current", StringComparison.Ordinal) && m.Visible)
            .Select(m => $"{m.Name}:{m.Part ?? ""}:{(m.Sub ? 1 : 0)}")
            .OrderBy(s => s, StringComparer.Ordinal);
        return new PreviewDisplayKey(false, (payload.Focus ?? "") + "#" + string.Join('|', names));
    }
}

/// <summary>
/// 3D 取景指令的唯一状态机（C# 侧；岛里不再记 framedKind / framedBody / framedContent）：
/// <list type="bullet">
/// <item>显示态键变了 → 本次推送下发 <c>frame = true</c>（岛 frameAll(true)），并置「待框成」。</item>
/// <item>岛回报 framed=false（全隐藏 / 包围盒空）→ 待框成保留，下一次推送继续带 <c>frame = true</c>。</item>
/// <item>岛回报 framed=true → 记下本次框成的键，清待框成。</item>
/// <item>键没变且没有待框成 → 不下发（数据变化不动镜头；用户手势 / 复位仍由 JS 直连）。</item>
/// </list>
/// 换数据代次 / 清缓存（岛被切到空场景）时调用 <see cref="Reset"/>。
/// </summary>
public sealed class PreviewFrameState
{
    private string? _framedKey;
    private string? _requestedKey;
    private bool _pending;

    /// <summary>本次实际推送前调用：返回是否下发 frame 指令。</summary>
    public bool ShouldFrame(PreviewDisplayKey key)
    {
        var text = (key.BodyVisible ? "1" : "0") + "\u001f" + key.HiddenContentKey;
        if (!_pending && string.Equals(_framedKey, text, StringComparison.Ordinal)) return false;
        _pending = true;
        _requestedKey = text;
        return true;
    }

    /// <summary>岛 show 返回后调用：只有框成（ok 且 framed）才记账清待框成；失败保留待框成。</summary>
    public void OnResult(bool framed)
    {
        if (!_pending || !framed) return;
        _framedKey = _requestedKey;
        _pending = false;
    }

    /// <summary>岛被清屏 / 切到空场景 / 换缓存代次：之前框成的状态作废，下一次有内容必须重新取景。</summary>
    public void Reset()
    {
        _framedKey = null;
        _requestedKey = null;
        _pending = false;
    }

    public bool Pending => _pending;
}
