namespace DD2OutfitEditor.Web;

/// <summary>角色面板第 2 行的模式（互斥，同时只有一个亮）。</summary>
public enum CharacterPanelMode
{
    /// <summary>模拟 = 预览假人穿装备（默认；左栏网格 / 样式列表都切到这份）。</summary>
    Simulate,
    /// <summary>NPC编辑 = 左栏在 NPC 列表时的 3D 状态（改 NPC 外观 / 套装草稿）。</summary>
    NpcEdit,
    /// <summary>动作 = 独立动作页（正文换成动作列表 + 选择框/停止，底栏改显示时间）。</summary>
    Action,
}

/// <summary>
/// 角色面板模式的薄视图：值归 <see cref="AppState"/>，Set* 走 AppState 的提交（再统一通知 Changed）。
/// </summary>
public sealed class CharacterPanelModeState
{
    private readonly AppState _app;

    public CharacterPanelModeState(AppState app)
    {
        _app = app;
        _app.PanelView = this;
    }

    public event Action? Changed;

    public CharacterPanelMode Mode => _app.PanelMode;

    public bool IsSimulate => Mode == CharacterPanelMode.Simulate;
    public bool IsNpcEdit => Mode == CharacterPanelMode.NpcEdit;
    public bool IsAction => Mode == CharacterPanelMode.Action;

    public void SetSimulate() => _app.SetPanelMode(CharacterPanelMode.Simulate);
    public void SetNpcEdit() => _app.SetPanelMode(CharacterPanelMode.NpcEdit);
    public void SetAction() => _app.SetPanelMode(CharacterPanelMode.Action);
    /// <summary>「动作」按钮：进 / 出动作页的开关（退出回进动作页之前的模式）。</summary>
    public void ToggleAction() => _app.ToggleActionPanel();

    internal void NotifyChanged() => Changed?.Invoke();
}
