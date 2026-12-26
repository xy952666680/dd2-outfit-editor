using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 体型滑块目录：只读 wwwroot/data/body-sliders.json（v2，tools/build-body-sliders-from-edittable.py 从 pak 的 EditTable 源表重建）。
/// 这里只提供 UI 需要的 key/文案/分类/范围，真正的 TRS 在 JS body.js 里按关节写。
/// </summary>
public sealed record BodySliderDef(
    string Key, string Label, string Category, string Section, string Subsection,
    double Min, double Max, double Neutral, int Order, string[] Drives, bool Hidden,
    uint Hash = 0);

public static class BodySliderCatalog
{
    public static readonly (string Id, string Label)[] Categories =
    [
        ("body", "身体"), ("head", "头部"), ("upper", "上半身"), ("lower", "下半身"),
    ];

    public static IReadOnlyList<BodySliderDef> Sliders { get; } = Load();

    /// <summary>
    /// 「脸部位置」`Face_General_Face__Up__1__Down` 的哈希（= 表里 `BodyEditID` 枚举值）：它在 NPC 表里存
    /// `_FaceEdit`（不在 `_BodyEdit`），NPC 表读体型时单独取这一条。哈希只住 `body-sliders.json`。
    /// </summary>
    public static uint FacePositionHash { get; } =
        Sliders.FirstOrDefault(s => string.Equals(s.Key, "Face_General_Face__Up__1__Down", StringComparison.Ordinal))?.Hash ?? 0;

    public static IReadOnlyList<BodySliderDef> InCategory(string category) =>
        Sliders.Where(s => !s.Hidden && string.Equals(s.Category, category, StringComparison.Ordinal))
            .OrderBy(s => s.Order).ToArray();

    private static IReadOnlyList<BodySliderDef> Load()
    {
        try
        {
            var bytes = WebAssets.Read("data/body-sliders.json");
            if (bytes == null) return [];
            using var doc = JsonDocument.Parse(bytes);
            if (!doc.RootElement.TryGetProperty("sliders", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return [];
            var list = new List<BodySliderDef>();
            foreach (var item in arr.EnumerateArray())
            {
                string Get(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? "" : "";
                double Num(string name, double d) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
                    ? v.GetDouble() : d;
                string[] Drives() => item.TryGetProperty("drives", out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                    : [];
                bool Hidden() => item.TryGetProperty("hidden", out var v) && v.ValueKind == JsonValueKind.True;
                uint Hash() => item.TryGetProperty("hash", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out var h) ? h : 0u;
                var key = Get("key");
                if (string.IsNullOrEmpty(key)) continue;
                list.Add(new BodySliderDef(
                    key, Get("label"), Get("category"), Get("section"), Get("subsection"),
                    Num("min", -100), Num("max", 100), Num("neutral", 0), (int)Num("order", 0), Drives(), Hidden(), Hash()));
            }
            return list;
        }
        catch (Exception e)
        {
            AppPaths.Log("BodySliderCatalog load failed: " + e.Message);
            return [];
        }
    }
}
