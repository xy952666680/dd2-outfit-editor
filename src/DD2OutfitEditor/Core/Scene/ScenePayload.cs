using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 假人的一条**大类**记录：固定 9 条 —— body / head / hair + 6 个装备大类
/// （Tops / Pants / Helm / Mantle / Facewear / Underwear）。
/// 组件（am/bd/bt/wb/lg/wl/one…）不单独占行，它们是挂在这 9 条下面的网格。
/// <para>
/// `Visible=false`（×）的语义只有一个：**这一大类不显示假人自己的东西** ——
/// 要么被「当前装备 / 当前组件」全量替换，要么整体隐藏（关掉假人时 9 条全 ×）。
/// `Source`：`mannequin` = 槽位；`current` = 当前预览接管这一大类。
/// </para>
/// </summary>
public sealed record MannequinPart(
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("visible")] bool Visible);

public sealed record MannequinPayload(
    [property: JsonPropertyName("gender")] string? Gender,
    [property: JsonPropertyName("hair")] string? Hair,
    [property: JsonPropertyName("visible")] bool Visible,
    [property: JsonPropertyName("parts")] IReadOnlyList<MannequinPart> Parts,
    // 编辑页的「当前网格」所在部位。关掉假人时只画这一条（当前网格优先于当前装备）；
    // 批量页没有这个字段（组件不带装备上下文，只画焦点给的那几条）。
    [property: JsonPropertyName("focus")] string? Focus,
    [property: JsonPropertyName("meshes")] IReadOnlyList<MannequinMeshPayload> Meshes);

public sealed record MannequinMeshPayload(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("mdf")] string Mdf,
    [property: JsonPropertyName("tag")] string Tag,
    [property: JsonPropertyName("style")] string? Style,
    [property: JsonPropertyName("part")] string? Part,
    [property: JsonPropertyName("sub")] bool Sub,
    [property: JsonPropertyName("visible")] bool Visible,
    [property: JsonPropertyName("alts")] string[] Alts,
    [property: JsonPropertyName("visibleByGid")] Dictionary<int, bool>? VisibleByGid,
    // 这条网格属于哪条路径：mannequin = 槽件（跟着开关走）/ current = 当前装备（恒显示）
    [property: JsonPropertyName("source")] string Source = "mannequin",
    // 「文件修改」页的眼睛：源 submesh 下标 → 要隐藏的连通块号（只影响 3D 预览，不落盘）。null = 不按连通块隐藏
    [property: JsonPropertyName("hiddenComponents")] Dictionary<int, int[]>? HiddenComponents = null);
