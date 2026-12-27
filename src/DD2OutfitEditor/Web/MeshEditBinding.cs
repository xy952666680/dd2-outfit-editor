namespace DD2OutfitEditor.Web;

/// <summary>
/// 网格修改页的绑定目标：一张网格 + 它所在的部位（小写 key，如 am）、主 / 子件、性别、所属样式（样式只给 3D 预览找装备行）。
/// 从网格列表（左栏「网格列表」）点进来的没有主 / 子件和样式语境：`Sub = null` / `Style = null`
/// （「应用」不补掩码位；部位从网格名解析，部位段可为空串）。
/// </summary>
public sealed record MeshEditTarget(string Mesh, string Part, bool? Sub, string? Gender, string? Style);

/// <summary>
/// 网格修改页绑定（单例）：绑的是**网格**不是装备 —— 左栏展开区点网格行时写入，
/// 网格修改页的顶栏 / 树 / 应用都从它取。上下键换装备行不清绑定（只换选中装备、不换网格）。
/// </summary>
public sealed class MeshEditBinding
{
    public event Action? Changed;

    public MeshEditTarget? Target { get; private set; }

    public void Open(MeshEditTarget target)
    {
        if (Target == target) return;
        Target = target;
        Changed?.Invoke();
    }

    /// <summary>清掉绑定（中栏网格编辑页回到 `fileEdit.pickMesh` 空提示）。</summary>
    public void Clear()
    {
        if (Target == null) return;
        Target = null;
        Changed?.Invoke();
    }
}
