using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// AppState 的 MeshDoc 切片：修改管理「编辑中」页要的网格草稿清单 + 按网格保存。
/// 网格草稿保存要知道「这张网格是从哪进来的」（部位 + 主 / 子件：新建 gid 补不补进哪个部位的掩码位），
/// 所以 <see cref="OpenMeshEdit"/> 时把目标记下来（<see cref="RememberMeshTarget"/>）；
/// 没记过就按网格名解析部位、主 / 子件未知（不补掩码位，与从网格列表进来的口径一致）。
/// </summary>
public sealed partial class AppState
{
    private readonly Dictionary<string, (string Part, bool? Sub)> _feDraftTargets = new(StringComparer.Ordinal);

    /// <summary>进网格修改页时记下这张网格的部位 / 主副语境（草稿页「保存」按同一语境落盘）。</summary>
    public void RememberMeshTarget(MeshEditTarget target)
    {
        lock (_gate) _feDraftTargets[target.Mesh] = (target.Part, target.Sub);
    }

    /// <summary>当前有未保存草稿的网格名。</summary>
    public IReadOnlyList<string> DirtyMeshes()
    {
        lock (_gate)
        {
            var list = new List<string>();
            foreach (var (mesh, draft) in _feDrafts) if (draft.IsDirty) list.Add(mesh);
            return list;
        }
    }

    /// <summary>
    /// 保存一张网格的草稿（修改管理「编辑中」页）：按记住的语境走 <see cref="Apply"/>；
    /// 没记住语境就按网格名解析部位、主 / 子件未知。返回 null = 成功；否则错误码。
    /// </summary>
    public string? ApplyDraft(string mesh)
    {
        string? part = null;
        bool? sub = null;
        lock (_gate)
        {
            if (_feDraftTargets.TryGetValue(mesh, out var ctx))
            {
                part = ctx.Part;
                sub = ctx.Sub;
            }
        }
        part ??= MeshCatalog.SplitName(mesh).Part;
        return Apply(mesh, part, sub);
    }
}
