namespace DD2OutfitEditor.Core;

/// <summary>
/// 体型滑块的 UI 值 ↔ 内部值原始换算（读回 / 写回 NPC 表用，不夹 EditValueClamp——NPC 存量值可超 clamp，如女胸围 −85..73）：
///   内部值 = Ui2fA · clamp(ui, Min, Max) + Ui2fB（只有腰高 / 胸部聚拢 / 脸部位置 ui2f = [-1,0]，其余恒等）。
///   预览求值器 body-eval.js 的 internalOf 会在此之后再按 clamp[性别] 夹（女胸围 UI ±100 铺到 −30..60）；两边分工不同，别混。
///   Quantize = 按滑块步长对齐（胸部聚拢 0.5，其余 1）并夹到 [Min, Max]。
/// </summary>
public static class BodySliderMath
{
    public static double UiToInternal(BodySliderDef slider, double ui) =>
        slider.Ui2fA * Math.Clamp(ui, slider.Min, slider.Max) + slider.Ui2fB;

    public static double InternalToUi(BodySliderDef slider, double internalValue) =>
        slider.Ui2fA == 0 ? slider.Neutral : (internalValue - slider.Ui2fB) / slider.Ui2fA;

    public static double Quantize(BodySliderDef slider, double ui)
    {
        var step = slider.Step > 0 ? slider.Step : 1;
        var clamped = Math.Clamp(ui, slider.Min, slider.Max);
        var q = slider.Min + Math.Round((clamped - slider.Min) / step) * step;
        return Math.Round(Math.Clamp(q, slider.Min, slider.Max), 6);
    }
}
