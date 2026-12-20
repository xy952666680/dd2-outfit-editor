namespace DD2OutfitEditor.Core;

/// <summary>筛选条上可以单独锁定的字段。</summary>
public enum FilterField
{
    Category,
    Part,
    Gender,
}

/// <summary>
/// 谁锁的。这里只留稳定键：文案在 <c>Language/*.json</c> 的 <c>filter.lock.*</c>，
/// 组件只做「原因 → 文案键」的映射。
/// </summary>
public enum FilterLockReason
{
    /// <summary>3D 假人已选性别。</summary>
    Mannequin,

    /// <summary>跟着已选的目标组件（批量右栏，只读镜像）。</summary>
    TargetComponent,

    /// <summary>设置里的「跨装备锁定」。</summary>
    CrossEquip,
}

public readonly record struct FilterLock(FilterField Field, FilterLockReason Reason);

/// <summary>
/// 一个筛选面的全部事实：当前生效值、哪些字段被锁（谁锁的）、能从哪些值里选。
///
/// 三件事分开记：
/// <list type="bullet">
/// <item>值 = 用户意图（存在各自的 owner 里：<c>ListState</c> / <c>BatchSession</c> / 字段面板的 override）；</item>
/// <item>锁 = 派生，随上下文变（假人性别、目标组件、跨装备锁定），所以不存；</item>
/// <item>候选 = 派生（快照分类 / 分类下的部位），也不存。</item>
/// </list>
///
/// 规则只在这里：组件不许再写 <c>Mannequin.Gender ?? …</c> 这类推导（arch-lint A9），
/// 也不许自己把「部位属于分类」再判一遍。
/// </summary>
public sealed record FilterScope(
    StyleFilterState Value,
    IReadOnlyList<FilterLock> Locks,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Parts,
    bool ShowPart,
    bool ShowAllParts = false)
{
    public static readonly FilterScope Empty = new(StyleFilterState.Empty, [], [], [], ShowPart: false);

    /// <summary>候选集的指纹：下拉的 <c>@key</c> 要带上它，否则候选变了 DOM 不重建（值会落到第一项）。</summary>
    public string OptionsKey { get; } =
        string.Join('\u001f', Categories) + '\u001e' + string.Join('\u001f', Parts);

    public bool IsLocked(FilterField field) =>
        Locks.Any(lockItem => lockItem.Field == field);

    public FilterLockReason? ReasonOf(FilterField field)
    {
        foreach (var lockItem in Locks)
        {
            if (lockItem.Field == field) return lockItem.Reason;
        }
        return null;
    }

    /// <summary>整条只读（目标组件那一栏：三个框都不能动）。</summary>
    public bool AllLocked => IsLocked(FilterField.Category) && IsLocked(FilterField.Part) &&
                             IsLocked(FilterField.Gender);

    /// <summary>
    /// 网格列表（左栏）：行级筛选，没有部位；性别跟着 3D 假人。
    /// </summary>
    public static FilterScope ForRows(string category, string? gender, string? mannequinGender,
        IReadOnlyList<string> categories)
    {
        var locks = new List<FilterLock>();
        var value = gender ?? "";
        if (!string.IsNullOrEmpty(mannequinGender))
        {
            value = mannequinGender;
            locks.Add(new FilterLock(FilterField.Gender, FilterLockReason.Mannequin));
        }

        return new FilterScope(new StyleFilterState(category, "", value), locks, categories, [], ShowPart: false);
    }

    /// <summary>
    /// 主界面字段面板的两个小筛选框：默认跟随当前件（分类 = 选中件分类，部位 = 当前部位）。
    /// 换分类后部位要落在新分类里：当前部位不在新分类就取第一个（和旧行为一致）。
    /// </summary>
    public static FilterScope ForItem(string? overrideCategory, string? overridePart,
        string rowCategory, string rowPart, bool crossEquipLock,
        IReadOnlyList<string> categories, IReadOnlyList<string> parts)
    {
        var category = string.IsNullOrEmpty(overrideCategory) ? rowCategory : overrideCategory;

        string part;
        if (!string.IsNullOrEmpty(overridePart))
        {
            part = overridePart;
        }
        else if (parts.Contains(rowPart, StringComparer.Ordinal))
        {
            part = rowPart;
        }
        else
        {
            part = parts.Count > 0 ? parts[0] : "";
        }

        var locks = new List<FilterLock>();
        if (crossEquipLock)
        {
            locks.Add(new FilterLock(FilterField.Category, FilterLockReason.CrossEquip));
            locks.Add(new FilterLock(FilterField.Part, FilterLockReason.CrossEquip));
        }

        return new FilterScope(new StyleFilterState(category, part, ""), locks, categories, parts, ShowPart: true);
    }

    /// <summary>
    /// 批量·原组件：三筛都能改，但部位必须属于所选分类；性别跟着 3D 假人。
    /// </summary>
    public static FilterScope ForBatchSource(string? category, string? part, string? gender,
        string? mannequinGender, IReadOnlyList<string> categories, IReadOnlyList<string> parts)
    {
        var categoryValue = category ?? "";
        var partValue = part ?? "";
        if (partValue.Length > 0 && parts.Count > 0 && !parts.Contains(partValue, StringComparer.Ordinal))
        {
            partValue = "";
        }

        var locks = new List<FilterLock>();
        var genderValue = gender ?? "";
        if (!string.IsNullOrEmpty(mannequinGender))
        {
            genderValue = mannequinGender;
            locks.Add(new FilterLock(FilterField.Gender, FilterLockReason.Mannequin));
        }

        return new FilterScope(new StyleFilterState(categoryValue, partValue, genderValue), locks, categories, parts,
            ShowPart: true, ShowAllParts: true);
    }

    /// <summary>
    /// 批量·目标组件。锁不锁由「跨装备锁定」开关决定，这也是唯一一套锁语义：
    /// <list type="bullet">
    /// <item>锁定（默认）：只读镜像 —— 显示已选目标件自己的分类/部位/性别，不能跨装备挑；</item>
    /// <item>解锁：三个框可改，目标组件可以来自别的装备（跨装备替换）。</item>
    /// </list>
    /// </summary>
    public static FilterScope ForBatchTarget(string? category, string? part, string? gender, bool crossEquipLock,
        IReadOnlyList<string> categories, IReadOnlyList<string> parts)
    {
        var locks = new List<FilterLock>();
        if (crossEquipLock)
        {
            locks.Add(new FilterLock(FilterField.Category, FilterLockReason.CrossEquip));
            locks.Add(new FilterLock(FilterField.Part, FilterLockReason.CrossEquip));
            locks.Add(new FilterLock(FilterField.Gender, FilterLockReason.CrossEquip));
        }

        return new FilterScope(new StyleFilterState(category ?? "", part ?? "", gender ?? ""), locks, categories, parts,
            ShowPart: true, ShowAllParts: true);
    }
}
