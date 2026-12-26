namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    public bool SetSlot(string part, int slot, string? value)
    {
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected)) return false;
            if (string.IsNullOrEmpty(part) ||
                slot < 0 || slot >= PartSlots.Count ||
                !_selected.Parts.TryGetValue(part, out var slots))
            {
                return false;
            }

            var draftBefore = CaptureDraftBeforeLocked();
            slots[slot] = value ?? "";
            ApplySlotSideEffects(slots, slot, slots[slot]);
            MirrorAllLocked();
            RecordDraftStepLocked(draftBefore);
            _editedCount = null;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// 改一个槽位时要一起改的伴生槽（唯一一份；测试直接调它）。
    /// <list type="bullet">
    /// <item>换网格（写值的是槽 0 主件 / 槽 2 子件，且不是清空）：该部位的掩码槽（4 / 5）**全开**
    /// （`ulong` 全 1，存成 "-1"）。旧掩码是按旧网格的组序号写的，照搬常一位都不沾 →
    /// 3D 整件不渲染；用户口径「换网格的时候，默认设置掩码全开」，要收哪些组由用户再勾。</item>
    /// <item>清空网格：同部位的材质槽（1 / 3）一起写 "0"——网格没了、材质表还挂着，
    /// 面板上就会显示上一件的材质（用户报「清空网格后材质还是之前那个」）。</item>
    /// </list>
    /// </summary>
    public static void ApplySlotSideEffects(PartSlots slots, int slot, string? value)
    {
        if (slot is not (0 or 2)) return;
        if (PartSlots.IsEmpty(value))
        {
            slots[slot + 1] = "0";
            return;
        }
        slots[slot == 0 ? 4 : 5] = MaskStored(ulong.MaxValue);
    }

    /// <summary>
    /// 批量落点：只改命中的 (样式, 性别) 行，不跑跨性别镜像；锁定的行一律跳过。
    /// 具体要写的值和槽已由 BatchReplace.Plan 算好，这里只负责落盘和通知。
    /// </summary>
    public int ApplyBatch(IReadOnlyList<BatchSlotChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var count = 0;
        lock (_gate)
        {
            var touched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var change in changes)
            {
                var row = change.Row;
                if (row is null || IsLocked(row)) continue;
                if (string.IsNullOrEmpty(change.Part) ||
                    change.Slot is < 0 or >= PartSlots.Count ||
                    !row.Parts.TryGetValue(change.Part, out var slots))
                {
                    continue;
                }

                if (string.Equals(slots[change.Slot] ?? "", change.NewValue, StringComparison.Ordinal))
                    continue;

                slots[change.Slot] = change.NewValue;
                touched.Add(KeyOf(row));
                count++;
            }

            // 批量页有自己的落盘逻辑：命中的行直接同步进已落盘那份（清掉这些行的草稿步历史）
            if (count > 0) SyncAppliedLocked(touched);
        }

        if (count > 0)
        {
            SaveEdits();
            Changed?.Invoke();
        }
        return count;
    }

    private bool UpdateCurrentPart(Func<PartSlots, bool> mutate)
    {
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected) ||
                string.IsNullOrEmpty(_part) || _part == "other" ||
                !_selected.Parts.TryGetValue(_part, out var slots))
            {
                return false;
            }

            var draftBefore = CaptureDraftBeforeLocked();
            if (!mutate(slots)) return false;
            MirrorAllLocked();
            RecordDraftStepLocked(draftBefore);
            _editedCount = null;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// 恢复默认 = 删除这件在 edits.json 的落盘数据：working 与已落盘那份都回到原件（跨性别开着时另一性别一起），
    /// 草稿步历史清空，并立即写盘。
    /// </summary>
    public void ResetSelected()
    {
        var originalOff = false;
        lock (_gate)
        {
            if (_selected == null) return;
            var key = _selectedKey ?? KeyOf(_selected);
            foreach (var k in DraftCommitKeysLocked(key))
            {
                if (!_originals.TryGetValue(k, out var original)) continue;
                var originalState = SnapshotOf(original);
                if (_working.TryGetValue(k, out var row)) RestoreRow(row, originalState);
                _applied[k] = CloneRow(original);
                _draftUndo.Remove(k);
                _draftRedo.Remove(k);
            }
            _editedCount = null;
            // 还原之后原件 == 改后：「看原件」收回去（否则按钮卡在按不动的选中态）。
            originalOff = Volatile.Read(ref _showOriginal);
            if (originalOff) Volatile.Write(ref _showOriginal, false);
        }

        SaveEdits();
        FlushEdits();
        Changed?.Invoke();
    }
}
