using ReeLib;

namespace DD2OutfitEditor.Core;

public sealed record ClspInfo(int presets, string[] shapes);
public sealed record GpucInfo(int meshes, uint meshHash, uint meshHash2, int deformBones, int lodCount, bool matches);
public sealed record ChainInfo(int groups, int nodes, string[] names);
public sealed record CompanionDepsInfo(string mesh, ClspInfo? clsp, GpucInfo? gpuc, ChainInfo? chain, uint meshHash, string? error = null);

/// <summary>
/// 解析伴随文件的**内部**：clsp = 碰撞体预设，gpuc = 布料 GPU 参数（内含网格哈希），
/// chain = 骨骼链定义。这样“该不该开布料/骨骼链”就有依据，而不是只看文件存不存在。
/// </summary>
public static class CompanionReader
{
    public static CompanionDepsInfo Read(GameFiles files, string meshName)
    {
        var meshHash = StylesBuilder.HashName(meshName);
        ClspInfo? clsp = null;
        GpucInfo? gpuc = null;
        ChainInfo? chain = null;
        string? error = null;

        try
        {
            var b = files.Read(meshName, "clsp");
            if (b != null)
            {
                using var fh = new FileHandler(new MemoryStream(b), files.PathOf(meshName, "clsp")!);
                var f = new ClspFile(fh);
                f.Read();
                var shapes = f.Presets.Select(p => p.ShapeType.ToString()).Distinct().ToArray();
                clsp = new ClspInfo(f.Presets.Count, shapes);
            }
        }
        catch (Exception e) { error = "clsp: " + e.Message; }

        try
        {
            var b = files.Read(meshName, "gpuc");
            if (b != null)
            {
                using var fh = new FileHandler(new MemoryStream(b), files.PathOf(meshName, "gpuc")!);
                var f = new GpucFile(fh);
                f.Read();
                var h1 = f.Header.meshResourcePathHash;
                var h2 = f.Header.meshResourcePathHash2;
                gpuc = new GpucInfo(1, h1, h2, f.Header.numDeformBones, f.Header.lodCount,
                                    h1 == meshHash || h2 == meshHash);
            }
        }
        catch (Exception e) { error = (error ?? "") + " gpuc: " + e.Message; }

        try
        {
            var b = files.Read(meshName, "chain");
            if (b != null)
            {
                using var fh = new FileHandler(new MemoryStream(b), files.PathOf(meshName, "chain")!);
                var f = new ChainFile(fh);
                f.Read();
                var groups = f.Groups?.Count ?? 0;
                var nodes = f.Groups?.Sum(g => g.ChainNodes?.Count() ?? 0) ?? 0;
                var names = f.Groups?.Select(g => g.name).Where(n => !string.IsNullOrEmpty(n)).Take(8).ToArray() ?? [];
                chain = new ChainInfo(groups, nodes, names);
            }
        }
        catch (Exception e) { error = (error ?? "") + " chain: " + e.Message; }

        return new CompanionDepsInfo(meshName, clsp, gpuc, chain, meshHash, error);
    }
}
