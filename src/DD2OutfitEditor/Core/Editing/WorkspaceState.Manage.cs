namespace DD2OutfitEditor.Core;

/// <summary>
/// 「修改管理」弹窗在样式这一栏要的两件事：列出所有已改的行、按行恢复默认。
/// 只读写 WorkspaceState 自己的内存表 + 落盘入口；判定（哪一行算已改）仍走 <see cref="StyleDiff.Diff"/>。
/// </summary>
public sealed partial class WorkspaceState
{
    /// <summary>
    /// 全部已改的样式行（working 与原件有差异；含尚未「应用」的草稿），按样式表原顺序，返回的是副本。
    /// 与左栏「已改」徽标同口径（<see cref="IsEdited"/>）。
    /// </summary>
    public IReadOnlyList<StyleRow> EditedRows()
    {
        lock (_gate)
        {
            var list = new List<StyleRow>();
            foreach (var original in _originals.Values)
            {
                var key = KeyOf(original);
                if (!_working.TryGetValue(key, out var working)) continue;
                if (StyleDiff.Diff(working, OriginalOfLocked(working), NameOf, IsLocked(working)) == null) continue;
                list.Add(CloneRow(working));
            }
            return list;
        }
    }

    /// <summary>
    /// 按行恢复默认（修改管理多选用）：把这些行的 working 与已落盘那份都还原回原件、草稿步历史清掉、
    /// 立即落盘；跨性别开着时同款另一性别按 <see cref="DraftCommitKeysLocked"/> 一起恢复（与编辑器里「恢复默认」同口径）。
    /// 返回真正发生还原的 (样式, 性别) 行数（0 = 什么都没变，不写盘）。
    /// </summary>
    public int ResetRows(IEnumerable<StyleRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var count = 0;
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (row == null) continue;
                foreach (var k in DraftCommitKeysLocked(KeyOf(row)))
                {
                    if (!seen.Add(k)) continue;
                    if (!_originals.TryGetValue(k, out var original)) continue;
                    var originalState = SnapshotOf(original);
                    var changed = false;

                    if (_working.TryGetValue(k, out var working) && !StateEquals(SnapshotOf(working), originalState))
                    {
                        RestoreRow(working, originalState);
                        changed = true;
                    }
                    if (!_applied.TryGetValue(k, out var applied) || !StateEquals(SnapshotOf(applied), originalState))
                    {
                        _applied[k] = CloneRow(original);
                        changed = true;
                    }
                    if (_draftUndo.Remove(k)) changed = true;
                    if (_draftRedo.Remove(k)) changed = true;
                    if (changed) count++;
                }
            }
            if (count == 0) return 0;

            _editedCount = null;
            // 还原之后原件 == 改后：「看原件」收回去（否则按钮卡在按不动的选中态）
            if (ShowOriginal && _selected != null &&
                StyleDiff.Diff(_selected, OriginalOfLocked(_selected), NameOf, IsLocked(_selected)) == null)
            {
                Volatile.Write(ref _showOriginal, false);
            }
        }

        SaveEdits();
        FlushEdits();
        Changed?.Invoke();
        return count;
    }
}
