using System.Globalization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>NPC 编辑树子项的类别：外观（外观级：头发 / 体型 / 脸部）或防具（套级：槽位）。</summary>
public enum NpcLeafKind
{
    Appearance,
    Costume,
}

/// <summary>一个子项（叶子行）的键：哪只 NPC、哪类、第几份（外观下标 / 套下标，0 起）。</summary>
public readonly record struct NpcLeafRef(uint NpcId, NpcLeafKind Kind, int Index);

/// <summary>叶子键的唯一字符串形式（选中集 / 剪枝 / 界面 @key 共用）：`{npcId}|a|{app}` / `{npcId}|c|{costume}`。</summary>
public static class NpcLeafKeys
{
    public static string Of(NpcLeafRef leaf)
    {
        var kind = leaf.Kind == NpcLeafKind.Appearance ? 'a' : 'c';
        return leaf.NpcId.ToString(CultureInfo.InvariantCulture) + "|" + kind + "|" +
               leaf.Index.ToString(CultureInfo.InvariantCulture);
    }

    public static bool TryParse(string? key, out NpcLeafRef leaf)
    {
        leaf = default;
        if (string.IsNullOrEmpty(key)) return false;
        var parts = key.Split('|');
        if (parts.Length != 3) return false;
        if (!uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return false;
        if (parts[1] != "a" && parts[1] != "c") return false;
        if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return false;
        leaf = new NpcLeafRef(id, parts[1] == "a" ? NpcLeafKind.Appearance : NpcLeafKind.Costume, index);
        return true;
    }
}

/// <summary>
/// 编辑树里的一行子项：外观叶子 <see cref="Name"/> = 该外观真名（没真名 null → 界面显示 `p{N}`，N = 下标 + 1）；
/// 防具叶子 <see cref="Name"/> 恒为 null（界面显示 `套装 N`，N = 下标 + 1）。
/// </summary>
public sealed record NpcEditLeaf(NpcLeafRef Ref, string? Name);

/// <summary>
/// 编辑树的一组（一只改过的 NPC）：父行 = 编号（<see cref="NpcEntry.IdLabel"/>），不显示名称（名字挂在外观上）；
/// <see cref="GenderCode"/> = 第一份外观的性别码 "F"/"M"/null（导出弹窗男女筛选用）；<see cref="AppearanceCount"/> = 外观数（收藏画金用）；
/// <see cref="Leaves"/> = 只列有改动的那几项：先外观（下标升序）再防具（套号升序）。
/// </summary>
public sealed record NpcEditGroup(
    uint NpcId, string Label, string? GenderCode, int AppearanceCount, IReadOnlyList<NpcEditLeaf> Leaves);

/// <summary>父行的选中态三档：未选 / 部分选中 / 全选。</summary>
public enum NpcGroupCheck
{
    None,
    Partial,
    All,
}

/// <summary>展开后的平铺行（父行 = <see cref="Leaf"/> 为 null，子行 = 那一个叶子）：范围选 / 点击落点都按它算。</summary>
public readonly record struct NpcTreeRow(NpcEditGroup Group, NpcEditLeaf? Leaf)
{
    public bool IsGroup => Leaf == null;
}

/// <summary>
/// NPC 编辑树的选中纯逻辑（组件 <c>NpcEditTree</c> 与单测共用）：
/// 选中集 = 叶子键集合；父行 = 全选 / 全不选它的全部叶子；子行 = 单叶切换；Shift+点 = 锚点到这行的范围（替换选区）。
/// </summary>
public static class NpcEditTreeLogic
{
    /// <summary>把树按显示顺序摊平成行（每组：父行 + 它的叶子行）。</summary>
    public static IReadOnlyList<NpcTreeRow> Flatten(IReadOnlyList<NpcEditGroup> groups)
    {
        var rows = new List<NpcTreeRow>();
        foreach (var group in groups)
        {
            rows.Add(new NpcTreeRow(group, null));
            foreach (var leaf in group.Leaves) rows.Add(new NpcTreeRow(group, leaf));
        }
        return rows;
    }

    /// <summary>这一组现在的选中态：叶子全选 = All、一个没选 = None、其余 = Partial（没有叶子的组算 None）。</summary>
    public static NpcGroupCheck CheckOf(IReadOnlySet<string> selected, NpcEditGroup group)
    {
        if (group.Leaves.Count == 0) return NpcGroupCheck.None;
        var hit = 0;
        foreach (var leaf in group.Leaves)
            if (selected.Contains(NpcLeafKeys.Of(leaf.Ref))) hit++;
        return hit == 0 ? NpcGroupCheck.None : hit == group.Leaves.Count ? NpcGroupCheck.All : NpcGroupCheck.Partial;
    }

    /// <summary>点父行：已全选 → 全不选；未选或部分选中 → 全选。</summary>
    public static void ToggleGroup(HashSet<string> selected, NpcEditGroup group)
    {
        if (CheckOf(selected, group) == NpcGroupCheck.All)
        {
            foreach (var leaf in group.Leaves) selected.Remove(NpcLeafKeys.Of(leaf.Ref));
            return;
        }
        foreach (var leaf in group.Leaves) selected.Add(NpcLeafKeys.Of(leaf.Ref));
    }

    /// <summary>点子行：切换这一个叶子。</summary>
    public static void ToggleLeaf(HashSet<string> selected, NpcLeafRef leaf)
    {
        var key = NpcLeafKeys.Of(leaf);
        if (!selected.Remove(key)) selected.Add(key);
    }

    /// <summary>
    /// Shift+点：清空选区后把 <paramref name="fromRow"/>..<paramref name="toRow"/>（平铺行下标，含两端）覆盖的叶子全选上
    /// —— 父行 = 它的全部叶子、子行 = 那一个叶子。
    /// </summary>
    public static void SelectRange(HashSet<string> selected, IReadOnlyList<NpcTreeRow> rows, int fromRow, int toRow)
    {
        selected.Clear();
        if (rows.Count == 0) return;
        var lo = Math.Clamp(Math.Min(fromRow, toRow), 0, rows.Count - 1);
        var hi = Math.Clamp(Math.Max(fromRow, toRow), 0, rows.Count - 1);
        for (var i = lo; i <= hi; i++)
        {
            var row = rows[i];
            if (row.IsGroup)
            {
                foreach (var leaf in row.Group.Leaves) selected.Add(NpcLeafKeys.Of(leaf.Ref));
            }
            else
            {
                selected.Add(NpcLeafKeys.Of(row.Leaf!.Ref));
            }
        }
    }

    /// <summary>一组里的全部叶子键（全选 / 计数用）。</summary>
    public static IEnumerable<string> KeysOf(NpcEditGroup group) => group.Leaves.Select(leaf => NpcLeafKeys.Of(leaf.Ref));

    /// <summary>把选中键集合按 NPC 分组还原成叶子引用（修改管理按叶子保存 / 恢复用）。</summary>
    public static IEnumerable<IGrouping<uint, NpcLeafRef>> ByNpc(IEnumerable<string> keys)
    {
        var leaves = new List<NpcLeafRef>();
        foreach (var key in keys)
            if (NpcLeafKeys.TryParse(key, out var leaf)) leaves.Add(leaf);
        return leaves.GroupBy(leaf => leaf.NpcId);
    }

    /// <summary>外观叶子的显示名：有真名用真名、没真名 `p{N}`（N 从 1 起）。</summary>
    public static string AppearanceText(NpcEditLeaf leaf) =>
        string.IsNullOrEmpty(leaf.Name)
            ? "p" + (leaf.Ref.Index + 1).ToString(CultureInfo.InvariantCulture)
            : leaf.Name!;
}
