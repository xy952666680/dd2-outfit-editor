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
    /// 生产/桌面模式只注册 UI 真用的（appinfo、prefs）；其余都是诊断/自动化用的，只在 --headless 下存在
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
                probeNpcJson = AppHost.ProbeState(_host.Settings.GameDir).npcJson,
                /* 游戏里已装的 MME JSON —— 有的话探针数据就已经是改后的值 */
                mmeMods = MmeDb.Scan(_host.Settings.GameDir).Select(m => new { m.style, m.gender, m.category, m.relPath }).ToArray(),
                version = typeof(ApiServer).Assembly.GetName().Version?.ToString(),
            }));
        }

        // 设置弹窗/前端用：版本、游戏版本、保存间隔、许可文件是否存在
        app.MapGet("/api/appinfo", () =>
        {
            var ver = typeof(AppHost).Assembly.GetName().Version;
            string? gameVer = null;
            var exe = _host.Settings.GameDir is { Length: > 0 } g ? Path.Combine(g, "DD2.exe") : null;
            try { if (exe != null && File.Exists(exe)) gameVer = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion; }
            catch { /* 读不到就留空 */ }
            return Json(new
            {
                version = ver == null ? "" : $"{ver.Major}.{ver.Minor}.{ver.Build}",
                gameVersion = gameVer,
                saveInterval = _host.Settings.SaveInterval,
                pathsDir = AppPaths.PathListDir,
                license = File.Exists(Path.Combine(AppPaths.BaseDir, "LICENSE")),
                thirdParty = File.Exists(Path.Combine(AppPaths.BaseDir, "THIRD-PARTY-NOTICES.md")),
            });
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
        // （只合并 JS 管的 Light/Pin，Body/Pose 的唯一写者是 C#，见 ViewerPrefs.MergeFrom）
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
            app.MapPost("/api/save-interval", async (HttpRequest req) =>
            {
                var body = await JsonSerializer.DeserializeAsync<JsonElement>(req.Body);
                if (!body.TryGetProperty("minutes", out var m) || !m.TryGetInt32(out var minutes)) return Err("bad_interval");
                _host.Settings.SaveInterval = Math.Clamp(minutes, 0, 60);
                _host.Settings.Save();
                return Json(new { ok = true, saveInterval = _host.Settings.SaveInterval });
            });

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
