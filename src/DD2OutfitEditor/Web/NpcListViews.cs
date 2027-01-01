using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>NPC 列表展开区的一行装备（父列表一次算好高亮 / 收藏 / 两枚徽标，<c>NpcItem</c> 只照着画）。</summary>
public sealed record NpcEquipView(
    int CostumeIndex, string Category, StyleRow Row, bool Fav, bool Sel, bool Edited, bool Draft);

/// <summary>NPC 列表展开区的一套（套号 1 起 + 该套可列出的装备行）。</summary>
public sealed record NpcCostumeView(int Index, IReadOnlyList<NpcEquipView> Equip);
