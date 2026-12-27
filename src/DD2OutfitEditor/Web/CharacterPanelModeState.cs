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
/// 角色面板「NPC修改 / 动作」的状态（单例）：<see cref="Simulate"/> 默认，<see cref="NpcEdit"/> 由左栏
/// 「NPC列表」进入（<see cref="LeftSwitchCoordinator.Switch"/>），<see cref="Action"/> 由「动作」按钮进。
/// 角色面板第 2 行的「NPC修改」只是状态显示（亮 = <see cref="IsNpcEdit"/>），不可点。
/// 第 3 行 应用 / 取消 / 恢复 / 对照 只在 <see cref="IsNpcEdit"/> 时可用；
/// <see cref="IsAction"/> 时角色面板正文整页换成动作页、底栏显示时间。
/// </summary>
public sealed class CharacterPanelModeState
{
    private readonly object _gate = new();
    private CharacterPanelMode _mode = CharacterPanelMode.Simulate;

    public event Action? Changed;

    public CharacterPanelMode Mode
    {
        get { lock (_gate) return _mode; }
    }

    public bool IsSimulate => Mode == CharacterPanelMode.Simulate;
    public bool IsNpcEdit => Mode == CharacterPanelMode.NpcEdit;
    public bool IsAction => Mode == CharacterPanelMode.Action;

    /// <summary>切回模拟（左栏「网格列表 / 样式列表」经 <see cref="LeftSwitchCoordinator"/> 进入）。</summary>
    public void SetSimulate() => Set(CharacterPanelMode.Simulate);

    /// <summary>切到 NPC编辑（左栏「NPC列表」经 <see cref="LeftSwitchCoordinator"/> 进入）；与模拟 / 动作互斥。</summary>
    public void SetNpcEdit() => Set(CharacterPanelMode.NpcEdit);

    /// <summary>点亮「动作」：进独立动作页；与「模拟」「NPC编辑」互斥。</summary>
    public void SetAction() => Set(CharacterPanelMode.Action);

    private void Set(CharacterPanelMode mode)
    {
        lock (_gate)
        {
            if (_mode == mode) return;
            _mode = mode;
        }
        Changed?.Invoke();
    }
}
