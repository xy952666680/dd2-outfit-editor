using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>AppState 的 Man 切片命令（第8批搬运自 AppState.cs）：假人显示/性别/穿戴/槽位/头发/重置/套装与 NPC 预览。</summary>
public sealed partial class AppState
{
    /// <summary>假人切片：显隐 / 性别 / 穿戴记录 / 发型 / 槽位（命令全部走一次提交）。</summary>

    public void SetMannequinVisible(bool visible)
    {
        lock (_gate)
        {
            if (_manVisible == visible) return;
            _manVisible = visible;
        }
        Commit(AppChange.Man, nameof(SetMannequinVisible), manChanged: true);
    }

    public void ToggleMannequin()
    {
        lock (_gate)
        {
            _manVisible = !_manVisible;
        }
        Commit(AppChange.Man, nameof(ToggleMannequin), manChanged: true);
    }

    /// <summary>隐藏外观（NPC编辑 装备页全宽按钮）：3D 预览不画七槽装备（含当前装备覆盖），身体 / 头 / 发型照常；纯视图，不写盘、不进草稿。</summary>
    public void ToggleMannequinGearHidden()
    {
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            set.HideGear = !set.HideGear;
        }
        Commit(AppChange.Man, nameof(ToggleMannequinGearHidden), manChanged: true);
    }

    /// <summary>手工换性别（命令）：只改激活那份记录的 Gender，不碰槽位 / 选中；M/F 以外不认。</summary>
    public void SetMannequinGender(string? gender)
    {
        bool changed;
        lock (_gate) changed = SetOutfitGenderNoCommit(ActiveOutfitLocked(), gender);
        if (!changed) return;
        Commit(AppChange.Man, nameof(SetMannequinGender), manChanged: true);
    }

    /// <summary>改一份穿戴记录的性别（唯一写点）：M/F 以外不认，返回是否真的变了。</summary>
    private static bool SetOutfitGenderNoCommit(OutfitSet set, string? gender)
    {
        if (gender is not ("M" or "F")) return false;
        if (string.Equals(set.Gender, gender, StringComparison.Ordinal)) return false;
        set.Gender = gender;
        return true;
    }

    /// <summary>
    /// 把一件装备穿到对应槽位：先切到那一行的性别那套记录（互不共用），再落对应槽位；
    /// 隐藏状态下不自动显示假人。左栏样式列表 / 批量 / NPC 列表的装备行都走这一个入口。
    /// </summary>
    public void Wear(StyleRow? row)
    {
        if (WearNoCommit(row)) Commit(AppChange.Man | AppChange.StyleDoc, nameof(Wear), manChanged: true);
    }

    /// <summary>穿装备但不提交（批量高亮装备用：Man/StyleDoc 与 Batch 同一次提交）。</summary>
    internal bool WearNoCommit(StyleRow? row)
    {
        if (row == null || row.Gender is not ("M" or "F")) return false;
        if (Array.IndexOf(MannequinState.Categories, row.Category) < 0) return false;
        StyleRow? picked;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            picked = FindStyle(row.Category, row.Style, row.Gender);
            if (picked != null) set.ByGender[row.Gender].Slots[row.Category] = picked.Style;
        }
        if (picked != null) using (_workspace.Silence()) _workspace.Select(picked);
        return true;
    }

    /// <summary>改当前性别那套的一个槽位（空 = 不穿）。样式按当前性别查。</summary>
    public void SetMannequinSlot(string category, string? styleName)
    {
        if (Array.IndexOf(MannequinState.Categories, category) < 0) return;
        StyleRow? picked = null;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            var gender = set.Gender;
            if (gender == null) return;
            if (!string.IsNullOrWhiteSpace(styleName))
            {
                picked = FindStyle(category, styleName, gender);
                if (picked == null) return;
            }
            set.ByGender[gender].Slots[category] = picked?.Style;
        }
        if (picked != null) using (_workspace.Silence()) _workspace.Select(picked);
        Commit(AppChange.Man | AppChange.StyleDoc, nameof(SetMannequinSlot), manChanged: true);
    }

    /// <summary>改当前性别那套的发型。</summary>
    public void SetMannequinHair(string? hair)
    {
        var value = string.IsNullOrWhiteSpace(hair) ? null : hair.Trim();
        lock (_gate)
        {
            var outfit = CurrentOutfitLocked();
            if (string.Equals(outfit.Hair, value, StringComparison.Ordinal)) return;
            outfit.Hair = value;
        }
        Commit(AppChange.Man, nameof(SetMannequinHair), manChanged: true);
    }

    /// <summary>
    /// 清空当前性别那套的所有装备（重置装备）——另一性别那套不动。
    /// **保留当前装备（选中的样式行）占着的那一格**：选中行时 `SelectStyleRow/OpenStyleRow` 会把它写进假人同一份七槽记录，
    /// 重置装备只清假人额外穿着的，不把当前装备一起清掉（行与激活那份同性别、同分类、槽位就是它才保留）。
    /// </summary>
    public void ResetMannequinSlots()
    {
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            var outfit = CurrentOutfitLocked();
            var keep = KeptSlotCategoryLocked(set, outfit);
            var changed = false;
            foreach (var category in MannequinState.Categories)
            {
                if (string.Equals(category, keep, StringComparison.Ordinal)) continue;
                if (outfit.Slots[category] == null) continue;
                outfit.Slots[category] = null;
                changed = true;
            }
            if (!changed) return;
        }
        Commit(AppChange.Man, nameof(ResetMannequinSlots), manChanged: true);
    }

    /// <summary>重置装备时保留的那一格：当前装备与激活那份同性别、同分类、槽位就是它 → 返回该分类；否则 null（全清）。</summary>
    private string? KeptSlotCategoryLocked(OutfitSet set, Outfit outfit)
    {
        var row = _workspace.Selected;
        if (row == null) return null;
        if (!string.Equals(row.Gender, set.Gender, StringComparison.Ordinal)) return null;
        if (Array.IndexOf(MannequinState.Categories, row.Category) < 0) return null;
        return outfit.Slots.TryGetValue(row.Category, out var slot) &&
               string.Equals(slot, row.Style, StringComparison.Ordinal)
            ? row.Category
            : null;
    }

    /// <summary>
    /// 整套穿上：先切到 NPC 本人性别那套，再一次设多个槽 + 发型；不改左侧「当前装备」。
    /// </summary>
    public bool ApplyCostume(NpcEntry? npc, NpcCostume costume)
    {
        var npcGender = MannequinState.GenderCode(npc?.Gender);
        var changed = false;
        lock (_gate)
        {
            var set = ActiveOutfitLocked();
            if (npcGender != null && !string.Equals(set.Gender, npcGender, StringComparison.Ordinal))
            {
                set.Gender = npcGender;
                changed = true;
            }
            var gender = set.Gender;
            if (gender == null) return false;
            var resolved = NpcCostumeMap.Resolve(_workspace.WorkingRows, gender, costume);
            var outfit = set.ByGender[gender];
            foreach (var category in MannequinState.Categories)
            {
                var name = resolved.TryGetValue(category, out var value) ? value : null;
                if (string.Equals(outfit.Slots[category], name, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = name;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(npc?.Hair) && !string.Equals(outfit.Hair, npc!.Hair, StringComparison.Ordinal))
            {
                outfit.Hair = npc.Hair;
                changed = true;
            }
        }
        if (changed) Commit(AppChange.Man, nameof(ApplyCostume), manChanged: true);
        return changed;
    }

    /// <summary>
    /// NPC 编辑的假人同步：把性别、发型与七槽直接设成 NPC 预览 那一份（槽值 null = 不穿；hair null/空 = 无发型），
    /// 不碰 Workspace.Selected、也不碰模拟那份。性别未知（null）→ 预览性别 null、两套槽与发型清空。
    /// </summary>
    public bool ApplyNpcPreset(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        var changed = ApplyNpcPresetNoCommit(gender, hair, slots);
        if (changed) Commit(AppChange.Man, nameof(ApplyNpcPreset), manChanged: true);
        return changed;
    }

    /// <summary>同上但不提交（NpcDoc 的 SyncMannequin 用：改动记到 pending，由 NpcDoc 一次提交带上 Man）。</summary>
    internal bool ApplyNpcPresetNoCommit(string? gender, string? hair, IReadOnlyDictionary<string, string?> slots)
    {
        var changed = false;
        lock (_gate)
        {
            if (gender is "M" or "F")
            {
                if (SetOutfitGenderNoCommit(_npcPreview, gender)) changed = true;
            }
            else if (_npcPreview.Gender != null)
            {
                // 性别未知（null）只有 NPC 预览这一条路：置 null，3D 不画身体
                _npcPreview.Gender = null;
                changed = true;
            }
            var g = _npcPreview.Gender;
            var outfit = _npcPreview.ByGender[g ?? "F"];
            foreach (var category in MannequinState.Categories)
            {
                string? next = null;
                if (Array.IndexOf(MannequinState.NpcPresetCategories, category) >= 0 && g != null &&
                    slots.TryGetValue(category, out var name) && !string.IsNullOrWhiteSpace(name))
                {
                    var row = _workspace.RowOf(name!, g);
                    if (row != null && string.Equals(row.Category, category, StringComparison.Ordinal)) next = name;
                }
                if (string.Equals(outfit.Slots[category], next, StringComparison.Ordinal)) continue;
                outfit.Slots[category] = next;
                changed = true;
            }
            var hairNext = g == null || string.IsNullOrWhiteSpace(hair) ? null : hair!.Trim();
            if (!string.Equals(outfit.Hair, hairNext, StringComparison.Ordinal))
            {
                outfit.Hair = hairNext;
                changed = true;
            }
            if (g == null)
            {
                foreach (var (key, other) in _npcPreview.ByGender)
                {
                    if (key == "F") continue;
                    foreach (var category in MannequinState.Categories)
                    {
                        if (other.Slots[category] == null) continue;
                        other.Slots[category] = null;
                        changed = true;
                    }
                    if (other.Hair != null) { other.Hair = null; changed = true; }
                }
            }
        }
        return changed;
    }

    /// <summary>清空 NPC 预览那份（两性别的七槽 + 发型），性别保留。</summary>
    public void ClearNpcPreview()
    {
        if (ClearNpcPreviewNoCommit()) Commit(AppChange.Man, nameof(ClearNpcPreview), manChanged: true);
    }

    internal bool ClearNpcPreviewNoCommit()
    {
        lock (_gate)
        {
            var changed = false;
            foreach (var outfit in _npcPreview.ByGender.Values)
            {
                foreach (var category in MannequinState.Categories)
                {
                    if (outfit.Slots[category] == null) continue;
                    outfit.Slots[category] = null;
                    changed = true;
                }
                if (outfit.Hair != null) { outfit.Hair = null; changed = true; }
            }
            return changed;
        }
    }
}
