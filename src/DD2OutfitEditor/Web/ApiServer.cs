using System.IO.Compression;
using System.Text.Json;
using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web.Components;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DD2OutfitEditor.Web;

/// <summary>本地 HTTP 服务：给 WebView2 里的前端供数据。</summary>
/// <remarks>端点按域拆在 partial 文件里：Status / Game / Assets / Debug。本文件只留字段、构造、DI 注册、启动流程与工具方法。</remarks>
public sealed partial class ApiServer
{
    private readonly AppHost _host;
    private readonly bool _headless;   // --headless：只额外注册调试路由（夹具），生产启动不注册
    private WebApplication? _app;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = null,   // 保持字段名原样（前端按 gid/mat/v/i 读）
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public ApiServer(AppHost host, bool headless = false)
    {
        _host = host;
        _headless = headless;
    }

    public async Task<string> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true;
            o.Providers.Add<GzipCompressionProvider>();
            o.MimeTypes = ["application/json", "text/html", "application/javascript", "text/css", "text/plain"];
        });
        builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();
        builder.Services.AddSingleton(_host);
        builder.Services.AddSingleton<Localizer>(sp => sp.GetRequiredService<AppHost>().Loc);
        builder.Services.AddSingleton<StyleFeed>();
        builder.Services.AddSingleton<ListState>();
        builder.Services.AddSingleton<MeshListState>();
        builder.Services.AddSingleton<NpcListState>();
        builder.Services.AddSingleton<BodyShapeState>(sp => new BodyShapeState(sp.GetRequiredService<AppState>()));
        builder.Services.AddSingleton<FavoritesStore>();
        builder.Services.AddSingleton<BodyPresetStore>();
        builder.Services.AddSingleton<EditStore>();
        builder.Services.AddSingleton<WorkspaceState>();
        builder.Services.AddSingleton<AppState>(sp => new AppState(
            sp.GetRequiredService<WorkspaceState>(),
            sp.GetRequiredService<AppHost>(),
            sp.GetRequiredService<NpcEditStore>(),
            sp.GetRequiredService<NewAssetState>(),
            sp.GetRequiredService<SceneAssembler>(),
            sp.GetRequiredService<MeshLookup>(),
            sp.GetRequiredService<Localizer>(),
            sp.GetRequiredService<BodyPresetStore>()));
        builder.Services.AddSingleton<LeftListState>();
        builder.Services.AddSingleton<MeshLookup>();
        builder.Services.AddSingleton<StyleComponents>();
        builder.Services.AddSingleton<MotCatalog>();
        builder.Services.AddSingleton<SceneAssembler>()
            .AddSingleton<MannequinState>();
        builder.Services.AddSingleton<EditorContext>();
        builder.Services.AddSingleton<BatchSession>();
        builder.Services.AddSingleton<NewAssetState>();
        builder.Services.AddSingleton<FileEditState>();
        builder.Services.AddSingleton<NpcEditStore>();
        builder.Services.AddSingleton<NpcPresetState>();
        builder.Services.AddSingleton<StatusHint>();
        builder.Services.AddSingleton<UpdateState>();
        builder.Services.AddSingleton<CharacterPanelModeState>();

        var app = builder.Build();


        // 本机接口不缓存：/api 的 JSON/网格体积大，缓存进 WebView2 会持续膨胀（实测把 Default/Cache 撑到 356MB）

        app.Use(async (ctx, next) =>

        {

            if (ctx.Request.Path.StartsWithSegments("/api"))

            {

                ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";

                ctx.Response.Headers.Pragma = "no-cache";

            }

            await next();

        });
        app.UseResponseCompression();

        // WebView2 会缓存静态资源：UI 更新后老页面会一直跑旧 JS，这里统一禁掉缓存
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (path == "/" || path.EndsWith(".js") || path.EndsWith(".css") || path.EndsWith(".json") || path.EndsWith(".html"))
                ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            await next();
        });

        app.UseAntiforgery();

        // 同源门槛（安全审查 2026-12-20）：只绑 127.0.0.1 + 随机端口不等于「只有本机的我们」——
        // 本机任意网页/DNS rebinding 也能发请求（随机端口可扫、POST 无预检）。这里拦三个头：
        //   Host 必须是 127.0.0.1/localhost（防 DNS rebinding）；
        //   Origin 有就必须 == http://<Host>（跨源 fetch/POST 一定带）；
        //   Sec-Fetch-Site 有就只能是 same-origin / none（浏览器带的请求来源标记）。
        // 无头的 curl/探针脚本不带 Origin/Sec-Fetch-Site，照常可用。
        app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            var hostName = req.Host.Host;
            if (!string.Equals(hostName, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(hostName, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsync("bad host");
                return;
            }
            if (req.Headers.TryGetValue("Origin", out var origin) && origin.Count > 0
                && !string.Equals(origin.ToString(), "http://" + req.Host.Value, StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsync("bad origin");
                return;
            }
            if (req.Headers.TryGetValue("Sec-Fetch-Site", out var sfs) && sfs.Count > 0)
            {
                var v = sfs.ToString();
                if (!string.Equals(v, "same-origin", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(v, "none", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Response.StatusCode = 403;
                    await ctx.Response.WriteAsync("cross-site");
                    return;
                }
            }
            await next();
        });

        // 导入的新资产：数据就绪后登记进候选目录 + 文件索引（/api/mesh 要能读到这些网格）。
        // 只靠组件 OnInit 调不行 —— 没有页面连上来（headless / 首屏之前）就等于没登记。
        var assets = app.Services.GetRequiredService<NewAssetState>();
        _host.StylesChanged += assets.RegisterImported;
        if (_host.Phase == AppHost.LoadPhase.Ready) assets.RegisterImported();
        // 新导入/删除网格后让批量面板的源/目标栏跟着刷新（导入的网格没有任何样式引用，
        // 不刷新就永远不出现在批量里）
        assets.Changed += app.Services.GetRequiredService<BatchSession>().RefreshImports;

        // 端点注册：按域拆在 partial 文件里。调用顺序 = 各组首个端点在本文件里的原始位置；
        // 组内相对顺序未动，catch-all /{**path} 仍是最后一句（它盖住静态文件回落）。
        RegisterStatus(app);
        RegisterGame(app);
        RegisterAssets(app);
        RegisterDebug(app);

        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode();

        // 旧前端（wwwroot/index.html）与 app.css 都已删除；静态资源只剩 three.min.js / js/island/*
        app.MapGet("/{**path}", (string? path) => ServeFile(path ?? "index.html"));

        await app.StartAsync();
        _app = app;
        var url = app.Urls.First();
        AppPaths.Log("Server started: " + url);
        return url;
    }

    public Task StopAsync() => _app?.StopAsync() ?? Task.CompletedTask;

    /// <summary>DI 里的界面状态机单例（壳的关闭检查读 <c>DraftTotal</c> 用）；服务还没起来时 null。</summary>
    public AppState? AppState => _app?.Services.GetService(typeof(AppState)) as AppState;

    private static IResult Json(object o) =>
        Results.Text(JsonSerializer.Serialize(o, JsonOpts), "application/json; charset=utf-8");

    /// <summary>错误一律用 code，前端按语言包翻译。</summary>
    private static IResult Err(string code, string? name = null, string? detail = null) =>
        Json(new { error = code, name, detail });

    /// <summary>把 foo.motlist / path/foo.mot.1057 归一成 GameFiles 的 key（foo）。</summary>
    private static string MotKey(string name)
    {
        var p = name.Replace('\\', '/');
        var slash = p.LastIndexOf('/');
        if (slash >= 0) p = p[(slash + 1)..];
        var dot = p.IndexOf('.');
        return dot > 0 ? p[..dot] : p;
    }

    private static IResult ServeFile(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "index.html";
        var rel = name.Replace('\\', '/').TrimStart('/');

        // 语言包走 exe 外的 Language/ 目录（用户可自己改文案）
        if (rel.StartsWith("Language/", StringComparison.OrdinalIgnoreCase))
        {
            var file = Path.GetFileName(rel);
            var p = Path.Combine(AppPaths.LangDir, file);
            if (string.IsNullOrEmpty(file) || !File.Exists(p)) return Results.NotFound("404 " + rel);
            return Results.Text(File.ReadAllText(p), "application/json; charset=utf-8");
        }

        // 其余全部来自内嵌资源（编译进 exe）
        var bytes = WebAssets.Read(rel);
        if (bytes == null) return Results.NotFound("404 " + rel);
        var ext = Path.GetExtension(rel).ToLowerInvariant();
        var mime = ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".svg" => "image/svg+xml",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            ".ttf" => "font/ttf",
            _ => "application/octet-stream",
        };
        return Results.Bytes(bytes, mime);
    }

    private sealed record GameDirRequest(string? dir);
    private sealed record LangRequest(string? lang);
    private sealed record ModsRequest(bool? on);
    private sealed record ModsDirRequest(string? dir);
}