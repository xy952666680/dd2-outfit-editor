using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 的 StyleDoc 切片命令（第8批搬运自 AppState.cs）：公开命令与私有辅助原样保留，均经 Silence + 一次 Commit。</summary>
public sealed partial class AppState
{
    // ── StyleDoc 切片命令：静默调 WorkspaceState 做实际改动，改完由 AppState 一次提交 ──

    /// <summary>点样式列表装备行（不含打开编辑页）：选中行 + 假人穿上，一次提交。</summary>
    public void SelectStyleRow(StyleRow row)
    {
        using (_workspace.Silence()) _workspace.Select(row);
        WearRowNoCommit(row);
        Commit(AppChange.StyleDoc | AppChange.Man, nameof(SelectStyleRow), manChanged: true);
    }

    /// <summary>点样式列表装备行并打开中栏装备修改页：选中 + 穿假人 + 焦点一次提交。</summary>
    public void OpenStyleRow(StyleRow row)
    {
        using (_workspace.Silence()) _workspace.Select(row);
        WearRowNoCommit(row);
        lock (_gate)
        {
            _mesh = null;
            _npcEquip = null;
            _center = CenterPage.StyleEditor;
        }
        Commit(AppChange.StyleDoc | AppChange.Man | AppChange.Focus, nameof(OpenStyleRow), manChanged: true);
    }

    private void WearRowNoCommit(StyleRow row)
    {
        if (row.Gender is not ("M" or "F")) return;
        if (Array.IndexOf(MannequinState.Categories, row.Category) < 0) return;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            set.Gender = row.Gender;
            set.ByGender[row.Gender].Slots[row.Category] = row.Style;
        }
    }

    public void ClearStyleSelection()
    {
        using (_workspace.Silence()) _workspace.Select(null);
        Commit(AppChange.StyleDoc, nameof(ClearStyleSelection));
    }

    public void SelectStylePart(string part)
    {
        using (_workspace.Silence()) _workspace.SelectPart(part);
        Commit(AppChange.StyleDoc, nameof(SelectStylePart));
    }

    public void ToggleStyleOriginal()
    {
        using (_workspace.Silence()) _workspace.ToggleOriginal();
        Commit(AppChange.StyleDoc, nameof(ToggleStyleOriginal));
    }

    public void UndoStyleDraft()
    {
        using (_workspace.Silence()) _workspace.UndoDraft();
        Commit(AppChange.StyleDoc, nameof(UndoStyleDraft));
    }

    public void RedoStyleDraft()
    {
        using (_workspace.Silence()) _workspace.RedoDraft();
        Commit(AppChange.StyleDoc, nameof(RedoStyleDraft));
    }

    public void CommitStyleDraft()
    {
        using (_workspace.Silence()) _workspace.CommitDraft();
        Commit(AppChange.StyleDoc, nameof(CommitStyleDraft));
    }

    public void CancelStyleDraft()
    {
        using (_workspace.Silence()) _workspace.CancelDraft();
        Commit(AppChange.StyleDoc, nameof(CancelStyleDraft));
    }

    // ── 修改管理「编辑中」页：按行键批量（不绑当前选中），同 CommitStyleDraft / CancelStyleDraft 的语义 ──

    /// <summary>全部有草稿的样式行（副本，按样式表原顺序）。</summary>
    public IReadOnlyList<StyleRow> DraftStyleRows() => _workspace.DraftRows();

    /// <summary>有草稿的样式行键（<c>样式|性别</c>）。</summary>
    public IReadOnlyList<string> DraftStyleKeys() => _workspace.DraftKeys();

    /// <summary>按行键保存草稿（写进已落盘那份 + 整份落盘 edits.json）：静默调 Workspace → 一次 StyleDoc 提交；返回提交了几行。</summary>
    public int CommitStyleDraftRows(IEnumerable<string> keys)
    {
        int count;
        using (_workspace.Silence()) count = _workspace.CommitRows(keys);
        if (count > 0) Commit(AppChange.StyleDoc, nameof(CommitStyleDraftRows));
        return count;
    }

    /// <summary>按行键丢弃草稿（回到已落盘那份，不碰已落盘改动、不写盘）：静默调 Workspace → 一次 StyleDoc 提交；返回丢了几行。</summary>
    public int CancelStyleDraftRows(IEnumerable<string> keys)
    {
        int count;
        using (_workspace.Silence()) count = _workspace.CancelRows(keys);
        if (count > 0) Commit(AppChange.StyleDoc, nameof(CancelStyleDraftRows));
        return count;
    }

    public void ResetStyleSelected()
    {
        using (_workspace.Silence()) _workspace.ResetSelected();
        Commit(AppChange.StyleDoc, nameof(ResetStyleSelected));
    }

    public void ResetStyleRows(IEnumerable<StyleRow> rows)
    {
        using (_workspace.Silence()) _workspace.ResetRows(rows);
        Commit(AppChange.StyleDoc, nameof(ResetStyleRows));
    }

    /// <summary>全部样式复原到原件（批量页「复原」/ 修改管理「全部还原」）：静默改 Workspace → 一次 StyleDoc 提交。</summary>
    public void ResetStyleAll()
    {
        using (_workspace.Silence()) _workspace.ResetAll();
        Commit(AppChange.StyleDoc, nameof(ResetStyleAll));
    }

    public bool SetStyleSlot(string part, int slot, string? value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetSlot(part, slot, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleSlot));
        return changed;
    }

    public bool SetStyleMask(bool sub, ulong value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetMask(sub, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleMask));
        return changed;
    }

    public void SetStyleMaskBits(IEnumerable<int> gids, bool on, bool sub)
    {
        using (_workspace.Silence()) _workspace.SetMaskBits(gids, on, sub);
        Commit(AppChange.StyleDoc, nameof(SetStyleMaskBits));
    }

    public void ToggleStyleMaskBit(int gid, bool on, bool sub)
    {
        using (_workspace.Silence()) _workspace.ToggleMaskBit(gid, on, sub);
        Commit(AppChange.StyleDoc, nameof(ToggleStyleMaskBit));
    }

    public void ResetStyleMask(bool sub)
    {
        using (_workspace.Silence()) _workspace.ResetMask(sub);
        Commit(AppChange.StyleDoc, nameof(ResetStyleMask));
    }

    public void UnhideStylePart()
    {
        using (_workspace.Silence()) _workspace.UnhidePart();
        Commit(AppChange.StyleDoc, nameof(UnhideStylePart));
    }

    public void HideStylePart()
    {
        using (_workspace.Silence()) _workspace.HideWholePart();
        Commit(AppChange.StyleDoc, nameof(HideStylePart));
    }

    public bool SetStyleExtra(string key, string? value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtra(key, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtra));
        return changed;
    }

    public bool SetStyleExtraMask(string key, ulong value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraMask(key, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraMask));
        return changed;
    }

    public bool SetStyleExtraEnum(string key, int value)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraEnum(key, value);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraEnum));
        return changed;
    }

    public bool SetStyleExtraBitHidden(ExtraField field, int gid, bool hidden)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraBitHidden(field, gid, hidden);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraBitHidden));
        return changed;
    }

    public bool SetStyleExtraMaskBits(ExtraField field, IEnumerable<int> gids, bool hidden)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.SetExtraMaskBits(field, gids, hidden);
        if (changed) Commit(AppChange.StyleDoc, nameof(SetStyleExtraMaskBits));
        return changed;
    }

    public bool ResetStyleExtra(string key)
    {
        bool changed;
        using (_workspace.Silence()) changed = _workspace.ResetExtra(key);
        if (changed) Commit(AppChange.StyleDoc, nameof(ResetStyleExtra));
        return changed;
    }
}
