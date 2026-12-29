using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 对话框操作反馈（第9批）：统一维护 Error（顶部错误条）与 Status（底部状态行）；
/// <see cref="RunAsync"/> 统一 try/catch + app.log，避免各对话框各写一套重复分支。
/// </summary>
public sealed class DialogFeedback
{
    /// <summary>错误文案/错误码（null = 无错误）。</summary>
    public string? Error { get; private set; }

    /// <summary>操作结果状态（"" = 不显示）。</summary>
    public string Status { get; private set; } = "";

    /// <summary>同时设置错误与状态（保留原「错误非空时状态是否同时显示」的调用方语义）。</summary>
    public void Set(string? error, string status = "")
    {
        Error = error;
        Status = status;
    }

    public void Ok(string status = "")
    {
        Error = null;
        Status = status;
    }

    public void ClearError() => Error = null;

    /// <summary>执行可能抛异常的操作：异常转成 Error，日志带 scope 前缀（与原各对话框的 "xxx crashed" 口径一致）。</summary>
    public async Task RunAsync(string scope, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Set(e.Message, "");
            AppPaths.Log($"{scope} crashed: {e}");
        }
    }
}
