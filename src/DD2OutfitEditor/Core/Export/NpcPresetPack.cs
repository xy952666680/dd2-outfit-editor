namespace DD2OutfitEditor.Core;

/// <summary>
/// 「NPC 预设」导出包的形状（FMM 直装 zip）：只有一个资产条目 <c>b1.NpcPresets</c>，里面是写回后的
/// 整张 <c>EditDataTable_Npc.user.3</c>（按松散文件覆盖游戏目录同名文件，实测游戏会读它）。
/// 与样式行包不共用一个 zip：那是 MME database JSON（只改样式行），这是整表 loose 覆盖。
/// 包形状仍由 <see cref="FmmBundle"/> 唯一决定，本文件只决定「放哪条路径、条目叫什么」。
/// </summary>
public static class NpcPresetPack
{
    /// <summary>资产条目名（ASCII，= FMM 里显示的条目名；文件夹 = <c>b1.NpcPresets</c>）。</summary>
    public const string ItemTitle = "NpcPresets";

    /// <summary>modinfo.ini 的 Description（ASCII）。</summary>
    public const string Description = "NPC preset table override.";

    /// <summary>包内文件表（不含打包，给测试与调用方看结构）。表路径复用 <see cref="NpcTable.TablePath"/>，不再抄一遍。</summary>
    public static IReadOnlyList<PackBinFile> Build(byte[] tableBytes, string? modName = null)
    {
        ArgumentNullException.ThrowIfNull(tableBytes);
        var item = new FmmBundle.BundleItem(1, ItemTitle, ItemTitle, Description, [(NpcTable.TablePath, tableBytes)]);
        return FmmBundle.Build([], [item], modName);
    }

    /// <summary>打成 zip：写到 <paramref name="modsDir"/>，zip 文件名 = MOD 名 = 每条 <c>NameAsBundle</c>。</summary>
    public static PackResult Pack(string modsDir, byte[] tableBytes, string? modName = null) =>
        Packer.PackBinary(modsDir, FmmBundle.NormalizeName(modName), Build(tableBytes, modName));
}
