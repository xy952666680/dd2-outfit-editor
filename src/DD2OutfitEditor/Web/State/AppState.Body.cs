using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// AppState 的 Body 切片（Phase 3C）：体型滑块真值（模拟 / NPC编辑 × 男女，全部滑块按目录中性值补齐）、
/// Npc 体型跟踪（npcId / 外观 / 性别）与 Revision。拖动（<see cref="BodySet"/>）只改值 + 递增 Revision、
/// **不提交 / 不发事件**（3D 由面板直连 `setBodyValue` 跟手）；切换型改动（载入 NPC 身形 / 还原 / 重置 / 对照）
/// 走 <see cref="PublishBody"/> 一次提交 `AppChange.Body`；NpcDoc 内同步体型用 NoPublish 变体，由 NpcDoc 同一次提交带 Body。
/// </summary>
public sealed partial class AppState
{
    private readonly Dictionary<string, Dictionary<string, double>> _bodySim = new(StringComparer.Ordinal)
    {
        ["M"] = new(StringComparer.Ordinal),
        ["F"] = new(StringComparer.Ordinal),
    };
    private readonly Dictionary<string, Dictionary<string, double>> _bodyNpc = new(StringComparer.Ordinal)
    {
        ["M"] = new(StringComparer.Ordinal),
        ["F"] = new(StringComparer.Ordinal),
    };
    private uint _bodyNpcId;
    private int _bodyNpcAppearance = -1;
    private string? _bodyNpcGender;
    private long _bodyRevision;
    private bool _pendingBodyChanged;

    internal BodyShapeState? BodyView;

    private void InitBodyState()
    {
        foreach (var map in _bodySim.Values.Concat(_bodyNpc.Values))
            foreach (var slider in BodySliderCatalog.Sliders)
                map[slider.Key] = slider.Neutral;
    }

    public long BodyRevision => Volatile.Read(ref _bodyRevision);

    public BodyDocSnapshot BodyDoc
    {
        get
        {
            lock (_gate)
                return new BodyDocSnapshot(_bodyRevision, _bodyNpcId, _bodyNpcAppearance, _bodyNpcGender);
        }
    }

    private Dictionary<string, double> BodyMap(bool npcMode, string gender) =>
        (npcMode ? _bodyNpc : _bodySim)[gender is "M" or "F" ? gender : "F"];

    public double BodyGet(bool npcMode, string gender, BodySliderDef slider)
    {
        lock (_gate)
        {
            var map = BodyMap(npcMode, gender);
            return map.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
        }
    }

    /// <summary>滑块拖动 / 数值框：只改值 + Revision，不提交（高频拖动走直连，不进全局广播）。</summary>
    public void BodySet(bool npcMode, string gender, string key, double value)
    {
        lock (_gate) BodyMap(npcMode, gender)[key] = value;
        Interlocked.Increment(ref _bodyRevision);
    }

    public Dictionary<string, double> BodySnapshot(bool npcMode, string gender, IReadOnlyDictionary<string, double>? overrideUi = null)
    {
        lock (_gate)
        {
            var map = BodyMap(npcMode, gender);
            var snap = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var slider in BodySliderCatalog.Sliders)
            {
                var source = overrideUi ?? map;
                snap[slider.Key] = source.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
            }
            return snap;
        }
    }

    /// <summary>撤销 / 重做 / 恢复体型那一步：写回当前模式 / 性别那套 → 一次提交 Body。</summary>
    public void BodyCopy(bool npcMode, string gender, IReadOnlyDictionary<string, double> body)
    {
        lock (_gate)
        {
            var dst = BodyMap(npcMode, gender);
            foreach (var slider in BodySliderCatalog.Sliders)
                dst[slider.Key] = body.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
            Interlocked.Increment(ref _bodyRevision);
        }
        Commit(AppChange.Body, nameof(BodyCopy));
    }

    /// <summary>重置当前模式 / 性别那套为中性值 → 一次提交 Body。</summary>
    public void BodyReset(bool npcMode, string gender)
    {
        lock (_gate)
        {
            var dst = BodyMap(npcMode, gender);
            foreach (var slider in BodySliderCatalog.Sliders)
                dst[slider.Key] = slider.Neutral;
            Interlocked.Increment(ref _bodyRevision);
        }
        Commit(AppChange.Body, nameof(BodyReset));
    }

    /// <summary>NPC 身形载入跟踪：同一 NPC 同一外观不重复载入（返回 false）；换了且能载入发一次 Body 提交。</summary>
    public bool BodySyncNpcSelection(uint npcId, int appearanceIndex, string? gender, IReadOnlyDictionary<string, double>? uiValues)
    {
        var changed = false;
        lock (_gate)
        {
            if (npcId == _bodyNpcId && appearanceIndex == _bodyNpcAppearance) return false;
            _bodyNpcId = npcId;
            _bodyNpcAppearance = appearanceIndex;
            _bodyNpcGender = gender is "M" or "F" ? gender : null;
            if (gender is "M" or "F" && uiValues != null)
            {
                var dst = _bodyNpc[gender];
                dst.Clear();
                foreach (var slider in BodySliderCatalog.Sliders)
                    dst[slider.Key] = uiValues.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
                Interlocked.Increment(ref _bodyRevision);
                changed = true;
            }
        }
        if (changed) Commit(AppChange.Body, nameof(BodySyncNpcSelection));
        return changed;
    }

    public void BodyClearNpcTracking()
    {
        lock (_gate)
        {
            _bodyNpcId = 0;
            _bodyNpcAppearance = -1;
            _bodyNpcGender = null;
        }
    }

    /// <summary>清掉 NPC 体型态（两性别都回中性值）并清跟踪；有改值才提交 Body。</summary>
    public void BodyClearNpc()
    {
        var changed = false;
        lock (_gate)
        {
            _bodyNpcId = 0;
            _bodyNpcAppearance = -1;
            _bodyNpcGender = null;
            foreach (var map in _bodyNpc.Values)
                foreach (var slider in BodySliderCatalog.Sliders)
                {
                    var current = map.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
                    if (Math.Abs(current - slider.Neutral) <= 1e-9) continue;
                    map[slider.Key] = slider.Neutral;
                    changed = true;
                }
            if (changed) Interlocked.Increment(ref _bodyRevision);
        }
        if (changed) Commit(AppChange.Body, nameof(BodyClearNpc));
    }

    /// <summary>撤销 / 重做 / 体型克隆把当前选中 NPC 外观的体型草稿改了：仍是当前展示的 NPC/外观才写，成功提交 Body。</summary>
    public bool BodyApplyNpcBodyDraft(uint npcId, int appearanceIndex, IReadOnlyDictionary<string, double> body)
    {
        if (!BodyApplyNpcBodyDraftNoPublish(npcId, appearanceIndex, body)) return false;
        lock (_gate) _pendingBodyChanged = false;
        Commit(AppChange.Body, nameof(BodyApplyNpcBodyDraft));
        return true;
    }

    private bool BodyApplyNpcBodyDraftNoPublish(uint npcId, int appearanceIndex, IReadOnlyDictionary<string, double> body)
    {
        lock (_gate)
        {
            var gender = _bodyNpcGender;
            if (npcId != _bodyNpcId || appearanceIndex != _bodyNpcAppearance || gender is not ("M" or "F")) return false;
            var dst = _bodyNpc[gender];
            foreach (var slider in BodySliderCatalog.Sliders)
                dst[slider.Key] = body.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
            Interlocked.Increment(ref _bodyRevision);
            _pendingBodyChanged = true;
            return true;
        }
    }

    private void BodyRequestPreviewRefreshNoPublish()
    {
        Interlocked.Increment(ref _bodyRevision);
        _pendingBodyChanged = true;
    }

    /// <summary>非数值型的体型预览变化（NPC「对照」开关等）：Revision 递增 + 一次提交 Body。</summary>
    public void BodyRequestPreviewRefresh()
    {
        Interlocked.Increment(ref _bodyRevision);
        Commit(AppChange.Body, nameof(BodyRequestPreviewRefresh));
    }

    // NpcDoc 切片内调用的别名：只改数据 + 记 pending，提交由 NpcDoc 的 PublishNpc 统一带 Body 位
    private bool ApplyNpcBodyDraftFromNpcDoc(uint npcId, int appearanceIndex, IReadOnlyDictionary<string, double> body) =>
        BodyApplyNpcBodyDraftNoPublish(npcId, appearanceIndex, body);

    private void RequestPreviewRefreshFromNpcDoc() => BodyRequestPreviewRefreshNoPublish();

    // ── 体型一步的「操作前快照」（原 MannequinPanel._bodyStepBefore，归 Body 切片）─────────
    private Dictionary<string, double>? _bodyStepBefore;

    /// <summary>体型一步开始（拖动 input / 数值框提交）：还没拍过才拍当前整份值（拖动中多格 input 复用同一份）；不提交。</summary>
    public void BodyBeginStep(bool npcMode, string gender)
    {
        lock (_gate)
        {
            if (_bodyStepBefore != null) return;
            _bodyStepBefore = BodySnapshot(npcMode, gender);
        }
    }

    /// <summary>体型一步收尾：值真的变了且 NPC编辑 下选中了 NPC → 记一步草稿历史（模拟不记步）；清掉开始快照。</summary>
    public void BodyEndStep(bool npcMode, string gender)
    {
        Dictionary<string, double>? before;
        lock (_gate)
        {
            before = _bodyStepBefore;
            _bodyStepBefore = null;
        }
        if (before == null || !npcMode || _selectedId == 0) return;
        RecordBodyStep(before, BodySnapshot(npcMode, gender));
    }

    /// <summary>丢弃进行中的体型一步快照（换 NPC / 切模式 / 重置 / 撤销 / 载入身形时）。</summary>
    public void BodyCancelStep()
    {
        lock (_gate) _bodyStepBefore = null;
    }
}
