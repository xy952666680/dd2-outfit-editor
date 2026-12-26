using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 体型滑块目录（v2：pak 的 EditTable 源表重建，见 tools/build-body-sliders-from-edittable.py）----
    private static void BodySliders()
    {
        var all = BodySliderCatalog.Sliders;
        Eq("bodysliders.count", 36, all.Count);
        Eq("bodysliders.visible", 32, all.Count(s => !s.Hidden));

        // 腰高挂在 Torso__Length 上（旧的 Height__Adjust 是另一条隐藏项）
        var waist = all.FirstOrDefault(s => s.Key == "General_Height_Torso__Length");
        Check("bodysliders.waist", waist != null && waist.Label == "腰高" && !waist.Hidden && waist.Category == "body");
        var adjust = all.FirstOrDefault(s => s.Key == "General_Height_Height__Adjust");
        Check("bodysliders.heightAdjustHidden", adjust != null && adjust.Hidden);
        var height = all.FirstOrDefault(s => s.Key == "General_Height_Height");
        Check("bodysliders.heightRange", height != null && height.Min == 140 && height.Max == 215 && height.Neutral == 180,
            height == null ? "none" : $"{height.Min}/{height.Neutral}/{height.Max}");
        // 游戏 UI 能拖的范围（ui_range）≠ 工具范围：身高 UI 160..215、工具 140..215；其余缺省 = Min/Max
        Check("bodysliders.heightUiRange", height != null && height.UiRangeMin == 160 && height.UiRangeMax == 215 && height.Step == 1,
            height == null ? "none" : $"{height.UiRangeMin}..{height.UiRangeMax} step {height.Step}");

        // 胸部聚拢：工具 −100..100（UI 刻度，ui2f −1 → 内部 ±100 取反），游戏 UI 0..100，步长 0.5
        var bustDist = all.FirstOrDefault(s => s.Key == "Core_Torso_Bust__Distance");
        Check("bodysliders.bustDist", bustDist != null && bustDist.Min == -100 && bustDist.Max == 100
            && bustDist.UiRangeMin == 0 && bustDist.UiRangeMax == 100 && bustDist.Step == 0.5,
            bustDist == null ? "none" : $"{bustDist.Min}..{bustDist.Max} ui {bustDist.UiRangeMin}..{bustDist.UiRangeMax} step {bustDist.Step}");
        Check("bodysliders.othersUiFull", all.Where(s => s.Key != "General_Height_Height" && s.Key != "Core_Torso_Bust__Distance")
            .All(s => s.UiRangeMin == s.Min && s.UiRangeMax == s.Max && s.Step == 1));

        // 换算（BodySliderMath = 原始换算，不夹 EditValueClamp：NPC 存量可超 clamp）；ui2f 三条取反（腰高 UI 100 → 内部 −100）
        var bustSize = all.FirstOrDefault(s => s.Key == "Core_Torso_Bust__Size");
        Check("bodysliders.uiToInternal.raw", bustSize != null
            && BodySliderMath.UiToInternal(bustSize, 100) == 100 && BodySliderMath.UiToInternal(bustSize, -100) == -100);
        var waistLen = all.FirstOrDefault(s => s.Key == "General_Height_Torso__Length");
        Check("bodysliders.uiToInternal.waist", waistLen != null
            && BodySliderMath.UiToInternal(waistLen, 100) == -100 && BodySliderMath.InternalToUi(waistLen, -100) == 100);
        Check("bodysliders.quantize", bustDist != null && height != null
            && BodySliderMath.Quantize(bustDist, 12.3) == 12.5 && BodySliderMath.Quantize(bustDist, 12.2) == 12
            && BodySliderMath.Quantize(height, 160.7) == 161 && BodySliderMath.Quantize(bustSize!, 250) == 100,
            bustDist == null ? "none" : $"{BodySliderMath.Quantize(bustDist, 12.3)}");

        // 父项 0 骨，drives 来自源表 _Children
        var fatUpper = all.FirstOrDefault(s => s.Key == "General_Fat_Upper");
        Check("bodysliders.fatUpperDrives", fatUpper != null && fatUpper.Drives.Length == 2
            && fatUpper.Drives.Contains("General_Fat_Upper_Mass") && fatUpper.Drives.Contains("General_Fat_Upper_Subcutaneous"));
        // 肌肉程度（General_Muscle_Both，BodyWeightData 权重、表里无骨端点）已删掉：目录里不应再有
        Check("bodysliders.muscleBothRemoved", all.All(s => s.Key != "General_Muscle_Both" && s.Label != "肌肉程度"));
        Check("bodysliders.bodyTabHasWaist", BodySliderCatalog.InCategory("body").Any(s => s.Label == "腰高"));
    }
}
