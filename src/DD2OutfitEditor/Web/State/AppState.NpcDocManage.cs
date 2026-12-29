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
}
