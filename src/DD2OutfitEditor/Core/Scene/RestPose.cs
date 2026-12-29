using System.Collections.Concurrent;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 性别对应的 T-pose（静态默认姿势）局部旋转表：骨名 → (x,y,z,w)。
/// 来源是身体网格 `body_000_f` / `body_000_m` 的 boneRest，不是任何动画的首帧。
/// 用途：判断一条动作的四肢是不是「就停在 T-pose」——游戏里不会这么播，说明它只是局部叠加层。
/// </summary>
public static class RestPose
{
    /// <summary>缓存绑数据代次（`AppHost.LoadGeneration`）：换游戏目录 / 重载后旧 pak 的 rest pose 不能再用。</summary>
    private static readonly ConcurrentDictionary<string, (long Generation, Dictionary<string, float[]> Map)> Cache =
        new(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, float[]> Quats(AppHost host, string? gender)
    {
        var suffix = string.Equals(gender, "M", StringComparison.OrdinalIgnoreCase) ? "m" : "f";
        var generation = host.LoadGeneration;
        if (Cache.TryGetValue(suffix, out var cached) && cached.Generation == generation && cached.Map.Count > 0)
            return cached.Map;
        // 启动早期 pak 还没挂上时会读到空表：不要缓存空结果，否则之后永远拿空的
        var loaded = Load(host, "body_000_" + suffix);
        if (loaded.Count > 0) Cache[suffix] = (generation, loaded);
        return loaded;
    }

    private static Dictionary<string, float[]> Load(AppHost host, string meshName)
    {
        var map = new Dictionary<string, float[]>(StringComparer.Ordinal);
        try
        {
            var bytes = host.Files.Read(meshName, "mesh");
            if (bytes == null) return map;
            var path = host.Files.PathOf(meshName, "mesh") ?? meshName;
            var (names, rest) = MeshReader.BoneRestOf(bytes, path);
            if (rest == null || rest.Length != names.Length * 10) return map;
            for (var i = 0; i < names.Length; i++)
            {
                var o = i * 10 + 3;      // pos(3) 之后是 quat(4)
                map[names[i]] = [rest[o], rest[o + 1], rest[o + 2], rest[o + 3]];
            }
        }
        catch (Exception e)
        {
            AppPaths.Log("RestPose load failed: " + e.Message);
        }
        return map;
    }

    /// <summary>两个四元数的夹角（度）。</summary>
    public static double AngleDeg(float[] a, float[] b)
    {
        if (a.Length < 4 || b.Length < 4) return 0;
        var dot = Math.Abs((double)a[0] * b[0] + (double)a[1] * b[1] + (double)a[2] * b[2] + (double)a[3] * b[3]);
        if (dot > 1) dot = 1;
        return 2 * Math.Acos(dot) * 180 / Math.PI;
    }
}
