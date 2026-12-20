using System.Runtime.InteropServices;
using DD2OutfitEditor.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DD2OutfitEditor.Shell;

public sealed class MainWindow : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int WM_NCHITTEST = 0x84;
    private const int WM_GETMINMAXINFO = 0x24;
    private const int HTCAPTION = 2;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
                      HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int ResizeBorder = 6;

    // 无边框窗口：四边/四角可拖拽改大小，最大化不盖任务栏
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            if ((int)m.Result == 1)      // HTCLIENT
            {
                var p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF),
                                                (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                int b = ResizeBorder;
                bool left = p.X <= b, right = p.X >= ClientSize.Width - b;
                bool top = p.Y <= b, bottom = p.Y >= ClientSize.Height - b;
                m.Result = (IntPtr)(left && top ? HTTOPLEFT : right && top ? HTTOPRIGHT :
                                    left && bottom ? HTBOTTOMLEFT : right && bottom ? HTBOTTOMRIGHT :
                                    left ? HTLEFT : right ? HTRIGHT : top ? HTTOP : bottom ? HTBOTTOM : 1);
            }
            return;
        }
        base.WndProc(ref m);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    /// <summary>
    /// 页面边缘按下时由前端发起缩放。WebView2 的 Chrome 子窗口会吃掉
    /// WM_NCHITTEST（永远返回 HTCLIENT），窗口自己的热区收不到，只能从页面把
    /// 缩放动作交回系统：ReleaseCapture + WM_NCLBUTTONDOWN(HTxxx) 进入系统缩放循环。
    /// </summary>
    private void StartResize(string edge)
    {
        if (WindowState != FormWindowState.Normal) return;
        int ht = edge switch
        {
            "l" => HTLEFT, "r" => HTRIGHT, "t" => HTTOP, "b" => HTBOTTOM,
            "tl" => HTTOPLEFT, "tr" => HTTOPRIGHT, "bl" => HTBOTTOMLEFT, "br" => HTBOTTOMRIGHT,
            _ => 0,
        };
        if (ht == 0) return;
        AppPaths.Log("Page-initiated resize: " + edge);
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)ht, IntPtr.Zero);
    }

    private void DragWindow()
    {
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    private void ToggleMax()
    {
        if (WindowState == FormWindowState.Maximized)
        {
            WindowState = FormWindowState.Normal;
            return;
        }

        // 无边框窗口最大化会盖住任务栏/满屏出血：用 MaximizedBounds 限到工作区。
        // 不要再用 WM_GETMINMAXINFO 手算 ptMaxPosition —— 多显示器 + 高 DPI 下
        // 会把窗口推到屏幕外的负坐标（实测 -640,-336）。
        var wa = Screen.FromControl(this).WorkingArea;
        MaximizedBounds = wa;
        WindowState = FormWindowState.Maximized;
        AppPaths.Log($"Maximize: work area {wa.Width}x{wa.Height} @ ({wa.X},{wa.Y})");
    }

    /// <summary>把原生标题栏刷成暗色，去掉顶上那条白杠。</summary>
    private void ApplyDarkTitleBar()
    {
        try
        {
            int on = 1;
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE（Win10 2004+）；19 = 早期预览版编号
            if (DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref on, sizeof(int));
            int round = 2;   // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND（Win11）
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        }
        catch { /* 老系统不支持就算了，不影响功能 */ }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiLayout();      // 句柄建好之后 DeviceDpi 才是当前显示器的真值
        ApplyDarkTitleBar();
    }

    private readonly AppHost _host;
    private readonly WebView2Ex _web = new() { Dock = DockStyle.Fill };
    private NotifyIcon? _tray;

    /// <summary>WebView2 的窗口会吃掉边缘的 WM_NCHITTEST，必须由它自己回报缩放热区。</summary>
    private sealed class WebView2Ex : WebView2
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && FindForm()?.WindowState == FormWindowState.Normal)
            {
                // 全部按物理像素算：ClientSize/PointToClient 在 PerMonitorV2 下是 DIP，跟 lParam 对不上
                GetWindowRect(Handle, out var wr);
                GetClientRect(Handle, out var cr);
                int x = (short)(m.LParam.ToInt64() & 0xFFFF) - wr.Left;
                int y = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF) - wr.Top;
                int b = ResizeBorder;
                bool left = x <= b, right = x >= cr.Right - b;
                bool top = y <= b, bottom = y >= cr.Bottom - b;
                if (left || right || top || bottom)
                {
                    m.Result = (IntPtr)(left && top ? HTTOPLEFT : right && top ? HTTOPRIGHT :
                                        left && bottom ? HTBOTTOMLEFT : right && bottom ? HTBOTTOMRIGHT :
                                        left ? HTLEFT : right ? HTRIGHT : top ? HTTOP : HTBOTTOM);
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }

    public MainWindow(AppHost host)
    {
        _host = host;
        Text = "DD2 Outfit Editor";   // 软件名不翻译，固定英文
        FormBorderStyle = FormBorderStyle.None;   // 无系统标题栏，标题栏由页面自绘
        AutoScaleMode = AutoScaleMode.None;       // 别让 WinForms 缩放 WebView2，否则画面只有窗口的 60%
        BackColor = Color.FromArgb(17, 21, 19);   // #111513 = tokens.css --bg-0（非 3D 区域统一底色；WinForms 壳读不到 CSS 变量）

        // 尺寸一律按 DIP（96 DPI 逻辑像素）写死，句柄建好后在 ApplyDpiLayout 里换算成物理像素。
        // 如果直接写物理像素：缩放 150% 时 ClientSize 1920×1080 只换到 1280×720 的 CSS 视口，
        // 版式基准 1600×900 永远达不到（WebView2 的 CSS px = 物理 px ÷ 缩放比）。
        MinimumSize = new Size(MinCssW, MinCssH);
        StartPosition = FormStartPosition.Manual;   // 位置在 ApplyDpiLayout 里按 DPI 算

        Controls.Add(_web);
        Resize += (_, _) => { _web.Bounds = ClientRectangle; };
        Load += async (_, _) => await InitAsync();
        Load += (_, _) => LogWindowState();
    }

    // ── 版式基准（CSS px，缩放无关）────────────────────────────────
    private const int MinCssW = 1280, MinCssH = 720;       // 视口永不小于它（1280×720 → 三栏 320/320/640）
    private const int DefaultCssW = 1280, DefaultCssH = 720;   // 首次打开的默认视口
    private bool _startMaximized;

    /// <summary>--ui-audit 传入的脚本路径。非 null 时窗口移到屏幕外、加载完跑脚本、打印结果并退出。</summary>
    public string? AuditScriptPath;

    /// <summary>逻辑像素 → 指定 DPI 的物理像素。</summary>
    private static int Dip(int v, int dpi) => (int)Math.Round(v * dpi / 96.0);

    private int Dip(int v) => Dip(v, DeviceDpi > 0 ? DeviceDpi : 96);

    /// <summary>
    /// 按当前显示器 DPI 落地窗口尺寸：DIP 基准 × 缩放比 = 物理像素，
    /// 这样 CSS 视口恒等于 DIP 数值（150% 下 1600 CSS = 2400 物理）。
    /// 必须在句柄建好之后调用 —— 构造期 DeviceDpi 还是 96。
    /// </summary>
    private void ApplyDpiLayout()
    {
        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        int minW = Dip(MinCssW, dpi), minH = Dip(MinCssH, dpi);

        bool restored = TryGetSavedDips(_host.Settings, out var dip, out bool startMaximized);
        _startMaximized = restored && startMaximized;

        int w = restored ? Math.Max(minW, Dip(dip.Width, dpi)) : Dip(DefaultCssW, dpi);
        int h = restored ? Math.Max(minH, Dip(dip.Height, dpi)) : Dip(DefaultCssH, dpi);

        // 保存的是 DIP，先换算成物理再找它在哪块屏上
        var probe = restored ? new Point(Dip(dip.X, dpi), Dip(dip.Y, dpi)) : new Point(0, 0);
        var wa = Screen.FromPoint(probe).WorkingArea;

        // 小屏兜底：工作区（物理像素）装不下就收，此时基准只能让步
        if (wa.Width < minW || wa.Height < minH)
        {
            minW = Math.Min(minW, wa.Width);
            minH = Math.Min(minH, wa.Height);
            AppPaths.Log($"屏幕 {wa.Width}x{wa.Height} 小于版式基准 {Dip(MinCssW, dpi)}x{Dip(MinCssH, dpi)}，最小尺寸降级");
        }
        MinimumSize = new Size(minW, minH);

        w = Math.Min(Math.Max(w, minW), wa.Width);
        h = Math.Min(Math.Max(h, minH), wa.Height);
        ClientSize = new Size(w, h);

        if (AuditScriptPath != null)
        {
            // 审计模式：放到屏幕外，看得见才渲染，但用户看不到
            ClientSize = new Size(1280, 720);
            Location = new Point(-6000, -6000);
            return;
        }

        Location = restored
            ? new Point(Math.Clamp(probe.X, wa.Left, Math.Max(wa.Left, wa.Right - w)),
                        Math.Clamp(probe.Y, wa.Top, Math.Max(wa.Top, wa.Bottom - h)))
            : new Point(wa.X + Math.Max(0, (wa.Width - w) / 2),
                        wa.Y + Math.Max(0, (wa.Height - h) / 2));
    }

    /// <summary>
    /// 窗口被拖到别的 DPI 的屏上（主副屏缩放不同）：
    /// ① 最小尺寸按新 DPI 重算（否则到副屏就被压小）；
    /// ② 按旧 DPI 记下的逻辑尺寸（DIP）在新 DPI 下还原成物理像素 —— CSS 视口保持同一份 1280×720，界面不会忽大忽小；
    /// ③ WebView2 的 HWND 自己不会跟着重算缩放（症状：跨屏后界面还是旧比例，手动拖一下窗口边才切），
    ///    所以这里替用户「把窗口拖小 1px 再放回去」，让它的 HWND 收到一次真实 resize 才会按新 DPI 重排。
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        int oldDpi = e.DeviceDpiOld > 0 ? e.DeviceDpiOld : 96;
        int dpi = e.DeviceDpiNew > 0 ? e.DeviceDpiNew : 96;
        // 旧 DPI 下的逻辑尺寸（DIP）—— 跨屏后要保住的 CSS 视口
        var dip = new Size((int)Math.Round(ClientSize.Width * 96.0 / oldDpi),
                           (int)Math.Round(ClientSize.Height * 96.0 / oldDpi));

        base.OnDpiChanged(e);   // WinForms 会按系统建议的矩形缩放窗口

        var wa = Screen.FromControl(this).WorkingArea;
        int minW = Dip(MinCssW, dpi), minH = Dip(MinCssH, dpi);
        if (wa.Width < minW || wa.Height < minH)
        {
            minW = Math.Min(minW, wa.Width);
            minH = Math.Min(minH, wa.Height);
        }
        MinimumSize = new Size(minW, minH);

        if (WindowState == FormWindowState.Normal && AuditScriptPath == null && dip.Width > 0 && dip.Height > 0)
        {
            int w = Math.Min(Math.Max(Dip(dip.Width, dpi), minW), wa.Width);
            int h = Math.Min(Math.Max(Dip(dip.Height, dpi), minH), wa.Height);
            ClientSize = new Size(w, h);
        }

        AppPaths.Log($"DpiChanged: {oldDpi} → {dpi}, 最小物理尺寸 {MinimumSize.Width}x{MinimumSize.Height} " +
                     $"(CSS {MinCssW}x{MinCssH}), client={ClientSize.Width}x{ClientSize.Height}, dip={dip.Width}x{dip.Height}");
        BeginInvoke(new Action(() => AfterDpiChanged(dpi)));
    }

    /// <summary>
    /// 跨屏 DPI 变完之后：把 WebView2 的栅格化比例亲自设成 新DPI/96，并把页面的 devicePixelRatio 打进日志（验收用）。
    /// 之前试过「把窗口 Bounds 缩 1px 再放回去」逼 WebView2 自己切 —— 实测无效（用户：低→高还是不变、高→低超级大）：
    /// WebView2 的 CoreWebView2Controller.ShouldDetectMonitorScaleChanges 在这个 WinForms 宿主里跨屏不会自己触发，
    /// 要手拖窗口才切；按文档「宿主自己管」这条（ShouldDetect=false + 自己设 RasterizationScale）才可靠。
    /// </summary>
    private async void AfterDpiChanged(int dpi)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            AppPaths.Log("dpi: page before " + await ReadPageDpiAsync());
            ApplyRasterizationScale(dpi);
            await Task.Delay(150);
            if (!IsDisposed) AppPaths.Log("dpi: page after " + await ReadPageDpiAsync());
        }
        catch (Exception ex) { AppPaths.Log("dpi: AfterDpiChanged failed: " + ex.Message); }
    }

    private async Task<string> ReadPageDpiAsync()
    {
        try
        {
            if (_web.CoreWebView2 == null) return "(no core)";
            return await _web.CoreWebView2.ExecuteScriptAsync(
                "JSON.stringify({dpr:devicePixelRatio,w:innerWidth,h:innerHeight})");
        }
        catch (Exception ex) { return "(read failed: " + ex.Message + ")"; }
    }

    /// <summary>
    /// 由壳自己管 WebView2 的栅格化比例（= DPI / 96）：关掉它的自动检测，设 RasterizationScale。
    /// WinForms 的 WebView2 控件不公开 controller，只能反射拿私有字段 <c>_coreWebView2Controller</c>（SDK 1.0.4370.26 里叫这个）；
    /// 成功 / 失败都写一行日志（<c>dpi: RasterizationScale …</c>），以后换 SDK 字段改名时一眼能看出是反射失败而不是 DPI 又坏了。
    /// </summary>
    private void ApplyRasterizationScale(int dpi)
    {
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;
        try
        {
            var field = typeof(WebView2).GetField("_coreWebView2Controller",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var ctrl = field?.GetValue(_web);
            if (ctrl == null)
            {
                AppPaths.Log("dpi: no CoreWebView2Controller yet, skip RasterizationScale");
                return;
            }
            var type = ctrl.GetType();
            var detect = type.GetProperty("ShouldDetectMonitorScaleChanges");
            if (detect is { CanWrite: true }) detect.SetValue(ctrl, false);
            var rs = type.GetProperty("RasterizationScale");
            if (rs == null || !rs.CanWrite)
            {
                AppPaths.Log("dpi: RasterizationScale not writable, skip");
                return;
            }
            var before = rs.GetValue(ctrl);
            rs.SetValue(ctrl, scale);
            AppPaths.Log($"dpi: RasterizationScale {before} → {scale} (dpi {dpi})");
        }
        catch (Exception ex)
        {
            AppPaths.Log("dpi: set RasterizationScale failed: " + ex.Message);
        }
    }

    /// <summary>跑一次 UI 规范审计（脚本见 tools/ui-audit.js），结果打到 stdout，退出码表示有没有违规。</summary>
    private async Task RunAuditAsync()
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }   // 让 stdout 里的中文标签可读（JSON 本身是 ASCII 也能判）
        // 先等闸门关掉（数据就绪）：刚 NavigationCompleted 的 2.5s 里 startup 还在跑，闸门「等待游戏数据」盖着页面，
        // 这时候审的是闸门按钮。真闸门（没游戏数据 / 没选路径）不会关，等满就审闸门那页（按 gate 规格查）。
        try
        {
            for (var i = 0; i < 40; i++)
            {
                var gate = await _web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.gate') ? 1 : 0");
                if (gate == "0") break;
                await Task.Delay(500);
            }
        }
        catch { }

        string script;
        try { script = File.ReadAllText(AuditScriptPath!); }
        catch (Exception e)
        {
            Console.WriteLine("AUDIT 脚本读取失败: " + e.Message);
            Environment.ExitCode = 2;
            Close();
            return;
        }

        string raw;
        try { raw = await _web.CoreWebView2.ExecuteScriptAsync(script); }
        catch (Exception e)
        {
            Console.WriteLine("AUDIT 执行失败: " + e.Message);
            Environment.ExitCode = 3;
            Close();
            return;
        }

        // ExecuteScriptAsync 返回的是 JSON 字符串字面量，先解一层
        var json = raw.Trim();
        if (json.StartsWith("\"") && json.EndsWith("\""))
            json = System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? json;

        Console.WriteLine("AUDIT " + json);
        var ok = json.Contains("\"textBad\":0");
        Environment.Exit(ok ? 0 : 1);
    }

    private void LogWindowState()
    {
        var wa = Screen.FromControl(this).WorkingArea;
        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        AppPaths.Log($"Window: dpi={dpi} client={ClientSize.Width}x{ClientSize.Height} " +
                     $"screen={wa.Width}x{wa.Height} 预计CSS={ClientSize.Width * 96 / dpi}x{ClientSize.Height * 96 / dpi} " +
                     $"min={MinimumSize.Width}x{MinimumSize.Height}");
        if (_startMaximized) WindowState = FormWindowState.Maximized;
    }

    private bool _closeConfirmed;
    private TaskCompletionSource<(bool Save, bool Remember)>? _closeAnswer;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState != FormWindowState.Minimized) return;
        if (!_host.Settings.MinimizeToTray) return;

        EnsureTray(true);
        Hide();
        AppPaths.Log("Minimized to tray");
        try { _tray?.ShowBalloonTip(1500); } catch { }
    }

    /// <summary>建/删托盘图标。托盘菜单：打开、退出（退出走正常关窗流程）。</summary>
    private void EnsureTray(bool on)
    {
        if (!on)
        {
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            return;
        }
        if (_tray != null) return;

        var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开", null, (_, _) => RestoreFromTray());
        menu.Items.Add("退出", null, (_, _) => { _closeConfirmed = true; RestoreFromTray(false); Close(); });

        _tray = new NotifyIcon
        {
            Icon = icon,
            Text = "DD2 Outfit Editor",
            BalloonTipTitle = "DD2 Outfit Editor",
            BalloonTipText = "已最小化到托盘，双击图标恢复",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray(bool show = true)
    {
        if (!show) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveWindowPlacement();

        // 用户主动关窗（✕ / Alt+F4 / 任务栏）才走询问/保存流程；
        // 系统关机、进程退出这类直接放行，避免卡住关机。
        var userClosing = e.CloseReason is CloseReason.UserClosing or CloseReason.TaskManagerClosing;
        if (!_closeConfirmed && userClosing)
        {
            e.Cancel = true;
            _ = BeginCloseAsync();
            return;
        }

        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        WorkspaceState.Active?.Dispose();
        base.OnFormClosing(e);
    }

    private async Task BeginCloseAsync()
    {
        var st = _host.Settings;
        var save = st.SaveOnClose;

        if (st.SaveOnClose && st.CloseAsk)
        {
            _closeAnswer = new TaskCompletionSource<(bool, bool)>();
            try { await _web.CoreWebView2.ExecuteScriptAsync("window.__dd2CloseAsk && window.__dd2CloseAsk()"); }
            catch (Exception ex) { AppPaths.Log("Showing close prompt failed: " + ex.Message); }

            var done = await Task.WhenAny(_closeAnswer.Task, Task.Delay(20000)) == _closeAnswer.Task;
            if (done)
            {
                var (ansSave, remember) = _closeAnswer.Task.Result;
                save = ansSave;
                if (remember)
                {
                    st.CloseAsk = false;
                    st.CloseSave = ansSave;
                    st.Save();
                }
            }
            else
            {
                save = st.CloseSave;   // 页面没响应（卡死）→ 按上次答案走
                AppPaths.Log("Close prompt timed out, using last answer: save=" + save);
            }
        }
        else if (!st.CloseAsk)
        {
            save = st.CloseSave;
        }

        if (!save) WorkspaceState.Active?.DiscardPendingEdits();

        if (save)
        {
            var flushed = true;
            try { flushed = WorkspaceState.Active?.FlushEdits() ?? true; }
            catch (Exception ex) { AppPaths.Log("Saving edits on close failed: " + ex.Message); flushed = false; }

            if (!flushed)
            {
                // 落盘失败就不关窗：关掉等于把未保存的改动丢掉，且用户无从知道。
                AppPaths.Log("Close blocked: edits not persisted");
                MessageBox.Show(this,
                    "保存失败，窗口保持打开，以免丢失改动。\n" +
                    "Save failed — the window stays open so nothing is lost.\n\n" +
                    (WorkspaceState.Active?.SaveError ?? ""),
                    "DD2 Outfit Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;      // 不设 _closeConfirmed，窗口继续开着；顶栏「重试」可再存
            }

            try { await _web.CoreWebView2.ExecuteScriptAsync("window.__dd2Prefs && window.__dd2Prefs.flush()"); }
            catch (Exception ex) { AppPaths.Log("Saving prefs on close failed: " + ex.Message); }
        }

        _closeConfirmed = true;
        Close();
    }

    /// <summary>读上次窗口矩形（单位 DIP）。位置是否还在屏内，由 ApplyDpiLayout 用物理工作区夹紧。</summary>
    private static bool TryGetSavedDips(Settings s, out Rectangle dip, out bool maximized)
    {
        maximized = string.Equals(s.WindowState, "Maximized", StringComparison.OrdinalIgnoreCase);
        dip = default;
        if (s.WinW is not int w || s.WinH is not int h || s.WinX is not int x || s.WinY is not int y)
            return false;
        if (w <= 0 || h <= 0) return false;
        // 明显不是 DIP 的脏数据（比如换成物理像素存过）就丢掉，回默认尺寸
        if (w > 10000 || h > 10000) return false;
        dip = new Rectangle(x, y, w, h);
        return true;
    }

    private void SaveWindowPlacement()
    {
        if (AuditScriptPath != null) return;   // 审计模式窗口在屏幕外，别把位置存进去
        try
        {
            var s = _host.Settings;
            // 最大化/最小化时 Bounds 不是正常尺寸，统一取 RestoreBounds。
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (b.Width > 0 && b.Height > 0)
            {
                // 存 DIP 不存物理像素：换显示器、改缩放之后窗口占比不变
                double k = (DeviceDpi > 0 ? DeviceDpi : 96) / 96.0;
                s.WinW = (int)Math.Round(b.Width / k);
                s.WinH = (int)Math.Round(b.Height / k);
                s.WinX = (int)Math.Round(b.X / k);
                s.WinY = (int)Math.Round(b.Y / k);
            }
            s.WindowState = WindowState == FormWindowState.Maximized ? "Maximized" : "Normal";
            s.Save();
            AppPaths.Log($"Window saved: {s.WinW}x{s.WinH} DIP @ ({s.WinX},{s.WinY}) {s.WindowState} (dpi={DeviceDpi})");
        }
        catch (Exception ex)
        {
            AppPaths.Log("Saving window position failed: " + ex.Message);
        }
    }

    private async Task InitAsync()
    {
        try
        {
            // 开发期调试：DD2_WEBVIEW_DEBUG=1 时开 CDP 端口，方便外部读岛内状态（发布版默认关闭）
            var debugPort = Environment.GetEnvironmentVariable("DD2_WEBVIEW_DEBUG") == "1";
            // 缓存清理必须在环境创建前做（此时 webview2 目录没被占用）
            WebViewCache.PruneIfLarge();
            var options = new CoreWebView2EnvironmentOptions(
                WebViewCache.BrowserArguments(debugPort ? "--remote-debugging-port=9222" : null));
            var env = await CoreWebView2Environment.CreateAsync(null,
                Path.Combine(AppPaths.DataDir, "webview2"), options);
            await _web.EnsureCoreWebView2Async(env);
            ApplyRasterizationScale(DeviceDpi);   // 一开始就关掉 WebView2 自己的 DPI 自动检测，由壳统一设 RasterizationScale
            var s = _web.CoreWebView2.Settings;
            s.AreDevToolsEnabled = debugPort;   // 发布版关：普通用户不该在控制台里跑脚本（审查 2026-12-20）
            s.IsStatusBarEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.IsZoomControlEnabled = true;

            // 导航锁：只允许待在自己的源（http://127.0.0.1:<随机端口>）；外部链接/弹窗一律拦（同源页面 == 能调 /api/*）
            static bool SameOrigin(string? uri, string? origin)
            {
                if (string.IsNullOrEmpty(uri) || string.IsNullOrEmpty(origin)) return false;
                return Uri.TryCreate(uri, UriKind.Absolute, out var u)
                    && string.Equals(u.GetLeftPart(UriPartial.Authority), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            }
            _web.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!SameOrigin(e.Uri, _host.Url))
                {
                    e.Cancel = true;
                    AppPaths.Log("Navigation blocked: " + e.Uri);
                }
            };
            _web.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;

            _web.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                var raw = e.TryGetWebMessageAsString();
                var msg = raw ?? "";
                // 需要带参数的（另存为）走 JSON 字符串
                if (msg.StartsWith("{"))
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(msg);
                        var type = doc.RootElement.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                        if (type == "resize")
                        {
                            var edge = doc.RootElement.TryGetProperty("edge", out var eg) ? eg.GetString() : null;
                            StartResize(edge ?? "");
                        }
                        if (type == "close-answer")
                        {
                            var save = doc.RootElement.TryGetProperty("save", out var sv) && sv.ValueKind == System.Text.Json.JsonValueKind.True;
                            var remember = doc.RootElement.TryGetProperty("remember", out var rm) && rm.ValueKind == System.Text.Json.JsonValueKind.True;
                            _closeAnswer?.TrySetResult((save, remember));
                        }
                        if (type == "tray")
                            EnsureTray(doc.RootElement.TryGetProperty("on", out var ton) && ton.ValueKind == System.Text.Json.JsonValueKind.True);
                        if (type == "save-file")
                        {
                            var nm = doc.RootElement.TryGetProperty("name", out var nmEl) ? nmEl.GetString() : null;
                            var kind = doc.RootElement.TryGetProperty("kind", out var kEl) ? kEl.GetString() : null;
                            SaveFileAs(nm ?? "export", kind ?? "");
                        }
                    }
                    catch (Exception ex) { AppPaths.Log("Page JSON message parse failed: " + ex.Message); }
                    return;
                }
                AppPaths.Log("Page message: " + msg);
                switch (msg)
                {
                    case "drag": DragWindow(); break;
                    case "min": WindowState = FormWindowState.Minimized; break;
                    case "max": ToggleMax(); break;
                    case "close": Close(); break;
                    case "pick-game-dir": PickGameDir(); break;
                    case "pick-folder": PickModsFolder(); break;   // 导出前选 Mods 目录
                    case "open-game-dir":
                    {
                        try
                        {
                            var dir = _host.Settings.GameDir;
                            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = dir, UseShellExecute = true });
                            else AppPaths.Log("Opening game folder failed: folder missing");
                        }
                        catch (Exception ex) { AppPaths.Log("Opening game folder failed: " + ex.Message); }
                        break;
                    }
                    case "open-app-dir":
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = AppPaths.BaseDir,
                                UseShellExecute = true,
                            });
                            AppPaths.Log("Opening program folder: " + AppPaths.BaseDir);
                        }
                        catch (Exception ex) { AppPaths.Log("Opening program folder failed: " + ex.Message); }
                        break;
                    }
                }
            };
            _web.Source = new Uri(_host.Url!);
            // 落地后实测 CSS 视口 + 三栏实际列宽：验证「1280×720 基准 / 1:1:2」是否真的成立（读数据，不靠截图量）
            _web.CoreWebView2.NavigationCompleted += async (_, __) =>
            {
                try
                {
                    // ExecuteScriptAsync 不会 await Promise，只能同步读一次 + 延迟再读一次
                    var vp = await _web.CoreWebView2.ExecuteScriptAsync(
                        "JSON.stringify({w:innerWidth,h:innerHeight,dpr:devicePixelRatio})");
                    AppPaths.Log("Viewport: " + vp);
                    await Task.Delay(2500);   // 等 Blazor 把三栏渲染出来
                    var cols = await _web.CoreWebView2.ExecuteScriptAsync(
                        "(function(){var s=document.querySelector('.p1shell');" +
                        "return JSON.stringify({w:innerWidth,h:innerHeight," +
                        "cols:s?getComputedStyle(s).gridTemplateColumns:'n/a'});})()");
                    AppPaths.Log("Columns: " + cols);
                    if (AuditScriptPath != null) await RunAuditAsync();
                }
                catch (Exception ex) { AppPaths.Log("Reading viewport failed: " + ex.Message); }
            };
            // 调试钩子：设 DD2_MME_TEST_PICK=1 启动时自动弹一次「选 Mods 目录」对话框
            if (Environment.GetEnvironmentVariable("DD2_MME_TEST_PICK") == "1") PickModsFolder();
            if (Environment.GetEnvironmentVariable("DD2_MME_TEST_SAVE") == "1") SaveFileAs("DD2OE.zip", "zip");
        }
        catch (Exception e)
        {
            AppPaths.Log("WebView2 init failed, falling back to browser: " + e.Message);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_host.Url!) { UseShellExecute = true }); }
            catch { }
        }
    }

    private static bool _picking;
    private static DateTime _lastPick = DateTime.MinValue;

    /// <summary>给前端弹原生「另存为」对话框（导出 MOD 包 / 导出 JSON）。
    /// 结果通过 ExecuteScriptAsync 回调页面里的 window.__saveFileCb(path|null)。</summary>
    private void SaveFileAs(string suggested, string kind)
    {
        string? path = null;
        try
        {
            using var dlg = new SaveFileDialog
            {
                FileName = suggested,
                OverwritePrompt = true,
                AddExtension = true,
                InitialDirectory = Directory.Exists(_host.Settings.ModsDir ?? "")
                    ? _host.Settings.ModsDir!
                    : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            };
            if (kind == "zip") { dlg.Filter = "Fluffy Mod 包 (*.zip)|*.zip"; dlg.DefaultExt = "zip"; }
            else { dlg.Filter = "JSON 文件 (*.json)|*.json"; dlg.DefaultExt = "json"; }
            if (dlg.ShowDialog(this) == DialogResult.OK) path = dlg.FileName;
        }
        catch (Exception e) { AppPaths.Log("Save dialog failed: " + e.Message); }

        AppPaths.Log("Saved as: " + (path ?? "(cancelled)"));
        var arg = path == null ? "null" : System.Text.Json.JsonSerializer.Serialize(path);
        try { _web.CoreWebView2?.ExecuteScriptAsync($"window.__saveFileCb && window.__saveFileCb({arg})"); }
        catch (Exception e) { AppPaths.Log("Calling back page failed: " + e.Message); }
    }

    /// <summary>给前端弹原生「选择文件夹」对话框（导出 MOD 包时选 FMM 的 Mods 目录）。
    /// 结果通过 ExecuteScriptAsync 回调页面里的 window.__pickFolderCb(dir|null)。
    /// 这里跑在 WebMessageReceived 里，本来就在 UI 线程，直接 ShowDialog 即可。</summary>
    private void PickModsFolder()
    {
        string? dir = null;
        try
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "选择导出文件夹（MOD 包 <MOD名>.zip 保存到这个目录）",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true,
            };
            var cur = _host.Settings.ModsDir;
            if (!string.IsNullOrWhiteSpace(cur) && Directory.Exists(cur)) dlg.SelectedPath = cur!;
            if (dlg.ShowDialog(this) == DialogResult.OK) dir = dlg.SelectedPath;
        }
        catch (Exception e) { AppPaths.Log("Picking Mods folder failed: " + e.Message); }

        AppPaths.Log("Mods folder picked: " + (dir ?? "(cancelled)"));
        var arg = dir == null ? "null" : System.Text.Json.JsonSerializer.Serialize(dir);
        try { _web.CoreWebView2?.ExecuteScriptAsync($"window.__pickFolderCb && window.__pickFolderCb({arg})"); }
        catch (Exception e) { AppPaths.Log("Calling back page failed: " + e.Message); }
    }

    private void PickGameDir()
    {
        // 按钮被双击 / 连点会连发两条消息，挡掉重复弹窗
        if (_picking || (DateTime.Now - _lastPick).TotalMilliseconds < 800) return;
        _picking = true;
        _lastPick = DateTime.Now;
        try { PickGameDirCore(); }
        finally { _picking = false; }
    }

    private void PickGameDirCore()
    {
        using var dlg = new OpenFileDialog { Title = "选择 DD2.exe（Dragon's Dogma 2 可执行文件）", Filter = "DD2 程序|DD2.exe|可执行文件|*.exe", CheckFileExists = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        // 选的是 DD2.exe，取它所在目录作为游戏根目录
        var dir = Path.GetDirectoryName(dlg.FileName);
        AppPaths.Log("User selected " + dlg.FileName);
        if (string.IsNullOrWhiteSpace(dir)) return;

        // 校验目录里真有游戏 pak，避免选到别的 exe
        if (!File.Exists(Path.Combine(dir, "re_chunk_000.pak")))
        {
            var errJson = System.Text.Json.JsonSerializer.Serialize(new { type = "gameErr", detail = "re_chunk_000.pak", dir });
            _web.CoreWebView2?.PostWebMessageAsJson(errJson);
            return;
        }

        _host.Settings.GameDir = dir;
        _host.Settings.Save();
        _ = _host.RequestLoad(dir);
        // 不依赖页面里的消息回调：直接让 WebView 重新加载一次，状态/引导页一定刷新
        try
        {
            _web.CoreWebView2?.Navigate(_host.Url + "?pick=" + DateTime.Now.Ticks);
        }
        catch (Exception e) { AppPaths.Log("Reloading page after picking folder failed: " + e.Message); }
    }
}
