namespace DD2OutfitEditor.Core;

/// <summary>
/// 体型滑块的 UI 值 ↔ 内部值换算（与 wwwroot/js/viewer/body-eval.js 的 internalOf 同一口径）：
///   内部值 = gain[性别] · (ui2fA · ui + ui2fB)，ui 钳到该性别的工具范围 range{F,M}；
///   gain = 「UI ±100 实际走完量程的几成」（body-sliders.json 的 gain，来自 body_trace_measured 实测中位数）；
///   ui2f 只有腰高 / 胸部聚拢 / 脸部位置是 [-1,0]（纯取反），其余恒等。
///   例：女胸围 gain 0.209 → UI 100 ↔ 内部 21，UI 479 ↔ 内部 100（量程端点）；身高 gain 1、范围 140..215。
/// Quantize = 按滑块步长对齐（胸部聚拢 0.5，其余 1）并夹到该性别的工具范围。
/// </summary>
public static class BodySliderMath
{
    public static double UiToInternal(BodySliderDef slider, string? gender, double ui)
    {
        var u = Math.Clamp(ui, slider.RangeMin(gender), slider.RangeMax(gender));
        var v = slider.Gain(gender) * (slider.Ui2fA * u + slider.Ui2fB);
        if (!double.IsNaN(slider.SourceLo) && !double.IsNaN(slider.SourceHi))
            v = Math.Clamp(v, slider.SourceLo, slider.SourceHi);
        return v;
    }

    public static double InternalToUi(BodySliderDef slider, string? gender, double internalValue)
    {
        if (slider.Ui2fA == 0) return slider.Neutral;
        var g = slider.Gain(gender);
        return (internalValue / (g == 0 ? 1 : g) - slider.Ui2fB) / slider.Ui2fA;
    }

    public static double Quantize(BodySliderDef slider, string? gender, double ui)
    {
        var lo = slider.RangeMin(gender);
        var hi = slider.RangeMax(gender);
        var step = slider.Step > 0 ? slider.Step : 1;
        var clamped = Math.Clamp(ui, lo, hi);
        var q = lo + Math.Round((clamped - lo) / step) * step;
        return Math.Round(Math.Clamp(q, lo, hi), 6);
    }
}
