namespace DD2OutfitEditor.Web;

/// <summary>
/// AppState 的 NpcDoc 切片：修改管理「编辑中」页按 NPC id 的草稿命令（不绑当前选中）。
/// 保存 = 该 NPC 的草稿（各套槽位 + 头发 + 体型）提交进已应用并立即落盘 <c>npc-edits.json</c>（同角色面板「应用」）；
/// 恢复 = 丢弃该 NPC 的草稿、回到已应用那份，**不碰已应用、不写盘**（同角色面板「取消」）。
/// </summary>
public sealed partial class AppState
{
    /// <summary>
    /// 保存指定 NPC 的草稿（修改管理多选用）：该 NPC 各套槽位 + 头发 + 体型草稿提交进已应用，别的 NPC 草稿不动；
    /// 清它的步历史、同步假人。落盘失败时草稿 / 步历史保留（顶栏可重试），不报成功。
    /// </summary>
    public bool ApplyNpc(uint id)
    {
        if (id == 0) return false;
        bool changed, hadDraft;
        lock (_gate)
        {
            hadDraft = HasDraftLocked(id);
            changed = CommitDraftsLocked(id);
        }
        var saved = true;
        if (changed || (_saveError != null && hadDraft)) saved = SaveApplied();
        if (!saved)
        {
            SyncMannequin();
            PublishNpc();
            return false;
        }
        lock (_gate)
        {
            _drafts.Remove(id);
            _hairDrafts.Remove(id);
            _npcBodyDrafts.Remove(id);
            _history.ClearNpc(id);
        }
        SyncMannequin();
        if (changed) PublishNpc();
        return changed;
    }

    /// <summary>
    /// 丢弃指定 NPC 的草稿（修改管理「编辑中」页的「恢复」）：槽位 / 头发 / 体型三张草稿表删掉、步历史清空、
    /// 回到已应用那份；**不碰已应用、不写盘**。它是当前选中的 NPC 时同时清「对照」并通知面板重载体型。
    /// 返回是否真的丢了草稿。
    /// </summary>
    public bool CancelNpc(uint id)
    {
        if (id == 0) return false;
        var dropped = false;
        var isSelected = false;
        lock (_gate)
        {
            isSelected = _selectedId == id;
            dropped = _drafts.Remove(id) | _hairDrafts.Remove(id) | _npcBodyDrafts.Remove(id);
            if (dropped)
            {
                _history.ClearNpc(id);
                if (isSelected) _compareOriginal = false;
            }
        }
        if (!dropped) return false;
        if (isSelected)
        {
            NpcPresetView?.NotifyChangesCleared();
            SyncMannequin();
        }
        PublishNpc();
        return true;
    }

    // ── 按叶子（外观 / 套）的命令：修改管理 NPC 编辑树用；整只的那几个（ApplyNpc / CancelNpc / RestoreNpc）留给「全部」 ──

    /// <summary>
    /// 已修改页「恢复」按叶子：防具叶 = 删该套槽位的已应用覆盖；外观叶 = 删该外观的已应用头发 + 体型 / 脸部。
    /// 空套 / 空 NPC 收掉；有改动即落盘 <c>npc-edits.json</c>；是当前选中 NPC 时通知面板 / 假人并收「对照」。
    /// 草稿不动（草稿是另一份）。返回是否真的删了东西。
    /// </summary>
    public bool RestoreNpcLeaves(uint id, IEnumerable<NpcLeafRef> leaves)
    {
        if (id == 0) return false;
        var picked = leaves.Where(leaf => leaf.NpcId == id).ToList();
        if (picked.Count == 0) return false;
        var removed = false;
        var isSelected = false;
        lock (_gate)
        {
            isSelected = _selectedId == id;
            foreach (var leaf in picked)
            {
                if (leaf.Kind == NpcLeafKind.Costume)
                {
                    if (_applied.TryGetValue(id, out var bySet))
                    {
                        if (bySet.Remove(leaf.Index)) removed = true;
                        if (bySet.Count == 0) _applied.Remove(id);
                    }
                    continue;
                }
                if (_hairApplied.TryGetValue(id, out var hair))
                {
                    if (hair.Remove(leaf.Index)) removed = true;
                    if (hair.Count == 0) _hairApplied.Remove(id);
                }
                if (_npcBodyApplied.TryGetValue(id, out var body))
                {
                    if (body.Remove(leaf.Index)) removed = true;
                    if (body.Count == 0) _npcBodyApplied.Remove(id);
                }
            }
            if (removed && isSelected && !CurrentNpcHasApplied) _compareOriginal = false;
        }
        if (!removed) return false;
        SaveApplied();
        if (isSelected)
        {
            NpcPresetView?.NotifyChangesCleared();
            SyncMannequin();
        }
        PublishNpc();
        return true;
    }

    /// <summary>
    /// 编辑中页「保存」按叶子：只把选中叶子的草稿提交进已应用（防具叶 = 该套槽位草稿；外观叶 = 该外观头发 + 体型 / 脸部草稿），
    /// 提交成功即删掉这几项的草稿并清该 NPC 步历史、立即落盘 <c>npc-edits.json</c>；同 NPC 别的叶子草稿不动。
    /// 落盘失败时草稿 / 步历史保留（顶栏可重试），不报成功。
    /// </summary>
    public bool ApplyNpcDraftLeaves(uint id, IEnumerable<NpcLeafRef> leaves)
    {
        if (id == 0) return false;
        var picked = leaves.Where(leaf => leaf.NpcId == id).ToList();
        if (picked.Count == 0) return false;
        var changed = false;
        var hadDraft = false;
        lock (_gate)
        {
            foreach (var leaf in picked)
            {
                if (leaf.Kind == NpcLeafKind.Costume)
                {
                    if (_drafts.TryGetValue(id, out var byDraft) && byDraft.TryGetValue(leaf.Index, out var draft))
                    {
                        hadDraft = true;
                        changed |= CommitCostumeDraftLocked(id, leaf.Index, draft);
                    }
                    continue;
                }
                if (_hairDrafts.TryGetValue(id, out var hairByApp) && hairByApp.TryGetValue(leaf.Index, out var hair))
                {
                    hadDraft = true;
                    changed |= CommitHairDraftLocked(id, leaf.Index, hair);
                }
                if (_npcBodyDrafts.TryGetValue(id, out var bodyByApp) && bodyByApp.TryGetValue(leaf.Index, out var body))
                {
                    hadDraft = true;
                    changed |= CommitBodyDraftLocked(id, leaf.Index, body);
                }
            }
        }
        var saved = true;
        if (changed || (_saveError != null && hadDraft)) saved = SaveApplied();
        if (!saved)
        {
            SyncMannequin();
            PublishNpc();
            return false;
        }
        lock (_gate)
        {
            foreach (var leaf in picked)
            {
                if (leaf.Kind == NpcLeafKind.Costume)
                {
                    if (_drafts.TryGetValue(id, out var byDraft))
                    {
                        byDraft.Remove(leaf.Index);
                        if (byDraft.Count == 0) _drafts.Remove(id);
                    }
                    continue;
                }
                if (_hairDrafts.TryGetValue(id, out var hairByApp))
                {
                    hairByApp.Remove(leaf.Index);
                    if (hairByApp.Count == 0) _hairDrafts.Remove(id);
                }
                if (_npcBodyDrafts.TryGetValue(id, out var bodyByApp))
                {
                    bodyByApp.Remove(leaf.Index);
                    if (bodyByApp.Count == 0) _npcBodyDrafts.Remove(id);
                }
            }
            if (hadDraft) _history.ClearNpc(id);
        }
        SyncMannequin();
        if (changed) PublishNpc();
        return changed;
    }

    /// <summary>
    /// 编辑中页「恢复」按叶子：丢弃选中叶子的草稿（防具叶 = 该套槽位；外观叶 = 该外观头发 + 体型 / 脸部），
    /// 同 NPC 别的叶子草稿不动；**不碰已应用、不写盘**。是当前选中 NPC 时同时清「对照」并通知面板重载体型。
    /// 返回是否真的丢了草稿。
    /// </summary>
    public bool CancelNpcDraftLeaves(uint id, IEnumerable<NpcLeafRef> leaves)
    {
        if (id == 0) return false;
        var picked = leaves.Where(leaf => leaf.NpcId == id).ToList();
        if (picked.Count == 0) return false;
        var dropped = false;
        var isSelected = false;
        lock (_gate)
        {
            isSelected = _selectedId == id;
            foreach (var leaf in picked)
            {
                if (leaf.Kind == NpcLeafKind.Costume)
                {
                    if (_drafts.TryGetValue(id, out var byDraft))
                    {
                        if (byDraft.Remove(leaf.Index)) dropped = true;
                        if (byDraft.Count == 0) _drafts.Remove(id);
                    }
                    continue;
                }
                if (_hairDrafts.TryGetValue(id, out var hairByApp))
                {
                    if (hairByApp.Remove(leaf.Index)) dropped = true;
                    if (hairByApp.Count == 0) _hairDrafts.Remove(id);
                }
                if (_npcBodyDrafts.TryGetValue(id, out var bodyByApp))
                {
                    if (bodyByApp.Remove(leaf.Index)) dropped = true;
                    if (bodyByApp.Count == 0) _npcBodyDrafts.Remove(id);
                }
            }
            if (dropped)
            {
                _history.ClearNpc(id);
                if (isSelected) _compareOriginal = false;
            }
        }
        if (!dropped) return false;
        if (isSelected)
        {
            NpcPresetView?.NotifyChangesCleared();
            SyncMannequin();
        }
        PublishNpc();
        return true;
    }
}
