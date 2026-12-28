using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>左栏样式行展开区的一行：部位代码（序号列，如 AM）+ 网格名（装备名列，如 tops_003_am_f）+ 主/子（主件 = false，子件 = true，显示在性别列）。</summary>
public sealed record StyleComponentRow(string Code, string Mesh, bool IsSub);

/// <summary>展开区网格行要显示的全部事实（父列表一次算好，<c>StyleItem</c> 只照着画）：组件 + 收藏 + 两枚徽标（草稿 / 已落盘替换件）。</summary>
public sealed record StyleCompView(StyleComponentRow Row, bool Fav, bool Dirty, bool Replaced);

/// <summary>
/// 样式列表展开区要列的「组件」= 这件装备各部位的**网格**（主件在前、同部位子件在后，显示不区分）：
/// 一行 = 部位代码（part.ToUpper）+ 网格名（槽位哈希 id 经 WorkspaceState.NameOf 翻回名字）。
/// **每次从工作区工作副本现取**（WorkspaceState.RowOf：用户替换过网格 / 批量替换过就是改后的值），不缓存 ——
/// 替换网格后展开区跟着变。
/// </summary>
public sealed class StyleComponents
{
    private readonly WorkspaceState _workspace;

    public StyleComponents(WorkspaceState workspace)
    {
        _workspace = workspace;
    }

    public IReadOnlyList<StyleComponentRow> Get(string style, string gender)
    {
        var row = _workspace.RowOf(style, gender);
        if (row == null) return [];
        var list = new List<StyleComponentRow>();
        foreach (var (part, slots) in row.Parts)
        {
            var code = part.ToUpperInvariant();
            var main = _workspace.NameOf(slots.MeshId);
            var sub = _workspace.NameOf(slots.SubMeshId);
            if (!string.IsNullOrEmpty(main)) list.Add(new StyleComponentRow(code, main, false));
            if (!string.IsNullOrEmpty(sub) && !string.Equals(sub, main, StringComparison.Ordinal))
                list.Add(new StyleComponentRow(code, sub, true));
        }
        return list;
    }
}
