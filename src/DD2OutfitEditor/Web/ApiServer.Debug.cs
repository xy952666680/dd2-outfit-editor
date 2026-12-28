using DD2OutfitEditor.Core;
using Microsoft.AspNetCore.Builder;

namespace DD2OutfitEditor.Web;

/// <summary>ApiServer 的调试端点：只在 --headless 下注册（生产启动不注册），避免变成公共接口。</summary>
public sealed partial class ApiServer
{
    /// <summary>注册调试端点（条件注册照旧：只有 --headless 才有路由）。</summary>
    private void RegisterDebug(WebApplication app)
    {
        // 3.4 骨架闸门：固定装配夹具（只读）。只在 --headless 下存在，避免变成公共接口。
        if (_headless)
        {
            app.MapGet("/api/debug/fixture", (string? @case, WorkspaceState workspace, SceneAssembler assembler) =>
                Json(Fixtures.Build(@case, workspace, assembler)));
            // 状态检查器：当前上下文快照（ActiveEdit / Center / 假人开没开 / 活动行 / 绑定网格）
            app.MapGet("/api/debug/context", (EditorContext context) => Json(context.Snapshot));
        }
    }
}