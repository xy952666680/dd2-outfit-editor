using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 体型滑块目录（v2：pak 的 EditTable 源表重建，见 tools/build-body-sliders-from-edittable.py）----
    private static void BodySliders()
    {
        var all = BodySliderCatalog.Sliders;
        Eq("bodysliders.count", 37, all.Count);
        Eq("bodysliders.visible", 33, all.Count(s => !s.Hidden));

        // 腰高挂在 Torso__Length 上（旧的 Height__Adjust 是另一条隐藏项）
        var waist = all.FirstOrDefault(s => s.Key == "General_Height_Torso__Length");
        Check("bodysliders.waist", waist != null && waist.Label == "腰高" && !waist.Hidden && waist.Category == "body");
        var adjust = all.FirstOrDefault(s => s.Key == "General_Height_Height__Adjust");
        Check("bodysliders.heightAdjustHidden", adjust != null && adjust.Hidden);
        var height = all.FirstOrDefault(s => s.Key == "General_Height_Height");
        Check("bodysliders.heightRange", height != null && height.Min == 160 && height.Max == 215 && height.Neutral == 180,
            height == null ? "none" : $"{height.Min}/{height.Neutral}/{height.Max}");

        // 父项 0 骨，drives 来自源表 _Children
        var fatUpper = all.FirstOrDefault(s => s.Key == "General_Fat_Upper");
        Check("bodysliders.fatUpperDrives", fatUpper != null && fatUpper.Drives.Length == 2
            && fatUpper.Drives.Contains("General_Fat_Upper_Mass") && fatUpper.Drives.Contains("General_Fat_Upper_Subcutaneous"));
        // 肌肉程度：走 BodyWeightData 的权重滑块，不是父滑块（drives 空），不应控制上/下半身肌肉量
        var muscleBoth = all.FirstOrDefault(s => s.Key == "General_Muscle_Both");
        Check("bodysliders.muscleBothLeaf", muscleBoth != null && muscleBoth.Drives.Length == 0,
            muscleBoth == null ? "none" : string.Join(",", muscleBoth.Drives));
        Check("bodysliders.bodyTabHasWaist", BodySliderCatalog.InCategory("body").Any(s => s.Label == "腰高"));
    }
}
