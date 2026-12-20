using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DD2OutfitEditor.Shell;

/// <summary>
/// 单一实例：用命名 Mutex 判定；第二个实例不启动任何东西，只把已有窗口拉到前台然后退出。
///
/// 为什么不能只靠 Mutex 提示「已在运行」：这软件常被拖到副屏、或者被别的窗口盖住，
/// 用户再点一次图标时看不到任何反应会以为程序崩了。所以顺手把已有窗口还原+激活。
/// </summary>
internal static class SingleInstance
{
    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    /// <summary>
    /// 试着拿到单实例锁。<paramref name="mutex"/> 必须活到进程结束（用 using 持有）。
    /// 返回 false 时表示已有实例在跑，调用方应直接退出。
    /// </summary>
    public static bool TryAcquire(out Mutex? mutex, bool headless = false)
    {
        // headless 用独立名字：调试/测试时可以和一个正常窗口并行跑
        var name = headless ? @"Local\DD2OutfitEditor.headless" : @"Local\DD2OutfitEditor.single";
        var m = new Mutex(initiallyOwned: true, name, out var createdNew);
        if (createdNew)
        {
            mutex = m;
            return true;
        }
        m.Dispose();
        mutex = null;
        return false;
    }

    /// <summary>把已在运行的那个实例的窗口还原并拉到前台。找不到窗口就什么也不做。</summary>
    public static bool ActivateExisting(string processName = "DD2OutfitEditor")
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, SW_RESTORE);
                    SetForegroundWindow(p.MainWindowHandle);
                    return true;
                }
                catch { /* 进程刚退出/无权限，继续找 */ }
                finally { p.Dispose(); }
            }
        }
        catch { /* 枚举失败就算了，反正是尽力而为 */ }
        return false;
    }
}
