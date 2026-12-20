using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using ReeLib;
using ReeLib.Chain;
using ReeLib.Chain2;
using ReeLib.Common;

namespace DD2OutfitEditor.Core;

/// <summary>链条节点：Chain1 没有坐标，靠 bone 的 rest 世界坐标；Chain2 带 jointHash/basePos。</summary>
public sealed record ChainNodeJson(
    uint? jointHash, string? bone, float[]? basePos, float radius, string shape);

/// <summary>一组挂件链条。matched=false 时 JS 跳过，inspect() 里带 reason。</summary>
public sealed record ChainGroupJson(
    string name, int nodeCount, string[] bones, bool matched, string? reason,
    ChainNodeJson[] nodes, float[] gravity, float damping, float springForce, float hardness);

public sealed record ChainJson(string name, ChainGroupJson[] groups, string? error = null);

/// <summary>
/// .chain 读取器。magic 是唯一判据：
///   chan = 0x6E616863 -> ReeLib.ChainFile（当前装备，节点无坐标）
///   chn2 = 0x326E6863 -> ReeLib.Chain2File（jointHash + basePos）
/// 其它 magic 返回空 groups，不抛异常。
/// </summary>
public static class ChainReader
{
    public const uint Chain1Magic = 0x6E616863; // "chan"
    public const uint Chain2Magic = 0x326E6863; // "chn2"

    private static readonly Regex TrailingIndex = new(@"_(\d+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static ChainJson Export(string name, byte[] bytes, string entryPath, IReadOnlyList<string> meshBones)
    {
        if (bytes.Length < 8)
            return new ChainJson(name, [], "bad_chain");

        var magic = BitConverter.ToUInt32(bytes, 4);
        try
        {
            return magic switch
            {
                Chain1Magic => ExportChain1(name, bytes, entryPath, meshBones),
                Chain2Magic => ExportChain2(name, bytes, entryPath, meshBones),
                _ => new ChainJson(name, [], "unknown_magic"),
            };
        }
        catch (Exception e)
        {
            AppPaths.Log($"Parsing chain {name} ({entryPath}) failed: {e.Message}");
            return new ChainJson(name, [], "parse_failed");
        }
    }

    /// <summary>Chain1：group.name 去末尾 _N，按 ChainNodes.Count 取 prefix_0..count-1。</summary>
    public static (string[] bones, bool matched, string? reason) MapChain1Bones(
        string groupName, int nodeCount, IReadOnlyList<string> meshBones)
    {
        var prefix = TrailingIndex.Replace(groupName, "");
        if (string.IsNullOrEmpty(prefix)) prefix = groupName;

        var set = new HashSet<string>(meshBones, StringComparer.Ordinal);
        var names = new string[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            var bone = prefix + "_" + i.ToString(CultureInfo.InvariantCulture);
            if (!set.Contains(bone))
                return (names, false, "missing_bone:" + bone);
            names[i] = bone;
        }

        var suffix = TrailingIndex.Match(groupName);
        if (suffix.Success && int.TryParse(suffix.Groups[1].Value, out var n) && n != nodeCount - 1)
            AppPaths.Log($"Chain group {groupName}: suffix index {n} != nodeCount-1 {nodeCount - 1}; using count");
        return (names, true, null);
    }

    private static ChainJson ExportChain1(string name, byte[] bytes, string path, IReadOnlyList<string> meshBones)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), path);
        var cf = new ChainFile(fh);
        cf.Read();
        var groups = cf.Groups.Select(group =>
        {
            var count = group.ChainNodes.Count;
            var (bones, matched, reason) = MapChain1Bones(group.name, count, meshBones);
            var nodes = new ChainNodeJson[count];
            for (var i = 0; i < count; i++)
            {
                var node = group.ChainNodes[i];
                nodes[i] = new ChainNodeJson(
                    null, matched ? bones[i] : null, null,
                    node.collisionRadius, node.collisionShape.ToString());
            }
            var s = SettingOf(group.Settings, field => field.gravity, field => field.damping,
                field => field.springForce, field => field.hardness);
            return new ChainGroupJson(group.name, count, bones, matched, reason, nodes, s.gravity, s.damping, s.spring, s.hardness);
        }).ToArray();
        return new ChainJson(name, groups);
    }

    private static ChainJson ExportChain2(string name, byte[] bytes, string path, IReadOnlyList<string> meshBones)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), path);
        var cf = new Chain2File(fh);
        cf.Read();

        var byHash = new Dictionary<uint, string>();
        foreach (var bone in meshBones)
        {
            var hash = MurMur3HashUtils.GetHash(bone);
            byHash.TryAdd(hash, bone);
        }

        var groups = cf.Groups.Select(group =>
        {
            var count = group.ChainNodes.Count;
            var bones = new string[count];
            var nodes = new ChainNodeJson[count];
            var matched = true;
            string? reason = null;
            for (var i = 0; i < count; i++)
            {
                var node = group.ChainNodes[i];
                byHash.TryGetValue(node.jointHash, out var bone);
                if (bone == null)
                {
                    matched = false;
                    reason ??= "unmatched_joint_hash:" + node.jointHash;
                }
                bones[i] = bone ?? "";
                nodes[i] = new ChainNodeJson(
                    node.jointHash, bone, new[] { node.basePos.X, node.basePos.Y, node.basePos.Z },
                    node.collisionRadius, node.collisionShape.ToString());
            }
            var s = SettingOf(group.Settings, field => field.gravity, field => field.damping,
                field => field.springForce, field => field.hardness);
            return new ChainGroupJson(group.name, count, bones, matched, reason, nodes, s.gravity, s.damping, s.spring, s.hardness);
        }).ToArray();
        return new ChainJson(name, groups);
    }

    private static (float[] gravity, float damping, float spring, float hardness) SettingOf<T>(
        T? setting, Func<ChainSettingBase, Vector3> gravity, Func<ChainSettingBase, float> damping,
        Func<ChainSettingBase, float> spring, Func<ChainSettingBase, float> hardness)
        where T : ChainSettingBase
    {
        if (setting == null) return ([0, -9.8f, 0], 0.047f, 0.03f, 0f);
        var g = gravity(setting);
        return ([g.X, g.Y, g.Z], damping(setting), spring(setting), hardness(setting));
    }
}
