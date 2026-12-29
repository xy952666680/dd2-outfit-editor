using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 体型滑块的 C# 真值（唯一存储）：模拟 / NPC编辑 两份 × 男女两套，全部滑块按目录中性值补齐。
/// 以前这些字段私藏在 MannequinPanel，ViewerPanel 的预览网关拿不到 → 体型只能由面板直接调 JS（__dd2Island.applyBodyValues），
/// 于是换装备时先生效体型、后换装备两段变；现在 ViewerPanel 每次推送从这份状态取 Snapshot() 一起交给岛，同帧换场。
/// 拖动滑块（Set）不发 Changed（3D 由面板直连 setBodyValue 跟手）；切换型改动（载入 NPC 身形 / 还原 / 重置 / 对照）发 Changed 让网关推一次。
/// </summary>
public sealed class BodyShapeState
{
    private readonly Dictionary<string, Dictionary<string, double>> _sim = new(StringComparer.Ordinal)
    {
        ["M"] = new(StringComparer.Ordinal),
        ["F"] = new(StringComparer.Ordinal),
    };
    private readonly Dictionary<string, Dictionary<string, double>> _npc = new(StringComparer.Ordinal)
    {
        ["M"] = new(StringComparer.Ordinal),
        ["F"] = new(StringComparer.Ordinal),
    };
    private uint _npcId;
    private int _npcAppearance = -1;
    private string? _npcGender;
    private long _revision;

    /// <summary>需要网关重新推一次预览时触发（在 UI 线程调）。</summary>
    public event Action? Changed;

    public BodyShapeState()
    {
        foreach (var map in _sim.Values.Concat(_npc.Values))
            foreach (var slider in BodySliderCatalog.Sliders)
                map[slider.Key] = slider.Neutral;
    }

    /// <summary>身体数据版本：每次改动（含拖动）递增；推送带着它，岛只接受不比本地滑块更旧的快照（防慢推送回退正在拖的滑块）。</summary>
    public long Revision => Volatile.Read(ref _revision);

    private Dictionary<string, double> Map(bool npcMode, string gender) =>
        (npcMode ? _npc : _sim)[gender is "M" or "F" ? gender : "F"];

    public double Get(bool npcMode, string gender, BodySliderDef slider)
    {
        var map = Map(npcMode, gender);
        return map.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
    }

    /// <summary>滑块拖动 / 数值框：只改值（顺带递增 Revision），不发 Changed（3D 走面板直连的 setBodyValue）。</summary>
    public void Set(bool npcMode, string gender, string key, double value)
    {
        Map(npcMode, gender)[key] = value;
        Interlocked.Increment(ref _revision);
    }

    /// <summary>当前模式 / 性别的整份快照（缺的键按中性值补）；overrideUi 非空时整份用覆盖值（NPC「对照」原表身形用）。</summary>
    public Dictionary<string, double> Snapshot(bool npcMode, string gender, IReadOnlyDictionary<string, double>? overrideUi = null)
    {
        var map = Map(npcMode, gender);
        var snap = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var slider in BodySliderCatalog.Sliders)
        {
            var source = overrideUi ?? map;
            snap[slider.Key] = source.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
        }
        return snap;
    }

    /// <summary>撤销 / 重做回到体型那一步：写回当前模式 / 性别那套，发 Changed。</summary>
    public void Copy(bool npcMode, string gender, IReadOnlyDictionary<string, double> body)
    {
        var dst = Map(npcMode, gender);
        foreach (var slider in BodySliderCatalog.Sliders)
            dst[slider.Key] = body.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
    }

    /// <summary>重置当前模式 / 性别那套为中性值，发 Changed。</summary>
    public void Reset(bool npcMode, string gender)
    {
        var dst = Map(npcMode, gender);
        foreach (var slider in BodySliderCatalog.Sliders)
            dst[slider.Key] = slider.Neutral;
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
    }

    /// <summary>NPC 身形载入跟踪：同一 NPC 同一外观不重复载入（返回 false）。</summary>
    public bool SyncNpcSelection(uint npcId, int appearanceIndex, string? gender, IReadOnlyDictionary<string, double>? uiValues)
    {
        if (npcId == _npcId && appearanceIndex == _npcAppearance) return false;
        _npcId = npcId;
        _npcAppearance = appearanceIndex;
        _npcGender = gender is "M" or "F" ? gender : null;
        if (gender is not ("M" or "F") || uiValues == null) return false;
        var dst = _npc[gender];
        dst.Clear();
        foreach (var slider in BodySliderCatalog.Sliders)
            dst[slider.Key] = uiValues.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
        return true;
    }

    public void ClearNpcTracking()
    {
        _npcId = 0;
        _npcAppearance = -1;
        _npcGender = null;
    }

    /// <summary>
    /// 撤销 / 重做 / 体型克隆把当前选中 NPC 外观的体型草稿改了：直接写进 BodyShapeState 的 NPC 那套
    /// （仍是当前展示的 NPC/外观才写；不是就返回 false 不打断状态）。发 Changed → 网关同帧推一次。
    /// </summary>
    public bool ApplyNpcBodyDraft(uint npcId, int appearanceIndex, IReadOnlyDictionary<string, double> body)
    {
        var gender = _npcGender;
        if (npcId != _npcId || appearanceIndex != _npcAppearance || gender is not ("M" or "F")) return false;
        var dst = _npc[gender];
        foreach (var slider in BodySliderCatalog.Sliders)
            dst[slider.Key] = body.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
        return true;
    }

    /// <summary>清掉 NPC 体型态（两性别都回中性值）并清跟踪：没选 NPC / 当前 NPC 被重载移除时用，别把上一个 NPC 的身形留在滑块/3D 上。</summary>
    public void ClearNpc()
    {
        _npcId = 0;
        _npcAppearance = -1;
        _npcGender = null;
        var changed = false;
        foreach (var map in _npc.Values)
            foreach (var slider in BodySliderCatalog.Sliders)
            {
                var current = map.TryGetValue(slider.Key, out var value) ? value : slider.Neutral;
                if (Math.Abs(current - slider.Neutral) <= 1e-9) continue;
                map[slider.Key] = slider.Neutral;
                changed = true;
            }
        if (!changed) return;
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
    }

    /// <summary>非数值型的体型预览变化（NPC「对照」开关等）：递增 Revision 并发 Changed。</summary>
    public void RequestPreviewRefresh()
    {
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
    }
}
