using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 左栏三颗列表按钮（网格列表 / 样式列表 / NPC 列表）的统一切换入口 —— 薄壳，规则全在 <see cref="EditorContext"/>：
/// 一次点击同时决定 左栏列表 + 中栏页 + 3D 模式，配对表只有 EditorContext.SwitchLeftList 一份。
/// <list type="bullet">
/// <item>网格列表 → 中栏 = 网格编辑页（绑定已清 = `fileEdit.pickMesh` 空提示），3D = 模拟。</item>
/// <item>样式列表 → 中栏 = 装备修改页（选中已清 = `editor.empty` 空提示），3D = 模拟。</item>
/// <item>NPC 列表 → 中栏 = 置空，3D = NPC编辑。</item>
/// </list>
/// </summary>
public sealed class LeftSwitchCoordinator
{
    private readonly EditorContext _context;

    public LeftSwitchCoordinator(EditorContext context) => _context = context;

    public void Switch(LeftListKind kind) => _context.SwitchLeftList(kind);

    public void RestoreCenterAfterBatch() => _context.RestoreCenterAfterBatch();

    public void EditFromMannequin(StyleRow row) => _context.EditFromMannequin(row);
}
