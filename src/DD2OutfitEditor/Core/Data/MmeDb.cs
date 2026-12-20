using System.Text.Json;

namespace DD2OutfitEditor.Core;

/* 游戏目录里 MeshModEnabler 的数据库：reframework/data/MeshModEnabler/database/<分类>/<性别>/<Style>.json
   这些 JSON 是「已经装进游戏里的 MME 修改」，探针读内存时读到的是覆盖后的值 ——
   所以只要这里存在条目，探针导出的“原值”就已经不是原版了，必须让用户知道。 */
public sealed record MmeEntry(string style, string gender, string category, string relPath, string[] keys);

public static class MmeDb
{
    public static string DirOf(string? gameDir) =>
        string.IsNullOrWhiteSpace(gameDir) ? "" :
        Path.Combine(gameDir, "reframework", "data", "MeshModEnabler", "database");

    public static MmeEntry[] Scan(string? gameDir)
    {
        var dir = DirOf(gameDir);
        if (!Directory.Exists(dir)) return [];
        var list = new List<MmeEntry>();
        foreach (var f in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
        {
            try
            {
                var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                var segs = rel.Split('/');
                var style = Path.GetFileNameWithoutExtension(f);
                var gender = segs.Length >= 2 ? segs[^2] : "";
                var category = segs.Length >= 3 ? segs[^3] : "";
                string[] keys = [];
                using (var doc = JsonDocument.Parse(File.ReadAllText(f)))
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
                list.Add(new MmeEntry(style, gender, category, rel, keys));
            }
            catch { /* 坏 JSON 跳过 */ }
        }
        return list.OrderBy(x => x.relPath).ToArray();
    }
}
