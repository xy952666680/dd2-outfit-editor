namespace DD2OutfitEditor.Web;

/// <summary>
/// 顶栏提示文字（`TopBar` 的 `.tb-hint`）的唯一持有者：顶栏自己（载入 / 保存 / 重建）与左栏操作条（导出 / 恢复默认）
/// 都写这一份，`TopBar` 只读它渲染。只存「文案键 + 参数」，文案在 `Language/*.json`。
/// </summary>
public sealed class StatusHint
{
    public event Action? Changed;

    public string Key { get; private set; } = "";

    public object?[] Args { get; private set; } = [];

    public void Set(string key, params object?[] args)
    {
        Key = key;
        Args = args;
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (Key.Length == 0) return;
        Key = "";
        Args = [];
        Changed?.Invoke();
    }
}
