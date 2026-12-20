using System.Text.Json;
using DD2OutfitEditor.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DD2OutfitEditor.Web;

/// <summary>ApiServer 的游戏侧端点：切游戏目录、Mods 目录、Mod 开关、打开文件夹、重建数据库、清缓存。</summary>
public sealed partial class ApiServer
{
    /// <summary>
    /// 注册游戏侧端点（顺序 = 原文件里的出现顺序）。
    /// 生产/桌面模式只注册 UI 真用的 /api/open；其余只在 --headless 下存在（2026-12-20 安全审查）。
    /// </summary>
    private void RegisterGame(WebApplication app)
    {
        // 打包 / 另存为两条 HTTP 路由已删（2026-12-20 安全审查）：前端从来不走它们
        // （导出走 ExportService 直调，保存走 WebView 原生对话框 postMessage），
        // 留着等于开「任意路径写文件 / 任意 zip 条目」的后门。别再按旧文档把它们加回来。

        app.MapGet("/api/open", (string what) =>
        {
            var dir = what switch
            {
                "mods" => _host.Settings.ModsDir,
                "mmemods" => MmeDb.DirOf(_host.Settings.GameDir),
                "paths" => AppPaths.PathListDir,
                _ => _host.Settings.GameDir,
            };
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return Err("dir_not_found");
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
            catch (Exception e) { return Err("open_failed", dir, e.Message); }
            return Json(new { ok = true, dir });
        });

        if (_headless)
        {
            app.MapPost("/api/game", async (HttpRequest req) =>
            {
                var body = await JsonSerializer.DeserializeAsync<GameDirRequest>(req.Body);
                var dir = body?.dir;
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    return Json(new { ok = false, error = "dir_not_found", dir });
                // 必须在写 settings / 触发载入之前确认这是游戏根目录（有基础 pak）
                if (!File.Exists(Path.Combine(dir, "re_chunk_000.pak")))
                    return Json(new { ok = false, error = "not_game_dir" });
                _host.Settings.GameDir = dir;
                _host.Settings.Save();
                AppHost.FreezeProbe(dir, AppPaths.Log);   // 点「重新检测」时就把探针收掉（数据已就位的话）
                _ = _host.RequestLoad(dir);
                return Json(new { ok = true, dir });
            });

            // 重建数据库：清缓存 + 删旧数据 + 重装探针（下次进游戏跑一次就有了）
            app.MapPost("/api/rebuild-db", async (HttpRequest req) =>
            {
                try
                {
                    var result = await _host.RebuildDatabaseAsync();
                    if (result.status == "mme_present")
                    {
                        var mods = MmeDb.Scan(_host.Settings.GameDir);
                        return Json(new
                        {
                            ok = false,
                            reason = "mme_present",
                            count = result.count,
                            dir = result.dir,
                            items = mods.Select(m => new { m.style, m.gender, m.relPath }).ToArray(),
                        });
                    }
                    var ok = result.status == "needRun";
                    return Json(new { ok, needRun = ok });
                }
                catch (Exception e)
                {
                    AppPaths.Log("Rebuild failed: " + e);
                    return Err("rebuild_failed", null, e.Message);
                }
            });

            app.MapPost("/api/modsdir", async (HttpRequest req) =>
            {
                var body = await JsonSerializer.DeserializeAsync<ModsDirRequest>(req.Body);
                if (string.IsNullOrWhiteSpace(body?.dir) || !Directory.Exists(body.dir))
                    return Json(new { ok = false, error = "dir_not_found" });
                _host.Settings.ModsDir = body.dir;
                _host.Settings.Save();
                return Json(new { ok = true, dir = body.dir });
            });

            app.MapPost("/api/mods", async (HttpRequest req) =>
            {
                var body = await JsonSerializer.DeserializeAsync<ModsRequest>(req.Body);
                if (body?.on != null)
                {
                    _host.Settings.LoadMods = body.on.Value;
                    _host.Settings.Save();
                    var dir = _host.Settings.GameDir;
                    if (!string.IsNullOrWhiteSpace(dir)) _ = _host.RequestLoad(dir!);
                }
                return Json(new { ok = true, mods = _host.Settings.LoadMods });
            });

            app.MapPost("/api/clear-cache", async () =>
            {
                try
                {
                    // 与 LoadGame 的索引构建共用 _loadGate 串行化，重建完成后再返回
                    await _host.ClearMaterialsAsync();
                    return Results.Json(new { ok = true });
                }
                catch (Exception e) { return Results.Json(new { ok = false, error = e.Message }); }
            });
        }
    }
}
