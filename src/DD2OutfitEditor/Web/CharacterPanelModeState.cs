namespace DD2OutfitEditor.Web;

/// <summary>角色面板第 2 行的两种模式（互斥，同时只有一个亮）。</summary>
public enum CharacterPanelMode
{
    /// <summary>模拟 = 预览假人穿装备（现行为，默认）。</summary>
    Simulate,
    /// <summary>NPC编辑 = NPC 修改入口（NPC 修改的逻辑后续接入）。</summary>
    NpcEdit,
}

/// <summary>
/// 角色面板「模拟 / NPC编辑」两个独立按钮的模式态（单例）：
/// 两者互斥 —— 点一个亮那个、另一个灭；默认 <see cref="CharacterPanelMode.Simulate"/>。
/// 第 3 行 应用 / 取消 / 恢复 / 对照 只在 <see cref="IsNpcEdit"/> 时可用。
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

    /// <summary>点亮「模拟」（预览）；从 NPC编辑 切回来用。</summary>
    public void SetSimulate() => Set(CharacterPanelMode.Simulate);

    /// <summary>点亮「NPC编辑」；与「模拟」互斥。</summary>
    public void SetNpcEdit() => Set(CharacterPanelMode.NpcEdit);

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
