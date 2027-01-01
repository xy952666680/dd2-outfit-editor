using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 体型滑块的**薄视图**（Phase 3C）：真值归 <see cref="AppState"/> 的 Body 切片（`AppState.Body.cs`）。
/// 拖动 <see cref="Set"/> 只改值 + Revision、不提交；切换型改动走 AppState 一次提交 Body（<see cref="Changed"/> 由提交统一通知）。
/// </summary>
public sealed class BodyShapeState : IDisposable
{
    private readonly AppState _app;
    private bool _disposed;

    public BodyShapeState(AppState app)
    {
        _app = app;
        _app.BodyView = this;
    }

    /// <summary>需要网关重新推一次预览时触发（在 UI 线程调；来自 AppState Body 提交）。</summary>
    public event Action? Changed;

    internal void NotifyChanged() => Changed?.Invoke();

    public long Revision => _app.BodyRevision;

    public double Get(bool npcMode, string gender, BodySliderDef slider) => _app.BodyGet(npcMode, gender, slider);

    /// <summary>滑块拖动 / 数值框：只改值（顺带递增 Revision），不提交 / 不发 Changed。</summary>
    public void Set(bool npcMode, string gender, string key, double value) => _app.BodySet(npcMode, gender, key, value);

    /// <summary>体型一步开始（拍操作前快照，归状态机 Body 切片）；不提交。</summary>
    public void BeginStep(bool npcMode, string gender) => _app.BodyBeginStep(npcMode, gender);

    /// <summary>体型一步收尾（NPC编辑 下记一步草稿历史）；清掉开始快照。</summary>
    public void CommitStep(bool npcMode, string gender) => _app.BodyEndStep(npcMode, gender);

    /// <summary>丢弃进行中的一步快照（换 NPC / 切模式 / 重置 / 载入身形时）。</summary>
    public void CancelStep() => _app.BodyCancelStep();

    public Dictionary<string, double> Snapshot(bool npcMode, string gender, IReadOnlyDictionary<string, double>? overrideUi = null) =>
        _app.BodySnapshot(npcMode, gender, overrideUi);

    public void Copy(bool npcMode, string gender, IReadOnlyDictionary<string, double> body) => _app.BodyCopy(npcMode, gender, body);
    public void Reset(bool npcMode, string gender) => _app.BodyReset(npcMode, gender);
    public bool SyncNpcSelection(uint npcId, int appearanceIndex, string? gender, IReadOnlyDictionary<string, double>? uiValues) =>
        _app.BodySyncNpcSelection(npcId, appearanceIndex, gender, uiValues);
    public void ClearNpcTracking() => _app.BodyClearNpcTracking();
    public bool ApplyNpcBodyDraft(uint npcId, int appearanceIndex, IReadOnlyDictionary<string, double> body) =>
        _app.BodyApplyNpcBodyDraft(npcId, appearanceIndex, body);
    public void ClearNpc() => _app.BodyClearNpc();
    public void RequestPreviewRefresh() => _app.BodyRequestPreviewRefresh();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(_app.BodyView, this)) _app.BodyView = null;
    }
}
