namespace DD2OutfitEditor.Core;

/// <summary>
/// 修改管理「编辑中」页在样式这一栏要的三件事：列出所有草稿行、按行保存草稿、按行丢弃草稿。
/// 判定与编辑页的 <see cref="IsDraft"/> / <see cref="CommitDraft"/> / <see cref="CancelDraft"/> 同一口径
/// （<c>_working</c> ≠ <c>_applied</c>），只是不再绑「当前选中这一行」——按传进来的行键批量做。
/// 保存落盘仍只走 <see cref="SaveNow"/>；丢弃草稿不碰 <c>_applied</c>、不写盘。
/// </summary>
public sealed partial class WorkspaceState
{
    /// <summary>全部有草稿的行（<c>_working</c> ≠ <c>_applied</c>），按样式表原顺序，返回的是副本。</summary>
    public IReadOnlyList<StyleRow> DraftRows()
    {
        lock (_gate)
        {
            var list = new List<StyleRow>();
            foreach (var original in _originals.Values)
            {
                var key = KeyOf(original);
                if (!DraftDirtyLocked(key)) continue;
                if (_working.TryGetValue(key, out var working)) list.Add(CloneRow(working));
            }
            return list;
        }
    }

    /// <summary>当前有草稿的行键（<c>样式|性别</c>，按样式表原顺序）。</summary>
    public IReadOnlyList<string> DraftKeys()
    {
        lock (_gate)
        {
            var list = new List<string>();
            foreach (var original in _originals.Values)
            {
                var key = KeyOf(original);
                if (DraftDirtyLocked(key)) list.Add(key);
            }
            return list;
        }
    }

    /// <summary>
    /// 按行键保存草稿（修改管理「编辑中」页）：这些行键的草稿写进已落盘那份、步历史清空，
    /// 全部提交完立即整份落盘一次 <c>edits.json</c>（同 <see cref="CommitDraft"/>：锁定 / 没草稿的行跳过）。
    /// 返回真的提交了几行；0 = 什么都没变，不写盘。
    /// </summary>
    public int CommitRows(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var count = 0;
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (!seen.Add(key)) continue;
                if (!DraftKeyEditableLocked(key)) continue;
                if (!_working.TryGetValue(key, out var row)) continue;
                if (!_applied.TryGetValue(key, out var applied)) continue;
                if (StateEquals(SnapshotOf(row), SnapshotOf(applied))) continue;
                _applied[key] = CloneRow(row);
                _draftUndo.Remove(key);
                _draftRedo.Remove(key);
                count++;
            }
            if (count == 0) return 0;
            _editedCount = null;
            BumpDraftLocked();
        }
        SaveNow();
        NotifyChanged();
        return count;
    }

    /// <summary>
    /// 按行键丢弃草稿（修改管理「编辑中」页的「恢复」）：这些行键的草稿回到已落盘那份（<c>_applied</c>）、
    /// 步历史清空；**不碰已落盘改动、不写盘**（同 <see cref="CancelDraft"/>）。
    /// 返回真的丢了几行的草稿；0 = 没有草稿，不发事件。
    /// </summary>
    public int CancelRows(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var count = 0;
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (!seen.Add(key)) continue;
                if (!DraftKeyEditableLocked(key)) continue;
                if (!DraftDirtyLocked(key)) continue;
                if (!_working.TryGetValue(key, out var row) || !_applied.TryGetValue(key, out var applied)) continue;
                RestoreRow(row, SnapshotOf(applied));
                _draftUndo.Remove(key);
                _draftRedo.Remove(key);
                count++;
            }
            if (count == 0) return 0;
            _editedCount = null;
            BumpDraftLocked();
            // 丢掉草稿后原件 == 改后：「看原件」收回去（同 CancelDraft）
            if (ShowOriginal && _selected != null &&
                StyleDiff.Diff(_selected, OriginalOfLocked(_selected), NameOf, IsLocked(_selected)) == null)
                Volatile.Write(ref _showOriginal, false);
        }
        NotifyChanged();
        return count;
    }

    /// <summary>这一行键能不能动草稿：有工作副本 + 没被 MOD 锁定（锁定判定与 <see cref="CommitDraft"/> 的 <c>IsLocked</c> 同一口径）。</summary>
    private bool DraftKeyEditableLocked(string key)
    {
        if (!_working.ContainsKey(key)) return false;
        return !(_host.Settings.LoadMods && Volatile.Read(ref _locks).Contains(key));
    }
}
