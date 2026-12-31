using System.Text.Json;
using DD2OutfitEditor.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DD2OutfitEditor.Web;

/// <summary>ApiServer 的状态类端点：全局状态、应用信息、pak 概况、数据快照、编辑结果、视图偏好、保存间隔、语言。</summary>
public sealed partial class ApiServer
{
    /// <summary>
    /// 注册状态类端点（顺序 = 原文件里的出现顺序）。
    /// 生产/桌面模式只注册 UI 真用的（appinfo、update、prefs）；其余都是诊断/自动化用的，只在 --headless 下存在
    /// （2026-12-20 安全审查：未用端点只是攻击面，dev 脚本一律跑 --headless 不受影响）。
    /// </summary>
    private void RegisterStatus(WebApplication app)
    {
        if (_headless)
        {
            app.MapGet("/api/status", () => Json(new
            {
                gameDir = _host.Settings.GameDir,
                paks = _host.Files.PakPaths.Select(Path.GetFileName).ToArray(),
                files = _host.Files.FileCount,
                loose = _host.Files.LooseCount,
                meshes = _host.Files.MeshNames.Count(),
                mdfs = _host.Files.MdfNames.Count(),
                state = _host.LoadState,
                error = _host.Files.Error,
                lang = _host.Settings.Lang,
                mods = _host.Settings.LoadMods,
                probeRef = AppHost.ProbeState(_host.Settings.GameDir).refDir,
                probeLua = AppHost.ProbeState(_host.Settings.GameDir).lua,
                probeJson = AppHost.ProbeState(_host.Settings.GameDir).json,
                probeComplete = AppHost.ProbeDataComplete(_host.Settings.GameDir),
                /* 游戏里已装的 MME JSON —— 有的话探针数据就已经是改后的值 */
                mmeMods = MmeDb.Scan(_host.Settings.GameDir).Select(m => new { m.style, m.gender, m.category, m.relPath }).ToArray(),
                version = typeof(ApiServer).Assembly.GetName().Version?.ToString(),
            }));
        }

        // 设置弹窗用：当前版本、许可文件是否存在（游戏版本行已取消，不再读 DD2.exe）
        app.MapGet("/api/appinfo", () =>
        {
            var ver = typeof(AppHost).Assembly.GetName().Version;
            return Json(new
            {
                version = ver == null ? "" : $"{ver.Major}.{ver.Minor}.{ver.Build}",
                license = File.Exists(Path.Combine(AppPaths.BaseDir, "LICENSE")),
                thirdParty = File.Exists(Path.Combine(AppPaths.BaseDir, "THIRD-PARTY-NOTICES.md")),
            });
        });

        // 设置弹窗「云端版本」行：服务端代查 GitHub Releases 最新 tag（WebView 被导航锁挡住外网）。
        // 单次 10s 超时、失败重试 4 次（共 ≤5 次），全失败 ok=false → 界面显示「超时」；逻辑在 Core/Update/ReleaseChecker。
        app.MapGet("/api/update", async () =>
        {
            var ver = typeof(AppHost).Assembly.GetName().Version;
            var current = ver == null ? "" : $"{ver.Major}.{ver.Minor}.{ver.Build}";
            var info = await ReleaseChecker.CheckAsync(current);
            return Json(new { ok = info.Ok, latest = info.Latest, hasUpdate = info.HasUpdate });
        });

        // 设置弹窗「查看」按钮：只认这两个固定文档（不接收任意路径）
        app.MapGet("/api/doc", (string name) =>
        {
            var file = name switch
            {
                "license" => "LICENSE",
                "thirdparty" => "THIRD-PARTY-NOTICES.md",
                _ => null,
            };
            if (file == null) return Err("bad_doc");
            var path = Path.Combine(AppPaths.BaseDir, file);
            if (!File.Exists(path)) return Err("doc_missing", file);
            try { return Json(new { ok = true, name, text = File.ReadAllText(path) }); }
            catch (Exception e) { return Err("doc_read_failed", file, e.Message); }
        });

        // 3D/视图偏好：页面在改动后防抖 800ms 或关闭前 POST 一次，C# 只落盘
        // （只合并 JS 管的 Light，见 ViewerPrefs.MergeFrom）
        app.MapGet("/api/prefs", () =>
        {
            var p = ViewerPrefs.Load();
            return Results.Json(p);
        });

        app.MapPost("/api/prefs", async (HttpRequest req) =>
        {
            try
            {
                var body = await JsonSerializer.DeserializeAsync<ViewerPrefs>(req.Body);
                if (body == null) return Err("bad_prefs");
                ViewerPrefs.Update(cur => cur.MergeFrom(body));
                return Json(new { ok = true });
            }
            catch (Exception e) { return Err("prefs_save_failed", null, e.Message); }
        });

        if (_headless)
        {
            app.MapPost("/api/lang", async (HttpRequest req) =>
            {
                var body = await JsonSerializer.DeserializeAsync<LangRequest>(req.Body);
                var localizer = app.Services.GetRequiredService<Localizer>();
                if (!string.IsNullOrWhiteSpace(body?.lang)) localizer.SetLanguage(body.lang);
                return Json(new { ok = true, lang = localizer.CurrentLanguage });
            });

            app.MapGet("/api/data", () => _host.Styles == null
                ? Err("data_not_ready")
                : Json(_host.Styles));

            // 编辑结果落盘：data/edits.json（关掉程序再打开能接着改）
            app.MapGet("/api/edits", (EditStore edits) =>
            {
                try
                {
                    var raw = edits.ReadRaw();
                    return Results.Text(raw ?? "{\"styles\":{}}", "application/json; charset=utf-8");
                }
                catch (Exception e) { return Err("edits_read_failed", null, e.Message); }
            });

            // 新 UI 不再走 POST；写盘统一由 WorkspaceState 自动保存
            app.MapPost("/api/edits", () => Json(new { error = "edits_api_retired" }));

            app.MapGet("/api/pakinfo", () =>
                Json(_host.Files.PakStats().Select(x => new { pak = x.pak, entries = x.entries, named = x.named }).ToArray()));
        }
    }
}
