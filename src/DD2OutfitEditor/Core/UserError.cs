namespace DD2OutfitEditor.Core;

/// <summary>
/// 面向用户的失败：<see cref="Code"/> 是语言包键的后半段（界面查 <c>err.&lt;code&gt;</c> 并用 <see cref="Args"/> 填占位符），
/// <see cref="Exception.Message"/> 只留技术细节（进日志 / 未知键时兜底显示）。
/// Core 里凡是可能被界面直接展示给用户的失败，一律抛它而不是裸的 InvalidOperationException 中文句子。
/// </summary>
public sealed class UserError : Exception
{
    public string Code { get; }
    public object?[] Args { get; }

    public UserError(string code, params object?[] args) : base(Describe(code, args))
    {
        Code = code;
        Args = args;
    }

    public UserError(string code, Exception inner, params object?[] args) : base(Describe(code, args), inner)
    {
        Code = code;
        Args = args;
    }

    private static string Describe(string code, object?[] args) =>
        args.Length == 0 ? code : code + ": " + string.Join(", ", args);
}
