using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 体型滑块目录：只读 wwwroot/data/body-sliders.json（v2，tools/build-body-sliders-from-edittable.py 从 pak 的 EditTable 源表重建）。
/// 这里只提供 UI 需要的 key/文案/分类/范围，真正的 TRS 在 JS body.js 里按关节写。
/// </summary>
/// <summary>
/// 一条体型滑块。Min/Max = 工具滑块的实际范围（内部量程折回 UI 刻度；胸部聚拢 −100..100，身高 140..215）；
/// UiMin/UiMax = `ui_range`（游戏 UI 能拖的范围；缺省 = Min/Max：身高 160..215、胸部聚拢 0..100）；
/// Step = 滑块步长（胸部聚拢 0.5，其余 1）；Ui2fA/Ui2fB = 顶层 `ui2f[key]`（默认恒等 1,0）。
/// 换算见 BodySliderMath。
/// </summary>
public sealed record BodySliderDef(
    string Key, string Label, string Category, string Section, string Subsection,
    double Min, double Max, double Neutral, int Order, string[] Drives, bool Hidden,
    uint Hash = 0, double Step = 1, double UiMin = double.NaN, double UiMax = double.NaN,
    double Ui2fA = 1, double Ui2fB = 0)
{
    public double UiRangeMin => double.IsNaN(UiMin) ? Min : UiMin;
    public double UiRangeMax => double.IsNaN(UiMax) ? Max : UiMax;
}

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
            var ui2f = new Dictionary<string, (double A, double B)>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty("ui2f", out var u2) && u2.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in u2.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() == 2)
                        ui2f[prop.Name] = (prop.Value[0].GetDouble(), prop.Value[1].GetDouble());
            }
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
                var min = Num("min", -100);
                var max = Num("max", 100);
                var uiMin = min;
                var uiMax = max;
                if (item.TryGetProperty("ui_range", out var ur) && ur.ValueKind == JsonValueKind.Array && ur.GetArrayLength() == 2)
                {
                    uiMin = ur[0].GetDouble();
                    uiMax = ur[1].GetDouble();
                }
                var (a, b) = ui2f.TryGetValue(key, out var m) ? m : (1.0, 0.0);
                list.Add(new BodySliderDef(
                    key, Get("label"), Get("category"), Get("section"), Get("subsection"),
                    min, max, Num("neutral", 0), (int)Num("order", 0), Drives(), Hidden(), Hash(),
                    Num("step", 1), uiMin, uiMax, a, b));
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
