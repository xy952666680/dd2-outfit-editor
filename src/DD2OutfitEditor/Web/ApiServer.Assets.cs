using System.Text.Json;
using DD2OutfitEditor.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DD2OutfitEditor.Web;

/// <summary>ApiServer 的资产端点：贴图、原始字节、路径探测、网格/材质/骨骼/动画等只读查询（前端 3D 岛的数据来源）。</summary>
public sealed partial class ApiServer
{
    /// <summary>
    /// 注册资产类端点（顺序 = 原文件里的出现顺序）。
    /// 3D 岛真用的（tex / meshes / materials / mesh / mot / chain / mdf）永远注册；
    /// 诊断/自动化用的（deps / where / raw / probe / mdfs / entries / mdfdump）只在 --headless 下存在（2026-12-20 安全审查）。
    /// </summary>
    private void RegisterAssets(WebApplication app)
    {
        if (_headless)
        {
            // 伴随文件内部结构（clsp 碰撞体 / gpuc 网格哈希 / chain 骨骼链）
            app.MapGet("/api/deps", (string mesh) =>
            {
                if (string.IsNullOrWhiteSpace(mesh)) return Err("name_required");
                try { return Json(CompanionReader.Read(_host.Files, mesh)); }
                catch (Exception e) { return Err("deps_failed", mesh, e.Message); }
            });

            // 文件归属：这个网格/材质最终来自哪个 pak（mod 覆盖验证用）
            app.MapGet("/api/where", (string name) => Json(new
            {
                name,
                mesh = _host.Files.SourceOf(name, "mesh"),
                mdf2 = _host.Files.SourceOf(name, "mdf2"),
                tex = _host.Files.SourceOf(name, "tex"),
                clsp = _host.Files.SourceOf(name, "clsp"),
                gpuc = _host.Files.SourceOf(name, "gpuc"),
            }));
        }

        // 贴图：.tex -> DDS（原始块压缩，交给 WebGL 的 s3tc/rgtc/bptc）
        app.MapGet("/api/tex", (string name, bool? info, int? mips, string? path,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "as")] string? asFormat,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "channel")] string? channel2) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Err("name_required");
            var texName = TexReader.NameOf(name);

            // 清单没收录的贴图（旧清单 / DLC / 大小写不一致）：拿 mdf2 里的原始路径直接去 pak 里探
            byte[]? probeBytes = null; string? probePath = null;
            if (_host.Files.Read(texName, "tex") == null && !string.IsNullOrWhiteSpace(path))
            {
                var hit = _host.Files.ProbePath(path);
                if (hit != null) { probeBytes = hit.Value.data; probePath = hit.Value.path; }
            }

            if (info == true)
            {
                if (probeBytes != null) return Json(new { name = texName, path = probePath, source = "probe", bytes = probeBytes.Length });
                var i = TexReader.Info(_host.Files, texName);
                return i == null ? Err("tex_not_found", texName) : Json(i);
            }

            string? err;
            // 「要像素」的用法（覆盖层 / 缝线）走 PNG：DDS 到前端是 CompressedTexture，画不进 canvas
            if (string.Equals(asFormat, "png", StringComparison.OrdinalIgnoreCase))
            {
                var channel = string.IsNullOrEmpty(channel2) ? 'c' : char.ToLowerInvariant(channel2[0]);
                var png = probeBytes != null
                    ? TexReader.ToPngRaw(probeBytes, probePath!, channel, out err)
                    : TexReader.ToPng(_host.Files, texName, channel, out err);
                if (png == null) return Err(err ?? "tex_failed", texName);
                return Results.Bytes(png, "image/png");
            }

            byte[]? dds;
            var mipCount = Math.Clamp(mips ?? 3, 1, 16);   // 上限 16：无上限时一个 mips=2^31 的查询就能拖死 DirectXTex
            if (probeBytes != null) dds = TexReader.ToDdsRaw(probeBytes, probePath!, mipCount, out err);
            else dds = TexReader.ToDds(_host.Files, texName, mipCount, out err);
            if (dds == null) return Err(err ?? "tex_failed", texName);
            return Results.Bytes(dds, "application/octet-stream");
        });

        if (_headless)
        {
            // 调试：按路径探测 pak 条目是否存在
            // 开发用：按 pak 里的完整路径读原始字节（base64）。只读、只在 --headless 下有意义。
            app.MapGet("/api/raw", (string path) =>
            {
                var bytes = _host.Files.ReadPath(path);
                return bytes == null
                    ? Results.Json(new { found = false, path })
                    : Results.Json(new { found = true, path, length = bytes.Length, base64 = Convert.ToBase64String(bytes) });
            });

            app.MapGet("/api/probe", (string path) =>
            {
                var hit = _host.Files.ProbePath(path);
                return Json(hit == null
                    ? new { found = false, path }
                    : new { found = true, path = hit.Value.path, bytes = hit.Value.data.Length });
            });
        }

        app.MapGet("/api/meshes", (string? part, string? gender, string? cat) =>
        {
            // 无参 = 旧行为（全量网格名，3D 岛依赖），一个字节都不改
            if (part == null && gender == null && cat == null)
                return Json(_host.Files.MeshNames.ToArray());
            return Json(_host.Meshes.Candidates(part, gender, cat).ToArray());
        });

        if (_headless)
        {
            app.MapGet("/api/mdfs", () => Json(_host.Files.MdfNames.ToArray()));

            // 调试：列 pak 里路径含 q 的条目
            app.MapGet("/api/entries", (string? q, int? limit) =>
                Json(_host.Files.PathsLike(q ?? "").Take(limit ?? 300).ToArray()));
        }

        // 网格 -> 它能用的材质名 -> 哪些 mdf2 覆盖这些材质名（唯一出口：MeshMaterials.Resolve）
        app.MapGet("/api/materials", (string mesh) =>
        {
            if (string.IsNullOrWhiteSpace(mesh)) return Err("name_required");
            try
            {
                var info = MeshMaterials.Resolve(_host, mesh);
                if (info == null) return Err("mesh_not_found", mesh);

                var mats = info.Materials;
                var rank = info.Candidates
                    .Select(x => new { mdf2 = x.Mdf2, hit = x.Hit, total = x.Total })
                    .ToArray();
                // 伴随文件：换网格后这些开关要跟着走，否则游戏会去找不存在的文件
                var companions = new Dictionary<string, bool>
                {
                    ["chain"] = _host.Files.Has(mesh, "chain"),
                    ["clsp"] = _host.Files.Has(mesh, "clsp"),
                    ["gpuc"] = _host.Files.Has(mesh, "gpuc"),
                };
                return Json(new { mesh, materials = mats, candidates = rank, indexReady = _host.Materials.Ready, companions });
            }
            catch (Exception e)
            {
                AppPaths.Log($"Reading mesh materials {mesh} failed: {e}");
                return Err("mesh_parse_failed", mesh, e.Message);
            }
        });

        app.MapGet("/api/mesh", async (string name, int? lod) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Err("name_required");
            var bytes = _host.Files.Read(name, "mesh");
            if (bytes == null) return Err("mesh_not_found", name);
            try
            {
                var data = MeshReader.Export(name, bytes, _host.Files.PathOf(name, "mesh")!, lod ?? 0);
                return Results.Text(JsonSerializer.Serialize(data, JsonOpts), "application/json; charset=utf-8");
            }
            catch (Exception e)
            {
                AppPaths.Log($"Parsing mesh {name} failed: {e}");
                return Json(new { error = e.Message });
            }
        });

        app.MapGet("/api/mot", (string name, int? motion) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Err("name_required");
            var key = MotKey(name);
            try
            {
                var motlist = _host.Files.Read(key, "motlist");
                if (motlist != null)
                {
                    var path = _host.Files.PathOf(key, "motlist")!;
                    object data = motion is int index
                        ? MotReader.ReadMotlistClip(key, motlist, path, index)
                        : MotReader.ReadMotlist(key, motlist, path);
                    return Results.Text(JsonSerializer.Serialize(data, JsonOpts), "application/json; charset=utf-8");
                }

                var mot = _host.Files.Read(key, "mot");
                if (mot != null)
                {
                    var path = _host.Files.PathOf(key, "mot")!;
                    var data = MotReader.ReadMot(key, mot, path);
                    return Results.Text(JsonSerializer.Serialize(data, JsonOpts), "application/json; charset=utf-8");
                }

                return Err("mot_not_found", key);
            }
            catch (Exception e)
            {
                AppPaths.Log($"Reading mot {key} failed: {e}");
                return Json(new { error = "mot_parse_failed", name = key, detail = e.Message });
            }
        });

        app.MapGet("/api/chain", (string name) =>
        {
            if (string.IsNullOrWhiteSpace(name)) return Err("name_required");
            var chain = _host.Files.Read(name, "chain");
            if (chain == null)
                return Json(new ChainJson(name, [], "chain_not_found"));
            try
            {
                var mesh = _host.Files.Read(name, "mesh");
                var bones = mesh == null
                    ? Array.Empty<string>()
                    : MeshReader.BoneNames(mesh, _host.Files.PathOf(name, "mesh")!);
                var data = ChainReader.Export(name, chain, _host.Files.PathOf(name, "chain")!, bones);
                return Results.Text(JsonSerializer.Serialize(data, JsonOpts), "application/json; charset=utf-8");
            }
            catch (Exception e)
            {
                AppPaths.Log($"Reading chain {name} failed: {e.Message}");
                return Json(new ChainJson(name, [], "chain_parse_failed"));
            }
        });

        if (_headless)
        {
            app.MapGet("/api/mdfdump", (string name) =>
            {
                var bytes = _host.Files.Read(name, "mdf2");
                if (bytes == null) return Err("mdf_not_found", name);
                try { return Json(MdfReader.DumpHeader(name, bytes, _host.Files.PathOf(name, "mdf2")!)); }
                catch (Exception e) { return Json(new { error = e.Message }); }
            });
        }

        app.MapGet("/api/mdf", (string name) =>
        {
            var bytes = _host.Files.Read(name, "mdf2");
            if (bytes == null) return Err("mdf_not_found", name);
            try { return Json(MdfReader.Export(name, bytes, _host.Files.PathOf(name, "mdf2")!)); }
            catch (Exception e) { return Json(new { error = e.Message }); }
        });
    }
}
