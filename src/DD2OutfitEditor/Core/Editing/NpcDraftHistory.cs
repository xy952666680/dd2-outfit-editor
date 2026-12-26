namespace DD2OutfitEditor.Core;

/// <summary>一步撤销 / 重做要还原的快照：槽位草稿 / 体型滑块值 / 头发（外观级），为 null 的那一份不动；<c>HairChanged</c> 为真时 <c>Hair</c> 的值（可 null = 无发型）写回。</summary>
public sealed record NpcDraftSnapshot(
    IReadOnlyDictionary<string, string?>? Slots,
    IReadOnlyDictionary<string, double>? Body,
    bool HairChanged = false,
    string? Hair = null);

/// <summary>
/// NPC 编辑（角色面板「NPC编辑」模式）的草稿步历史：按 (NPC, 套) 各存一份 undo / redo 栈，纯内存、不落盘（关软件即丢）。
/// 一步 = 一个槽改了 / 一次克隆套用 / 一次体型滑块（拖动松手或数值框提交）/ 一次头发选择；同值不记步；记新步清该键的 redo 栈。
/// 只记草稿（NPC 套装草稿 + 面板里的体型值 + 外观级的头发），不碰已应用改动。
/// </summary>
public sealed class NpcDraftHistory
{
    private sealed record Step(NpcDraftSnapshot Before, NpcDraftSnapshot After);

    private readonly Dictionary<(uint NpcId, int Costume), List<Step>> _undo = new();
    private readonly Dictionary<(uint NpcId, int Costume), List<Step>> _redo = new();
    private readonly object _gate = new();

    /// <summary>记一步槽位改动（before / after = 五分类草稿整份）；值没变不记、返回 false。</summary>
    public bool RecordSlots(uint npcId, int costume, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> after)
    {
        if (SlotsEqual(before, after)) return false;
        var b = CopySlots(before);
        var a = CopySlots(after);
        lock (_gate) Push((npcId, costume), new Step(new NpcDraftSnapshot(b, null), new NpcDraftSnapshot(a, null)));
        return true;
    }

    /// <summary>记一步体型滑块改动（before / after = 当前性别那套的整份值）；值没变不记、返回 false。</summary>
    public bool RecordBody(uint npcId, int costume, IReadOnlyDictionary<string, double> before, IReadOnlyDictionary<string, double> after)
    {
        if (BodyEqual(before, after)) return false;
        var b = new Dictionary<string, double>(before.Count, StringComparer.Ordinal);
        foreach (var (k, v) in before) b[k] = v;
        var a = new Dictionary<string, double>(after.Count, StringComparer.Ordinal);
        foreach (var (k, v) in after) a[k] = v;
        lock (_gate) Push((npcId, costume), new Step(new NpcDraftSnapshot(null, b), new NpcDraftSnapshot(null, a)));
        return true;
    }

    /// <summary>记一步头发改动（before / after = 发型网格名，null = 无发型；头发是外观级，步挂在该 NPC 当前这套的栈上）。同值不记、返回 false。</summary>
    public bool RecordHair(uint npcId, int costume, string? before, string? after)
    {
        var b = string.IsNullOrWhiteSpace(before) ? null : before!.Trim();
        var a = string.IsNullOrWhiteSpace(after) ? null : after!.Trim();
        if (string.Equals(b, a, StringComparison.Ordinal)) return false;
        lock (_gate) Push((npcId, costume), new Step(new NpcDraftSnapshot(null, null, true, b), new NpcDraftSnapshot(null, null, true, a)));
        return true;
    }

    private void Push((uint, int) key, Step step)
    {
        if (!_undo.TryGetValue(key, out var stack)) _undo[key] = stack = new List<Step>();
        stack.Add(step);
        _redo.Remove(key);
    }

    /// <summary>这个 (NPC, 套) 还没撤销的步数（底栏「修改 N 步」；redo 栈不计数）。</summary>
    public int StepCount(uint npcId, int costume)
    {
        lock (_gate) return _undo.TryGetValue((npcId, costume), out var stack) ? stack.Count : 0;
    }

    public bool CanUndo(uint npcId, int costume)
    {
        lock (_gate) return _undo.TryGetValue((npcId, costume), out var stack) && stack.Count > 0;
    }

    public bool CanRedo(uint npcId, int costume)
    {
        lock (_gate) return _redo.TryGetValue((npcId, costume), out var stack) && stack.Count > 0;
    }

    public bool TryUndo(uint npcId, int costume, out NpcDraftSnapshot? restored) => TryStep((npcId, costume), true, out restored);

    public bool TryRedo(uint npcId, int costume, out NpcDraftSnapshot? restored) => TryStep((npcId, costume), false, out restored);

    private bool TryStep((uint, int) key, bool undo, out NpcDraftSnapshot? restored)
    {
        restored = null;
        lock (_gate)
        {
            var from = undo ? _undo : _redo;
            var to = undo ? _redo : _undo;
            if (!from.TryGetValue(key, out var stack) || stack.Count == 0) return false;
            var step = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            if (!to.TryGetValue(key, out var other)) to[key] = other = new List<Step>();
            other.Add(step);
            restored = undo ? step.Before : step.After;
            return true;
        }
    }

    /// <summary>清一个 (NPC, 套) 的 undo + redo（应用 / 取消 只清当前这套；别的 NPC / 套的历史不动）。</summary>
    public void Clear(uint npcId, int costume)
    {
        lock (_gate)
        {
            _undo.Remove((npcId, costume));
            _redo.Remove((npcId, costume));
        }
    }

    /// <summary>清某个 NPC 各套的 undo + redo（角色面板 应用 / 取消 / 恢复 都是「只当前 NPC」粒度）。</summary>
    public void ClearNpc(uint npcId)
    {
        lock (_gate)
        {
            foreach (var key in _undo.Keys.Where(k => k.NpcId == npcId).ToArray()) _undo.Remove(key);
            foreach (var key in _redo.Keys.Where(k => k.NpcId == npcId).ToArray()) _redo.Remove(key);
        }
    }

    /// <summary>清全部（表重读、草稿重建时）。</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            _undo.Clear();
            _redo.Clear();
        }
    }

    private static Dictionary<string, string?> CopySlots(IReadOnlyDictionary<string, string?> src)
    {
        var copy = new Dictionary<string, string?>(src.Count, StringComparer.Ordinal);
        foreach (var (k, v) in src) copy[k] = v;
        return copy;
    }

    private static bool SlotsEqual(IReadOnlyDictionary<string, string?> a, IReadOnlyDictionary<string, string?> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var other) || !string.Equals(v ?? "", other ?? "", StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool BodyEqual(IReadOnlyDictionary<string, double> a, IReadOnlyDictionary<string, double> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var other) || v != other) return false;
        return true;
    }
}
