namespace DD2OutfitEditor.Core;

/// <summary>
/// 读出来显示：NPC 外观 `_BodyEdit`（内部值 s16，+ `_FaceEdit` 的脸部位置）→ 面板体型滑块的 UI 值。
/// 每格：内部值经 <see cref="BodySliderMath.InternalToUi"/> 换成 UI 刻度，再按步长对齐（<see cref="BodySliderMath.Quantize"/>；
/// 整数内部值经「量化 UI → 回算」全表验证不丢值）。缺键 = neutral；未知 hash 忽略；重复 key 后出现的为准（原表有重复 key）。
/// 脸部位置单独从 <see cref="NpcAppearance.FacePosition"/> 填（hash = <see cref="BodySliderCatalog.FacePositionHash"/>）。
/// 性别取该外观的 `_Gender` 换算出的 "F"/"M"（gain / range 按性别不同）。
/// </summary>
public static class NpcBodyValues
{
    public static Dictionary<string, double> ToUi(NpcAppearance appearance, string gender, IReadOnlyList<BodySliderDef> sliders)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var s in sliders) map[s.Key] = s.Neutral;
        var byHash = new Dictionary<uint, BodySliderDef>();
        foreach (var s in sliders)
            if (s.Hash != 0) byHash[s.Hash] = s;
        foreach (var e in appearance.Body)
        {
            if (!byHash.TryGetValue(e.Hash, out var s)) continue;
            map[s.Key] = BodySliderMath.Quantize(s, gender, BodySliderMath.InternalToUi(s, gender, e.Value));
        }
        var faceHash = BodySliderCatalog.FacePositionHash;
        if (appearance.FacePosition is { } fp && faceHash != 0 && byHash.TryGetValue(faceHash, out var face))
            map[face.Key] = BodySliderMath.Quantize(face, gender, BodySliderMath.InternalToUi(face, gender, fp));
        return map;
    }
}
