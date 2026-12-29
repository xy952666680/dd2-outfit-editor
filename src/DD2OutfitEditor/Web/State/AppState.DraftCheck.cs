namespace DD2OutfitEditor.Web;

/// <summary>
/// 关闭检查（关窗前问「还有没有未保存的草稿」）：三处草稿的计数，
/// 读法就是修改管理「编辑中」页 / <c>IDraftSource.Keys()</c> 那三份
/// （网格 <see cref="AppState.DirtyMeshes"/> / 样式 <see cref="AppState.DraftStyleKeys"/> / NPC <see cref="AppState.DraftIds"/>），
/// 不另写判断；**已落盘（已修改）的不算**，不拦关闭。
/// </summary>
public sealed partial class AppState
{
    /// <summary>未保存草稿总数（网格 + 样式 + NPC）；0 = 可以直接关窗（不弹确认框）。</summary>
    public int DraftTotal => DirtyMeshes().Count + DraftStyleKeys().Count + DraftIds.Count;
}
