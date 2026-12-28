namespace DD2OutfitEditor.Core;

/// <summary>
/// 左栏三个列表「编辑筛选」下拉的三态：不筛选（空值） / 已修改（已保存落盘） / 编辑中（有未保存草稿）。
/// 两个非空值和行上两枚徽标同一个口径（`IsSavedEdit` / `IsDraft`、`Assets.IsReplaced` / `FileEdit.IsDirty`、
/// `Preset.IsEdited` / `Preset.HasDraft`）；判定只有 <see cref="EditFilterRules.Match"/> 一份。
/// </summary>
public enum EditFilter
{
    None,
    Edited,
    Editing,
}

public static class EditFilterRules
{
    /// <summary>
    /// 这一项落不落在当前筛选里：<paramref name="isEdited"/> = 已修改徽标（已落盘），
    /// <paramref name="isDraft"/> = 编辑中徽标（未保存草稿）。不筛选恒中。
    /// </summary>
    public static bool Match(EditFilter filter, bool isEdited, bool isDraft) => filter switch
    {
        EditFilter.Edited => isEdited,
        EditFilter.Editing => isDraft,
        _ => true,
    };
}
