namespace DD2OutfitEditor.Core;

/// <summary>
/// 「NPC 预设」导出项：顶层一个资产条目 <c>C0.NpcPresets</c>（<see cref="FmmBundle.NpcFolder"/>），里面是写回后的
/// 整张 <c>EditDataTable_Npc.user.3</c>（按松散文件覆盖游戏目录同名文件，实测游戏会读它）。
/// **不管导出时选了几个 NPC，包里都只有这一条**——NPC 是一张总表；选谁改谁只体现在这张表的内容里。
/// 条目形状由 <see cref="FmmBundle"/> 唯一决定，本文件只是它的一层薄入口（单独出一个包时用）。
/// </summary>
public static class NpcPresetPack
{
    /// <summary>包内文件表（不含打包，给测试与调用方看结构）。</summary>
    public static IReadOnlyList<PackBinFile> Build(byte[] tableBytes, string? modName = null) =>
        FmmBundle.Build([], [], modName, tableBytes);

    /// <summary>打成 zip：写到 <paramref name="modsDir"/>，zip 文件名 = MOD 名 = 每条 <c>NameAsBundle</c>。</summary>
    public static PackResult Pack(string modsDir, byte[] tableBytes, string? modName = null) =>
        Packer.PackBinary(modsDir, FmmBundle.NormalizeName(modName), Build(tableBytes, modName));
}
