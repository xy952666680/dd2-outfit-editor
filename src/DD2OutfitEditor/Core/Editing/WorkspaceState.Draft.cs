namespace DD2OutfitEditor.Core;

/// <summary>
/// 装备修改页的「草稿 / 应用」模型（与网格修改页 FileEditState 同一套语义）：
/// <list type="bullet">
/// <item>`_applied` = 已落盘（edits.json）的那一份（Reload 后 = 原件 + edits.json；批量/网格手术也直接落这里）；</item>
/// <item>`_working` = 编辑器正在改的草稿（内存，关程序丢弃，不写 edits.json）；</item>
/// <item>每次改槽位 / 掩码 / 材质 / 其他字段 = 一步，记在「当前选中这件」自己的 undo/redo 栈里；</item>
/// <item>保存 = 把当前这件自己的草稿写进 `_applied` 并立即落盘 edits.json；</item>
/// <item>取消 = 草稿回到 `_applied`；恢复默认 = 把这件在 `_applied`（edits.json）里的数据删掉、回到原件并立即落盘。</item>
/// </list>
/// 批量页（`ApplyBatch`）与网格手术补位（`SetPartMaskBits`）仍是自己的即时落盘逻辑，直接同步 `_applied`。
/// </summary>
public sealed partial class WorkspaceState
{
    private sealed record RowState(Dictionary<string, PartSlots> Parts, Dictionary<string, string> Extra);

    private sealed record DraftStep(Dictionary<string, RowState> Before, Dictionary<string, RowState> After);

    /// <summary>已落盘那一份（key = 样式|性别）。</summary>
    private Dictionary<string, StyleRow> _applied = new(StringComparer.Ordinal);

    private int _draftVersion;

    /// <summary>草稿 / 已落盘判定每变一次就 +1（左栏列表据此在 <see cref="EditedCount"/> 不变时也刷新徽标）。</summary>
    public int DraftVersion
    {
        get
        {
            lock (_gate) return _draftVersion;
        }
    }

    private void BumpDraftLocked() => _draftVersion++;

    /// <summary>每件装备自己的草稿步历史（key = 样式|性别）。</summary>
    private readonly Dictionary<string, List<DraftStep>> _draftUndo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DraftStep>> _draftRedo = new(StringComparer.Ordinal);

    private static RowState SnapshotOf(StyleRow row) => new(CloneParts(row.Parts), CloneExtra(row.Extra));

    private static void RestoreRow(StyleRow row, RowState state)
    {
        row.Parts = CloneParts(state.Parts);
        row.Extra = CloneExtra(state.Extra);
    }

    private static bool StateEquals(RowState a, RowState b) =>
        PartsEqual(a.Parts, b.Parts) && ExtraEqual(a.Extra, b.Extra);

    private static bool PartsEqual(Dictionary<string, PartSlots> a, Dictionary<string, PartSlots> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (part, slots) in a)
        {
            if (!b.TryGetValue(part, out var other)) return false;
            for (var i = 0; i < PartSlots.Count; i++)
                if (!string.Equals(slots?[i] ?? "", other?[i] ?? "", StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool ExtraEqual(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in a)
        {
            seen.Add(key);
            var other = b.TryGetValue(key, out var v) ? v ?? "" : "";
            if (!string.Equals(value ?? "", other, StringComparison.Ordinal)) return false;
        }
        foreach (var key in b.Keys)
            if (!seen.Contains(key) && !string.IsNullOrEmpty(b[key])) return false;
        return true;
    }

    /// <summary>这次改动会影响哪些行：只有当前选中这一行。</summary>
    private List<string> DraftKeysLocked()
    {
        var keys = new List<string>(1);
        if (_selected == null || IsLocked(_selected)) return keys;
        keys.Add(_selectedKey ?? KeyOf(_selected));
        return keys;
    }

    /// <summary>改动前拍一张快照（在 <c>lock (_gate)</c> 里调）。</summary>
    private Dictionary<string, RowState>? CaptureDraftBeforeLocked()
    {
        var keys = DraftKeysLocked();
        if (keys.Count == 0) return null;
        var snap = new Dictionary<string, RowState>(StringComparer.Ordinal);
        foreach (var key in keys)
            if (_working.TryGetValue(key, out var row)) snap[key] = SnapshotOf(row);
        return snap.Count == 0 ? null : snap;
    }

    /// <summary>改动后比对快照：变了就记一步（只记到「当前选中这件」自己的步历史里；重做栈清空）。</summary>
    private void RecordDraftStepLocked(Dictionary<string, RowState>? before)
    {
        if (before == null || _selected == null) return;

        Dictionary<string, RowState>? after = null;
        foreach (var (key, b) in before)
        {
            if (!_working.TryGetValue(key, out var row)) continue;
            var a = SnapshotOf(row);
            if (StateEquals(b, a)) continue;
            after ??= new Dictionary<string, RowState>(StringComparer.Ordinal);
            after[key] = a;
        }
        if (after == null) return;

        var trimmed = new Dictionary<string, RowState>(StringComparer.Ordinal);
        foreach (var key in after.Keys) trimmed[key] = before[key];
        var step = new DraftStep(trimmed, after);
        var owner = _selectedKey ?? KeyOf(_selected);
        if (!_draftUndo.TryGetValue(owner, out var stack)) _draftUndo[owner] = stack = new List<DraftStep>();
        stack.Add(step);
        _draftRedo.Remove(owner);
        _editedCount = null;
        BumpDraftLocked();
    }

    private bool DraftDirtyLocked(string key)
    {
        if (!_working.TryGetValue(key, out var w) || !_applied.TryGetValue(key, out var a)) return false;
        return !StateEquals(SnapshotOf(w), SnapshotOf(a));
    }

    /// <summary>这件有没有还没「保存」的草稿改动（左栏行上的绿色「编辑中」徽标：<c>_working</c> ≠ <c>_applied</c>；与 <see cref="IsEdited"/> 的粗略口径不同）。</summary>
    public bool IsDraft(StyleRow row)
    {
        if (row == null) return false;
        lock (_gate) return DraftDirtyLocked(KeyOf(row));
    }

    /// <summary>这件有没有已落盘的修改（左栏行上的金色「已修改」徽标：<c>_applied</c> ≠ 原件）。</summary>
    public bool IsSavedEdit(StyleRow row)
    {
        if (row == null) return false;
        lock (_gate) return AppliedEditedLocked(KeyOf(row));
    }

    private bool AppliedEditedLocked(string key)
    {
        if (!_applied.TryGetValue(key, out var applied) || !_originals.TryGetValue(key, out var original)) return false;
        return StyleDiff.Diff(applied, original, NameOf, false) != null;
    }

    /// <summary>当前选中的这件有没有还没「保存」的草稿改动。</summary>
    public bool HasDraft
    {
        get
        {
            lock (_gate)
            {
                if (_selected == null) return false;
                foreach (var key in DraftKeysLocked())
                    if (DraftDirtyLocked(key)) return true;
                return false;
            }
        }
    }

    /// <summary>当前选中的这件在 edits.json（已落盘）里有没有改过的数据（「恢复」按钮可用条件）。</summary>
    public bool HasAppliedEdit
    {
        get
        {
            lock (_gate)
            {
                if (_selected == null) return false;
                var key = _selectedKey ?? KeyOf(_selected);
                return AppliedEditedLocked(key);
            }
        }
    }

    /// <summary>当前选中这件的草稿步数（只数可撤销的；口径与网格修改页 <c>FileEditState.StepCount</c> 一致，撤销一步就少一步，重做栈不计数）。</summary>
    public int DraftStepCount
    {
        get
        {
            lock (_gate)
            {
                if (_selected == null) return 0;
                var key = _selectedKey ?? KeyOf(_selected);
                return _draftUndo.TryGetValue(key, out var u) ? u.Count : 0;
            }
        }
    }

    public bool CanUndoDraft
    {
        get
        {
            lock (_gate)
                return _selected != null && _draftUndo.TryGetValue(_selectedKey ?? KeyOf(_selected), out var u) && u.Count > 0;
        }
    }

    public bool CanRedoDraft
    {
        get
        {
            lock (_gate)
                return _selected != null && _draftRedo.TryGetValue(_selectedKey ?? KeyOf(_selected), out var r) && r.Count > 0;
        }
    }

    public bool UndoDraft() => StepDraft(undo: true);

    public bool RedoDraft() => StepDraft(undo: false);

    private bool StepDraft(bool undo)
    {
        var changed = false;
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected)) return false;
            var key = _selectedKey ?? KeyOf(_selected);
            var from = undo ? _draftUndo : _draftRedo;
            var to = undo ? _draftRedo : _draftUndo;
            if (!from.TryGetValue(key, out var stack) || stack.Count == 0) return false;

            var step = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            foreach (var (k, state) in undo ? step.Before : step.After)
                if (_working.TryGetValue(k, out var row)) RestoreRow(row, state);
            if (!to.TryGetValue(key, out var other)) to[key] = other = new List<DraftStep>();
            other.Add(step);

            _editedCount = null;
            if (ShowOriginal && StyleDiff.Diff(_selected, OriginalOfLocked(_selected), NameOf, IsLocked(_selected)) == null)
                Volatile.Write(ref _showOriginal, false);
            BumpDraftLocked();
            changed = true;
        }
        if (changed) Changed?.Invoke();
        return changed;
    }

    /// <summary>保存：当前这件自己的草稿写进已落盘那份并立即整份落盘 edits.json，步历史清空（同网格修改 Apply）。</summary>
    public bool CommitDraft()
    {
        var changed = false;
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected)) return false;
            var key = _selectedKey ?? KeyOf(_selected);
            var keys = DraftCommitKeysLocked(key);
            foreach (var k in keys)
            {
                if (!_working.TryGetValue(k, out var row)) continue;
                if (_applied.TryGetValue(k, out var applied) && StateEquals(SnapshotOf(row), SnapshotOf(applied))) continue;
                _applied[k] = CloneRow(row);
                _draftUndo.Remove(k);
                _draftRedo.Remove(k);
                changed = true;
            }
            if (!changed) return false;
            _editedCount = null;
            BumpDraftLocked();
        }

        SaveNow();
        Changed?.Invoke();
        return true;
    }

    /// <summary>取消：草稿回到上次「应用」后的状态（不碰落盘数据），步历史清空（同网格修改 Discard）。</summary>
    public bool CancelDraft()
    {
        var changed = false;
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected)) return false;
            var key = _selectedKey ?? KeyOf(_selected);
            foreach (var k in DraftCommitKeysLocked(key))
            {
                if (!_working.TryGetValue(k, out var row) || !_applied.TryGetValue(k, out var applied)) continue;
                var before = SnapshotOf(row);
                var target = SnapshotOf(applied);
                if (StateEquals(before, target)) continue;
                RestoreRow(row, target);
                _draftUndo.Remove(k);
                _draftRedo.Remove(k);
                changed = true;
            }
            if (!changed) return false;
            _editedCount = null;
            BumpDraftLocked();
            if (ShowOriginal && StyleDiff.Diff(_selected, OriginalOfLocked(_selected), NameOf, IsLocked(_selected)) == null)
                Volatile.Write(ref _showOriginal, false);
        }
        Changed?.Invoke();
        return true;
    }

    private List<string> DraftCommitKeysLocked(string key) => [key];

    /// <summary>把刚改完的 working 快照同步进已落盘那份（批量 / 网格手术这类有自己的即时落盘逻辑的入口用），并清掉那几件的步历史。</summary>
    private void SyncAppliedLocked(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (!_working.TryGetValue(key, out var row)) continue;
            _applied[key] = CloneRow(row);
            _draftUndo.Remove(key);
            _draftRedo.Remove(key);
        }
        _editedCount = null;
        BumpDraftLocked();
    }

    /// <summary>把 working 里这一部位同步进已落盘那份（网格手术补位这类即时落盘用；slots=null 取 working 同 key 的那份）。</summary>
    private void SyncAppliedPartLocked(string key, string part, PartSlots? slots)
    {
        if (!_applied.TryGetValue(key, out var applied)) return;
        if (slots == null)
        {
            if (!_working.TryGetValue(key, out var row) || !row.Parts.TryGetValue(part, out slots)) return;
        }
        applied.Parts[part] = PartSlots.FromArray(slots.ToArray());
        BumpDraftLocked();
    }

    private void ResetDraftStateLocked()
    {
        _draftUndo.Clear();
        _draftRedo.Clear();
    }
}
