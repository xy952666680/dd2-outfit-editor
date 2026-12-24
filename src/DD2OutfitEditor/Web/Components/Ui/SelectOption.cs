namespace DD2OutfitEditor.Web.Components.Ui;

/// <summary>
/// 自绘下拉（<see cref="UiSelect"/>）的一项：Value = 写回槽位的值，Label = 显示文案，Disabled = 灰掉选不了。
/// 一份数据同时决定「显示什么」和「写回什么」——组件不再读调用方的子节点（原生 option 那套已整只删掉）。
/// Favorite = 这一项是收藏（候选行与框里选中的那个字都画金色；置顶顺序由调用方经 FavoritesStore.Pin 排好）。
/// </summary>
public sealed record SelectOption(string Value, string Label, bool Disabled = false, bool Favorite = false);
