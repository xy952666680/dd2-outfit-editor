using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// NPC 列表里点装备行 → 中栏进装备修改页，但**左栏留在 NPC 列表**（模式还是 `EditorMode.Npc`）。
/// 单独一个状态（不塞进 `EditorModeState`）：`Target` = 此刻在中栏改的那件装备；中栏 = `EditorPanel`，
/// 左栏 = `NpcListPanel`（NPC 行仍展开高亮，展开区里那件装备行另加 `.np-eq.sel`）。
/// 再点 NPC 行（`Pick`）或切离 NPC 模式（`EditorModeState` 换成 Mme / FileEdit / Batch）自动关，回到 NPC 套装页。
/// </summary>
public sealed class NpcEquipEditState : IDisposable
{
    private readonly EditorModeState _modes;

    public NpcEquipEditState(EditorModeState modes)
    {
        _modes = modes;
        _modes.Changed += OnModeChanged;
    }

    public event Action? Changed;

    /// <summary>正在中栏编辑的那件装备（null = 中栏显示 NPC 套装页）。</summary>
    public StyleRow? Target { get; private set; }

    public bool IsOpen => Target != null;

    /// <summary>这张装备行是不是当前在中栏改的那件（同 样式 + 性别 即同一行）。</summary>
    public bool IsTarget(StyleRow row) =>
        Target != null &&
        string.Equals(Target.Style, row.Style, StringComparison.Ordinal) &&
        string.Equals(Target.Gender, row.Gender, StringComparison.Ordinal);

    /// <summary>点 NPC 展开区装备行：记下正在改这行，中栏切装备修改页（不切模式）。</summary>
    public void Open(StyleRow row)
    {
        Target = row;
        Changed?.Invoke();
    }

    /// <summary>回 NPC 套装页（点 NPC 行）：关掉装备编辑态。</summary>
    public void Close()
    {
        if (Target == null) return;
        Target = null;
        Changed?.Invoke();
    }

    /// <summary>模式切离 `Npc` 就静默关掉（`Modes.Changed` 已经在让各组件重渲染，这里不再多发一次 Changed）。</summary>
    private void OnModeChanged()
    {
        if (_modes.Mode != EditorMode.Npc) Target = null;
    }

    public void Dispose() => _modes.Changed -= OnModeChanged;
}
