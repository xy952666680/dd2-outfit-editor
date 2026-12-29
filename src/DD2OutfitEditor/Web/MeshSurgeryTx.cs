using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>网格手术事务的输入：绑定网格、部位 / 主副、原组 gid、手术结果（纯字节，不含任何状态改动）。</summary>
public sealed record MeshSurgeryTxRequest(
    string Mesh,
    string Part,
    bool? Sub,
    IReadOnlyCollection<int> ExistingGids,
    MeshSurgeryResult Surgery);

/// <summary>
/// 网格手术落盘事务（新建独立模块）：把「预检 → 写网格 / 清单 / 登记 → 掩码补位并保存 → 清理缓存」收成一处。
/// <para>
/// 任一步失败都把前面写过的恢复回去：
/// 掩码 `SaveNow` 失败 → 撤内存掩码 + 回滚网格写入（旧 mesh / asset.json / 登记行原样，新替换件整目录删除）；
/// 写网格抛异常同样回滚；只有全部成功才 ForgetMesh 清草稿 / 步历史 / 缓存。
/// </para>
/// </summary>
public static class MeshSurgeryTx
{
    public static string? Run(AppHost host, NewAssetState assets, WorkspaceState workspace,
        MeshSurgeryTxRequest request, Action<string> forgetMesh)
    {
        var mesh = request.Mesh;
        var surgery = request.Surgery;
        if (surgery.Error != null || surgery.Bytes == null)
        {
            AppPaths.Log($"file-edit apply failed {mesh}: {surgery.Error} [{string.Join("; ", surgery.Notes.Take(4))}]");
            return surgery.Error ?? "mesh_surgery_failed";
        }

        // 阶段 1：只读预检（名字 / 条目路径可写），不碰任何文件
        var preflight = assets.ValidateMeshWrite(mesh);
        if (preflight != null)
        {
            AppPaths.Log($"file-edit apply preflight failed {mesh}: {preflight}");
            return preflight;
        }

        // 新建的 gid 要自动把位补进这一部位（主件槽 4 / 子件槽 5）的掩码，否则游戏里新组默认不显示
        var before = new HashSet<int>(request.ExistingGids);
        var created = surgery.Gids.Where(g => !before.Contains(g)).ToArray();

        // 阶段 2：拍回滚点 → 写 mesh / asset.json / 登记行（已是原子写）
        var backup = assets.CaptureMeshWriteBackup(mesh);
        if (backup == null)
        {
            AppPaths.Log($"file-edit apply backup failed {mesh}: target unresolved");
            return "mesh_not_found";
        }

        WorkspaceState.MaskEditOutcome? maskEdit = null;
        try
        {
            var writeError = assets.WriteMesh(mesh, surgery.Bytes, surgery.Gids.ToArray());
            if (writeError != null)
            {
                assets.RollbackMeshWrite(backup);
                AppPaths.Log($"file-edit write failed {mesh}: {writeError} (rolled back)");
                return writeError;
            }

            // 阶段 3：掩码补位 + SaveNow；落盘失败 → 撤内存掩码 + 回滚网格写入，保留草稿
            if (created.Length > 0 && request.Sub.HasValue && !string.IsNullOrEmpty(request.Part))
            {
                maskEdit = workspace.ApplyPartMaskBitsAndSave(request.Part, request.Sub.Value, created, on: true);
                if (maskEdit.Changed == true && !maskEdit.Saved)
                {
                    maskEdit.Revert?.Invoke();
                    assets.RollbackMeshWrite(backup);
                    AppPaths.Log($"file-edit apply mask save failed {mesh}: {workspace.SaveError} (rolled back)");
                    return "save_failed";
                }
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"mesh surgery tx failed {mesh}: {e.GetType().Name}: {e.Message}");
            try { maskEdit?.Revert?.Invoke(); }
            catch (Exception re) { AppPaths.Log($"mesh surgery tx mask rollback failed {mesh}: {re.Message}"); }
            try { assets.RollbackMeshWrite(backup); }
            catch (Exception re) { AppPaths.Log($"mesh surgery tx write rollback failed {mesh}: {re.Message}"); }
            return "io_error";
        }

        // 阶段 4：全部成功才清缓存 / 草稿 / 步历史并让 3D 重取几何
        forgetMesh(mesh);
        AppPaths.Log($"file-edit apply ok {mesh}: gids={string.Join(",", surgery.Gids)} new={string.Join(",", created)} notes={string.Join("; ", surgery.Notes)}");
        return null;
    }
}
