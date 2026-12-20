namespace DD2OutfitEditor.Core;

public enum ExtraKind
{
    Mask,
    Enum,
}

/// <summary>
/// 「其他」页的字段定义。旧版 fields.js 的字段表、枚举表与顺序集中放在这里，
/// Razor 只消费本表，不再持有字段名或值类型判定。
/// </summary>
public sealed record ExtraField(
    string Key,
    string LabelKey,
    ExtraKind Kind,
    int[]? Options,
    string? GroupEnum);

/// <summary>掩码字段里的一个组；Mask 由 C# 算好，前端不拼位移。</summary>
public sealed record ExtraMaskGroup(int Bit, string Name, ulong Mask);

public static class ExtraFields
{
    private static readonly ExtraField[] All =
    [
        Mask("_PantsLgHideParts", "other.pantsLg", "PantsLgPartFlags"),
        Mask("_PantsWlHideParts", "other.pantsWl", "PantsWlPartFlags"),
        Mask("_HelmHideParts", "other.helm"),
        Mask("_BtPartsKeep", "other.btKeep", "TopsBtPartFlags"),
        Mask("_TopsAmHideParts", "other.topsAm", "TopsAmPartFlags"),
        Mask("_TopsBdHideParts", "other.topsBd", "TopsBdPartFlags"),
        Mask("_HeadHideParts", "other.head"),
        Mask("_BeardHideParts", "other.beard"),
        Mask("_FacewearHideParts", "other.facewear"),
        Mask("_HeadPartsEnable", "other.headOn"),
        Mask("_BeardPartsEnable", "other.beardOn"),
        Mask("_FootPartsEnable", "other.footOn"),
        Enum("_HairDisp", "other.hair", [0, 1, 2]),
        Enum("_EarDisp", "other.ear", [0, 1]),
        Enum("_VisorControl", "other.visor", [0, 1, 2, 3]),
        Enum("_SubVisorControl", "other.subVisor", [0, 1, 2, 3]),
        Mask("_FaceJointMask", "other.faceJoint"),
        Enum("_JointOffset", "other.jointOffset", [0, 1, 2]),
        Enum("_BodyEditJointOffsetScale", "other.jointScale", [0, 1, 2]),
    ];

    // 旧版 renderOther 的做法：把这个样式 x 里真实存在的额外字段全列出来，
    // 不按部位裁剪（同一个样式可能同时带 Tops/Helm 的字段）。是否显示由 UI
    // 按 row.Extra.ContainsKey(key) 过滤，这里不做二次筛选。
    public static IReadOnlyList<ExtraField> For(string part) => All;

    public static bool IsKeep(ExtraField field) =>
        field.Key.EndsWith("PartsKeep", StringComparison.Ordinal);

    public static string OptionLabelKey(ExtraField field, int option) => field.Key switch
    {
        "_HairDisp" => "other.hairDisp" + option,
        "_EarDisp" => "other.earDisp" + option,
        "_VisorControl" => "other.visorControl" + option,
        "_SubVisorControl" => "other.subVisorControl" + option,
        "_JointOffset" => "other.jointOffset" + option,
        "_BodyEditJointOffsetScale" => "other.jointScale" + option,
        _ => field.LabelKey + option,
    };

    private static ExtraField Mask(string key, string labelKey, string? groupEnum = null) =>
        new(key, labelKey, ExtraKind.Mask, null, groupEnum);

    // 枚举判定优先：带 Options 的字段即使命中掩码后缀，也按 Enum 处理。
    private static ExtraField Enum(string key, string labelKey, int[] options) =>
        new(key, labelKey, ExtraKind.Enum, options, null);
}
