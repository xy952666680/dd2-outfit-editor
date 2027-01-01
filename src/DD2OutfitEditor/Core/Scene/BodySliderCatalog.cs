using System.Text.Json;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 体型滑块目录：只读 wwwroot/data/body-sliders.json（v2，tools/build-body-sliders-from-edittable.py 从 pak 的 EditTable 源表重建）。
/// 这里只提供 UI 需要的 key/分类/范围（显示名走语言包 mq.slider.&lt;key&gt;，数据文件里不存文案），真正的 TRS 在 JS body.js 里按关节写。
/// </summary>
/// <summary>
/// 一条体型滑块。Min/Max/Neutral = 游戏 UI 能拖的范围（绿段；身高 160..215、胸部聚拢 0..100、其余 ±100）；
/// Step = 滑块步长（胸部聚拢 0.5，其余 1）；GainF/GainM = `gain`（UI ±100 实际走完量程的几成 = 实测Δs/表Δs）；
/// RangeF/MMin/Max = `range`（工具滑块范围 = 内部量程按 gain/ui2f 折回 UI，缺省 = Min/Max）；
/// Ui2fA/Ui2fB = 顶层 `ui2f[key]`（默认恒等 1,0）。换算见 BodySliderMath。
/// </summary>
public sealed record BodySliderDef(
    string Key, string Category, string Section, string Subsection,
    double Min, double Max, double Neutral, int Order, string[] Drives, bool Hidden,
    uint Hash = 0, double Step = 1, double Ui2fA = 1, double Ui2fB = 0,
    double GainF = 1, double GainM = 1,
    double RangeFMin = double.NaN, double RangeFMax = double.NaN,
    double RangeMMin = double.NaN, double RangeMMax = double.NaN,
    double SourceLo = double.NaN, double SourceHi = double.NaN,
    string[]? Genders = null)
{
    /// <summary>该性别（"M" 只认 M，其余按 F）的工具滑块范围下界。</summary>
    public double RangeMin(string? gender) =>
        gender == "M" ? (double.IsNaN(RangeMMin) ? Min : RangeMMin) : (double.IsNaN(RangeFMin) ? Min : RangeFMin);
    /// <summary>该性别的工具滑块范围上界。</summary>
    public double RangeMax(string? gender) =>
        gender == "M" ? (double.IsNaN(RangeMMax) ? Max : RangeMMax) : (double.IsNaN(RangeFMax) ? Max : RangeFMax);
    /// <summary>该性别的 gain（UI ±100 实际走完量程的几成）。</summary>
    public double Gain(string? gender) => gender == "M" ? GainM : GainF;

    /// <summary>该性别有没有这条滑块（`body-sliders.json` 的 `genders`；源表里该性别没有这条 edit 就是没有，如男性缺胸部聚拢 / 胸部位置）。</summary>
    public bool Available(string? gender) =>
        Genders is null || Genders.Length == 0 || Genders.Contains(gender == "M" ? "M" : "F", StringComparer.Ordinal);
}

public static class BodySliderCatalog
{
    // 分类 → 语言包键（Core 不硬编码中文，UI 用 L.T(LabelKey)）
    public static readonly (string Id, string LabelKey)[] Categories =
    [
        ("body", "mq.bodyCat.body"), ("head", "mq.bodyCat.head"),
        ("upper", "mq.bodyCat.upper"), ("lower", "mq.bodyCat.lower"),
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
                // 一条坏记录不能拖掉整张表：逐条兜底，跳过坏的
                try
                {
                    string Get(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? "" : "";
                double Num(string name, double d) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
                    ? v.GetDouble() : d;
                string[] Drives() => item.TryGetProperty("drives", out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                    : [];
                bool Hidden() => item.TryGetProperty("hidden", out var v) && v.ValueKind == JsonValueKind.True;
                string[]? Genders() => item.TryGetProperty("genders", out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                    : null;
                uint Hash() => item.TryGetProperty("hash", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out var h) ? h : 0u;
                var key = Get("key");
                if (string.IsNullOrEmpty(key)) continue;
                var min = Num("min", -100);
                var max = Num("max", 100);
                var (a, b) = ui2f.TryGetValue(key, out var m) ? m : (1.0, 0.0);
                double Pair(string obj, string field, bool upper)
                {
                    if (!item.TryGetProperty(obj, out var o) || o.ValueKind != JsonValueKind.Object) return double.NaN;
                    if (!o.TryGetProperty(field, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() != 2) return double.NaN;
                    return arr[upper ? 1 : 0].GetDouble();
                }
                double GainOf(string g) =>
                    item.TryGetProperty("gain", out var go) && go.ValueKind == JsonValueKind.Object
                    && go.TryGetProperty(g, out var gv) && gv.ValueKind == JsonValueKind.Number ? gv.GetDouble() : 1;
                var srcLo = double.NaN;
                var srcHi = double.NaN;
                if (item.TryGetProperty("source_range", out var src) && src.ValueKind == JsonValueKind.Array && src.GetArrayLength() == 3)
                {
                    srcLo = src[0].GetDouble();
                    srcHi = src[2].GetDouble();
                }
                list.Add(new BodySliderDef(
                    key, Get("category"), Get("section"), Get("subsection"),
                    min, max, Num("neutral", 0), (int)Num("order", 0), Drives(), Hidden(), Hash(),
                    Num("step", 1), a, b, GainOf("F"), GainOf("M"),
                    Pair("range", "F", false), Pair("range", "F", true),
                    Pair("range", "M", false), Pair("range", "M", true), srcLo, srcHi, Genders()));
                }
                catch (Exception e)
                {
                    AppPaths.Log("BodySliderCatalog skip bad slider: " + e.Message);
                }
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