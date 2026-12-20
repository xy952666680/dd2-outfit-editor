using System.Numerics;

namespace DD2OutfitEditor.Core;

/// <summary>掩码可见性：假人装配与单件预览共用同一份判定。</summary>
public static class MaskView
{
    /// <summary>
    /// 掩码是否允许某个分组可见。空 / "U" / 解析失败 / gid 越界都视为可见，
    /// 与原预览 applyMask 的“解析不了就全可见”同口径。
    /// </summary>
    public static bool Allows(string? raw, int gid)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            string.Equals(raw.Trim(), "U", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!WorkspaceState.TryParseMask(raw, out var mask)) return true;
        if (gid is < 0 or > 63) return true;
        return (mask & (1UL << gid)) != 0;
    }

    /// <summary>
    /// 当前掩码 + 网格 gid 列表 → 每个 gid 是否可见。
    /// <paramref name="mode"/> 为 "main"/"sub"：gids 应是该模式下实际显示网格的 gid；
    /// 主件模式下追加的子件网格由岛按 userData.sub 强制可见，不放进本字典。
    /// </summary>
    public static Dictionary<int, bool> Compute(string? raw, IEnumerable<int>? gids, string? mode)
    {
        // 主/子模式对“本网格的 gid 掩码”判定一致；mode 仅说明调用上下文。
        _ = mode;
        var visible = new Dictionary<int, bool>();
        if (gids == null) return visible;
        foreach (var gid in gids)
        {
            if (!visible.ContainsKey(gid)) visible[gid] = Allows(raw, gid);
        }
        return visible;
    }

    /// <summary>
    /// 把位表里的组名/组值整理成「其他」页可显示的组表。旧版 groupsOf
    /// 在表缺失时退化为 0..31；这里保持同一行为，并把组掩码提前算好。
    /// </summary>
    public static IReadOnlyList<ExtraMaskGroup> Groups(
        string? groupEnum,
        IReadOnlyDictionary<string, object[][]>? flags)
    {
        var groups = new List<ExtraMaskGroup>();
        if (!string.IsNullOrEmpty(groupEnum) && flags != null &&
            flags.TryGetValue(groupEnum, out var entries))
        {
            foreach (var entry in entries)
            {
                if (entry is not { Length: >= 2 }) continue;

                var name = entry[0]?.ToString() ?? "";
                if (string.Equals(name, "ALL", StringComparison.Ordinal)) continue;
                if (!WorkspaceState.TryParseMask(entry[1]?.ToString(), out var value) || value == 0)
                    continue;

                var bit = 63 - BitOperations.LeadingZeroCount(value);
                var mask = 1UL << bit;
                groups.Add(new ExtraMaskGroup(bit, name, mask));
            }
        }

        if (groups.Count == 0)
        {
            return Enumerable.Range(0, 32)
                .Select(bit => new ExtraMaskGroup(bit, "", 1UL << bit))
                .ToArray();
        }

        return groups.OrderBy(group => group.Bit).ToArray();
    }
}
