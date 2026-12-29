using DD2OutfitEditor.Core;
using DD2OutfitEditor.Shell;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 开发期工具：把全部 pak 的 MANIFEST 路径导成一份表，用来生成 res/paths/dd2.list.gz
        var dumpIdx = Array.FindIndex(args, a => string.Equals(a, "--dump-paths", StringComparison.OrdinalIgnoreCase));
        if (dumpIdx >= 0 && dumpIdx + 2 < args.Length)
        {
            var gameDir = args[dumpIdx + 1];
            var outFile = args[dumpIdx + 2];
            var rows = GameFiles.DumpManifestPaths(gameDir, AppPaths.Log).ToArray();
            File.WriteAllLines(outFile, rows);
            Console.WriteLine($"导出 {rows.Length} 条 -> {outFile}");
            return;
        }

        // 开发工具：架构硬规则（--arch-lint）。越界即非 0，tools/check.sh 会跑。
        if (args.Contains("--arch-lint", StringComparer.OrdinalIgnoreCase))
        {
            var root = UiLint.FindRepoRoot(AppContext.BaseDirectory) ?? Directory.GetCurrentDirectory();
            var allowPath = Path.Combine(root, "src", "DD2OutfitEditor", "ArchLint.allow");
            var allow = File.Exists(allowPath) ? File.ReadAllLines(allowPath) : [];
            var violations = ArchLint.Scan(root, allow);

            foreach (var v in violations)
                Console.WriteLine($"  {v.Rule}  {v.File}:{v.Line}  {v.Text}");
            Console.WriteLine($"arch violations: {violations.Count}");
            Environment.ExitCode = violations.Count == 0 ? 0 : 1;
            return;
        }

        // 开发工具：UI 规范检查（--ui-lint 打印；--ui-lint --write-baseline 重写基线）
        if (args.Contains("--ui-lint", StringComparer.OrdinalIgnoreCase))
        {
            var root = UiLint.FindRepoRoot(AppContext.BaseDirectory) ?? Directory.GetCurrentDirectory();
            var allow = Path.Combine(root, "src", "DD2OutfitEditor", "UiLint.allow");
            if (args.Contains("--write-baseline", StringComparer.OrdinalIgnoreCase))
            {
                File.WriteAllText(allow, UiLint.BuildBaselineText(root));
                Console.WriteLine("baseline -> " + allow);
            }
            var all = UiLint.Scan(root);
            var over = UiLint.Excess(root, allow);
            Console.WriteLine($"violations: {all.Count}, over baseline: {over.Count}");
            foreach (var g in all.GroupBy(v => v.File + " | " + v.Rule).OrderByDescending(g => g.Count()))
                Console.WriteLine($"  {g.Key} × {g.Count()}");
            foreach (var v in over.Take(10)) Console.WriteLine($"  OVER {v.File}:{v.Line} {v.Rule}");
            return;
        }

#if DEBUG
        // 开发期：网页资源从磁盘上的 wwwroot 读（改一行 CSS / JS 不用重编译）。
        // 只在 Debug 构建里编译这段——发布产物没有这条路，读的永远是嵌进 exe 的那份。
        if (args.Contains("--web-from-disk", StringComparer.OrdinalIgnoreCase))
        {
            var repoRoot = UiLint.FindRepoRoot(AppContext.BaseDirectory);
            var www = repoRoot == null ? null : Path.Combine(repoRoot, "src", "DD2OutfitEditor", "wwwroot");
            if (www != null && Directory.Exists(www))
            {
                WebAssets.DiskRoot = www;
                AppPaths.Log("web assets: disk mode -> " + www);
            }
            else
            {
                AppPaths.Log("web assets: --web-from-disk 但找不到仓库里的 wwwroot，按嵌入资源跑");
            }
        }
#endif

        var headless = args.Contains("--headless", StringComparer.OrdinalIgnoreCase);

        // 开发工具：UI 规范一致性审计（起一个离屏窗口，跑 tools/ui-audit.js，打印结果并退出）
        var auditIdx = Array.FindIndex(args, a => string.Equals(a, "--ui-audit", StringComparison.OrdinalIgnoreCase));
        var auditScript = auditIdx >= 0 && args.Length > auditIdx + 1 && !args[auditIdx + 1].StartsWith("--")
            ? args[auditIdx + 1]
            : null;

        // 单一实例：第二个实例只把已有窗口拉到前台，然后直接退出（不建 host、不绑端口）
        if (!SingleInstance.TryAcquire(out var singleInstance, headless))
        {
            var activated = SingleInstance.ActivateExisting();
            AppPaths.Log("Another instance is running, exiting" + (activated ? " (brought existing window to front)" : " (no window found)"));
            return;
        }

        if (!headless) ApplicationConfiguration.Initialize();

        var host = new AppHost();
        var server = new ApiServer(host, headless);
        try
        {
            host.Url = server.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // 绑不上本机端口（临时端口被占光 / 被防火墙/安全软件拦）时别静默闪退：写日志 + 弹窗说清楚
            AppPaths.Log("Server start failed: " + ex);
            if (!headless)
                MessageBox.Show("无法启动本机服务（端口或安全软件拦截）：\n" + ex.Message,
                    "DD2 Outfit Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        host.Start();
        host.Startup.Start(host);   // 路径清单 → 等数据 → 兼容表 → 就绪（一步完了才下一步）

        AppPaths.Log("==== start " + host.Url + (headless ? " (headless)" : "") + " ====");

        if (headless)
        {
            // 调试用：保持服务不退出，靠 HTTP 验证
            Thread.Sleep(Timeout.Infinite);
            return;
        }

        var window = new MainWindow(host, server.AppState);
        if (auditIdx >= 0) window.AuditScriptPath = auditScript ?? DefaultAuditScript();
        Application.Run(window);
    }

    /// <summary>没显式给脚本路径时，从 exe 目录往上找 tools/ui-audit.js。</summary>
    private static string? DefaultAuditScript()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var p = Path.Combine(dir.FullName, "tools", "ui-audit.js");
            if (File.Exists(p)) return p;
            dir = dir.Parent;
        }
        return null;
    }
}
