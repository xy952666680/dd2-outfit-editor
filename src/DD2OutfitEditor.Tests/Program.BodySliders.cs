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
        Check("bodysliders.waist", waist != null && waist.Section == "General" && !waist.Hidden && waist.Category == "body");
        var adjust = all.FirstOrDefault(s => s.Key == "General_Height_Height__Adjust");
        Check("bodysliders.heightAdjustHidden", adjust != null && adjust.Hidden);
        var height = all.FirstOrDefault(s => s.Key == "General_Height_Height");
        // min/max = 游戏 UI 范围（绿段，身高 160..215）；range{F,M} = 工具范围（量程折回 UI，身高 140..215）
        Check("bodysliders.heightRange", height != null && height.Min == 160 && height.Max == 215 && height.Neutral == 180
            && height.RangeMin("F") == 140 && height.RangeMax("F") == 215 && height.RangeMin("M") == 140 && height.RangeMax("M") == 215
            && height.Gain("F") == 1 && height.Step == 1,
            height == null ? "none" : $"{height.Min}..{height.Max} range {height.RangeMin("F")}..{height.RangeMax("F")}");

        // 胸部聚拢：UI 0..100（步长 0.5），工具 −100..100（ui2f −1 → 负段是超限白段），gain 1
        var bustDist = all.FirstOrDefault(s => s.Key == "Core_Torso_Bust__Distance");
        Check("bodysliders.bustDist", bustDist != null && bustDist.Min == 0 && bustDist.Max == 100 && bustDist.Step == 0.5
            && bustDist.RangeMin("F") == -100 && bustDist.RangeMax("F") == 100 && bustDist.Gain("F") == 1,
            bustDist == null ? "none" : $"{bustDist.Min}..{bustDist.Max} range {bustDist.RangeMin("F")}..{bustDist.RangeMax("F")} step {bustDist.Step}");

        // gain = UI ±100 实际走完量程的几成（body_trace_measured 实测中位数）：女胸围 F 0.209 → 工具 ±479；M 0.268 → ±374
        var bustSize = all.FirstOrDefault(s => s.Key == "Core_Torso_Bust__Size");
        Check("bodysliders.bustSizeGain", bustSize != null
            && Math.Abs(bustSize.Gain("F") - 0.209) < 0.002 && Math.Abs(bustSize.Gain("M") - 0.268) < 0.002
            && bustSize.RangeMin("F") == -479 && bustSize.RangeMax("F") == 479
            && bustSize.RangeMin("M") == -374 && bustSize.RangeMax("M") == 374,
            bustSize == null ? "none" : $"{bustSize.Gain("F")}/{bustSize.Gain("M")} range {bustSize.RangeMin("F")}..{bustSize.RangeMax("F")}");
        Check("bodysliders.rangeCoversUi", all.All(s => s.RangeMin("F") <= s.Min + 1e-9 && s.RangeMax("F") >= s.Max - 1e-9
            && s.RangeMin("M") <= s.Min + 1e-9 && s.RangeMax("M") >= s.Max - 1e-9 && s.Gain("F") > 0 && s.Gain("M") > 0));
        Check("bodysliders.othersStep1", all.Where(s => s.Key != "Core_Torso_Bust__Distance").All(s => s.Step == 1));

        // 换算（BodySliderMath）：内部 = gain × ui2f(钳到 range)；女胸围 UI 100 → 20.9、UI 479 → 100；ui2f 三条取反（腰高 UI 100 → 内部 −100）
        Check("bodysliders.math.bust", bustSize != null
            && Math.Abs(BodySliderMath.UiToInternal(bustSize, "F", 100) - 20.9) < 1e-9
            && Math.Abs(BodySliderMath.UiToInternal(bustSize, "F", 479) - 100) < 1e-6
            && Math.Abs(BodySliderMath.UiToInternal(bustSize, "M", 100) - 26.8) < 1e-9
            && Math.Abs(BodySliderMath.InternalToUi(bustSize, "F", 73) - 73 / 0.209) < 1e-6);
        var waistLen = all.FirstOrDefault(s => s.Key == "General_Height_Torso__Length");
        Check("bodysliders.math.waist", waistLen != null
            && BodySliderMath.UiToInternal(waistLen, "F", 100) == -100 && BodySliderMath.InternalToUi(waistLen, "F", -100) == 100);
        Check("bodysliders.quantize", bustDist != null && height != null && bustSize != null
            && BodySliderMath.Quantize(bustDist, "F", 12.3) == 12.5 && BodySliderMath.Quantize(bustDist, "F", 12.2) == 12
            && BodySliderMath.Quantize(height, "F", 160.7) == 161 && BodySliderMath.Quantize(bustSize, "F", 9999) == 479,
            bustDist == null ? "none" : $"{BodySliderMath.Quantize(bustDist, "F", 12.3)}");

        // 父项 0 骨，drives 来自源表 _Children
        var fatUpper = all.FirstOrDefault(s => s.Key == "General_Fat_Upper");
        Check("bodysliders.fatUpperDrives", fatUpper != null && fatUpper.Drives.Length == 2
            && fatUpper.Drives.Contains("General_Fat_Upper_Mass") && fatUpper.Drives.Contains("General_Fat_Upper_Subcutaneous"));
        // 肌肉程度（General_Muscle_Both，BodyWeightData 权重、表里无骨端点）已删掉：目录里不应再有
        Check("bodysliders.muscleBothRemoved", all.All(s => s.Key != "General_Muscle_Both"));
        Check("bodysliders.bodyTabHasWaist", BodySliderCatalog.InCategory("body").Any(s => s.Key == "General_Height_Torso__Length"));

        // 性别可用性（body-sliders.json genders = pak 源表是否有这条 edit）：男性缺胸部聚拢 / 胸部位置；脸部位置两性都有
        var bustDistAvail = all.FirstOrDefault(s => s.Key == "Core_Torso_Bust__Distance");
        var bustVertAvail = all.FirstOrDefault(s => s.Key == "Core_Torso_Bust__Vertical");
        var faceAvail = all.FirstOrDefault(s => s.Key == "Face_General_Face__Up__1__Down");
        Check("bodysliders.genders.maleMissing", bustDistAvail != null && bustVertAvail != null
            && bustDistAvail.Available("F") && !bustDistAvail.Available("M")
            && bustVertAvail.Available("F") && !bustVertAvail.Available("M"),
            $"dist={bustDistAvail?.Available("M")} vert={bustVertAvail?.Available("M")}");
        Check("bodysliders.genders.faceBoth", faceAvail != null && faceAvail.Available("F") && faceAvail.Available("M"));
        Eq("bodysliders.genders.maleUnavailableVisible", 2,
            all.Count(s => !s.Hidden && !s.Available("M")));
        Check("bodysliders.genders.heightBoth", height != null && height.Available("F") && height.Available("M"));
    }
}