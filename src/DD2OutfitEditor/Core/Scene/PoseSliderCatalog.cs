using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 姿势滑块目录：只读 wwwroot/data/pose-sliders.json（由游戏 Pretender 标定导出）。
/// 这里只提供 UI 需要的 key/文案/范围；真正的骨偏移在 JS pose.js 里按采样点插值。
/// </summary>
public sealed record PoseSliderDef(string Key, string Label, double Min, double Max, double Neutral, int Order);

public static class PoseSliderCatalog
{
    public static IReadOnlyList<PoseSliderDef> Sliders { get; } = Load();

    public static bool Empty => Sliders.Count == 0;

    private static IReadOnlyList<PoseSliderDef> Load()
    {
        try
        {
            var bytes = WebAssets.Read("data/pose-sliders.json");
            if (bytes == null) return [];
            using var doc = JsonDocument.Parse(bytes);
            if (!doc.RootElement.TryGetProperty("fields", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return [];
            var list = new List<PoseSliderDef>();
            foreach (var item in arr.EnumerateArray())
            {
                string Get(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? "" : "";
                double Num(string name, double d) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
                    ? v.GetDouble() : d;
                var key = Get("key");
                if (string.IsNullOrEmpty(key)) continue;
                list.Add(new PoseSliderDef(key, Get("label"), Num("min", -1), Num("max", 1),
                    Num("neutral", 0), list.Count));
            }
            return list;
        }
        catch (Exception e)
        {
            AppPaths.Log("PoseSliderCatalog load failed: " + e.Message);
            return [];
        }
    }
}
