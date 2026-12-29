using System.Collections.Concurrent;
using System.Diagnostics;

namespace DD2OutfitEditor.Core;

public sealed record DepsInfo(int Clsp, int Chain, bool HasClsp, bool HasChain);
public sealed record MaterialCandidate(string Mdf2, int Hit, int Total);

/// <summary>
/// Blazor 侧查网格伴随信息的直连 Core 门面（gid 列表 / 每组条数 / 依赖文件 / 材质候选 / 打开 MME 目录）。
/// **不再走本机 HTTP 回环**：以前用 HttpClient 打自己的 /api/mesh（整张网格序列化 MB 级 JSON 再流式解析只为几个 int），
/// 现在直接读 <see cref="AppHost.Files"/> + <see cref="MeshReader"/> / <see cref="CompanionReader"/> / <see cref="MeshMaterials.Resolve"/>；
/// 只读，按网格名缓存，失败不写缓存（下次重试）。
/// 浏览器 3D 岛仍走 /api/* 那套 HTTP 网关，与这里互不影响。
/// </summary>
public sealed class MeshLookup : IDisposable
{
    private readonly AppHost _host;
    private readonly ConcurrentDictionary<string, Lazy<Task<int[]?>>> _gids = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<(int Gid, int Count)>?>>> _groupInfo =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<DepsInfo?>>> _deps = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<MaterialsFetchResult>>> _materials =
        new(StringComparer.Ordinal);

    private readonly record struct MaterialsFetchResult(
        IReadOnlyList<MaterialCandidate> Candidates, bool IndexReady);

    public MeshLookup(AppHost host)
    {
        _host = host;
        _host.StylesChanged += Clear;
    }

    public void Clear()
    {
        _gids.Clear();
        _groupInfo.Clear();
        _deps.Clear();
        _materials.Clear();
    }

    /// <summary>
    /// 某个网格被改写后（文件修改页「应用」落盘）撤掉它的缓存：
    /// gid 列表与「每个 gid 几条网格条目」必须重读，否则回到编辑页仍显示改之前的组。
    /// </summary>
    public void Invalidate(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key)) return;
        _gids.TryRemove(key, out _);
        _groupInfo.TryRemove(key, out _);
    }

    public void Dispose()
    {
        _host.StylesChanged -= Clear;
    }

    public async Task<int[]> GidsAsync(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key)) return Array.Empty<int>();

        var lazy = _gids.GetOrAdd(key,
            name => new Lazy<Task<int[]?>>(() => Task.Run(() => FetchGids(name)), LazyThreadSafetyMode.ExecutionAndPublication));
        var result = await lazy.Value;
        if (result == null)
        {
            // 抓取失败不要把空数组记住，撤掉缓存让下次重试
            _gids.TryRemove(new KeyValuePair<string, Lazy<Task<int[]?>>>(key, lazy));
            return Array.Empty<int>();
        }
        return result;
    }

    /// <summary>目标网格的 gid 及每个 gid 的网格条目数，供批量替换的分组列表使用。</summary>
    public async Task<IReadOnlyList<(int Gid, int Count)>> GroupInfoAsync(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key)) return Array.Empty<(int Gid, int Count)>();

        var lazy = _groupInfo.GetOrAdd(key,
            name => new Lazy<Task<IReadOnlyList<(int Gid, int Count)>?>>(
                () => Task.Run(() => FetchGroupInfo(name)), LazyThreadSafetyMode.ExecutionAndPublication));
        var result = await lazy.Value;
        if (result == null)
        {
            _groupInfo.TryRemove(new KeyValuePair<string, Lazy<Task<IReadOnlyList<(int Gid, int Count)>?>>>(key, lazy));
            return Array.Empty<(int Gid, int Count)>();
        }
        return result;
    }

    public async Task<DepsInfo> DepsAsync(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key)) return new DepsInfo(0, 0, false, false);

        var lazy = _deps.GetOrAdd(key,
            name => new Lazy<Task<DepsInfo?>>(() => Task.Run(() => FetchDeps(name)), LazyThreadSafetyMode.ExecutionAndPublication));
        var result = await lazy.Value;
        if (result == null)
        {
            // 读失败不要把 0 记住，撤掉缓存让下次重试
            _deps.TryRemove(key, out _);
            return new DepsInfo(0, 0, false, false);
        }
        return result;
    }

    public async Task<IReadOnlyList<MaterialCandidate>> MaterialsAsync(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key)) return Array.Empty<MaterialCandidate>();

        var lazy = _materials.GetOrAdd(key,
            name => new Lazy<Task<MaterialsFetchResult>>(
                () => Task.Run(() => FetchMaterials(name)), LazyThreadSafetyMode.ExecutionAndPublication));
        var result = await lazy.Value;
        if (!result.IndexReady || result.Candidates.Count == 0)
        {
            // 索引没就绪 / 空候选不记住，之后重试
            _materials.TryRemove(
                new KeyValuePair<string, Lazy<Task<MaterialsFetchResult>>>(key, lazy));
        }
        return result.Candidates;
    }

    /// <summary>打开 MeshModEnabler/database 目录（等价原 /api/open?what=mmemods，直接在本进程做）。</summary>
    public Task<bool> OpenMmeDirAsync()
    {
        var dir = MmeDb.DirOf(_host.Settings.GameDir);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return Task.FromResult(false);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            return Task.FromResult(true);
        }
        catch (Exception e)
        {
            AppPaths.Log("Opening MME folder failed: " + e.Message);
            return Task.FromResult(false);
        }
    }

    private int[]? FetchGids(string mesh)
    {
        try
        {
            var bytes = _host.Files.Read(mesh, "mesh");
            if (bytes == null) return null;
            var path = _host.Files.PathOf(mesh, "mesh") ?? mesh;
            return MeshReader.GroupIds(bytes, path);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh groups {mesh} failed: {e.Message}");
            return null;
        }
    }

    private IReadOnlyList<(int Gid, int Count)>? FetchGroupInfo(string mesh)
    {
        try
        {
            var bytes = _host.Files.Read(mesh, "mesh");
            if (bytes == null) return null;
            var path = _host.Files.PathOf(mesh, "mesh") ?? mesh;
            return MeshReader.GroupCounts(bytes, path);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh group detail {mesh} failed: {e.Message}");
            return null;
        }
    }

    private DepsInfo? FetchDeps(string mesh)
    {
        try
        {
            var deps = CompanionReader.Read(_host.Files, mesh);
            var hasClsp = deps.clsp != null;
            var hasChain = deps.chain != null;
            return new DepsInfo(hasClsp ? deps.clsp!.presets : 0, hasChain ? deps.chain!.groups : 0, hasClsp, hasChain);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh companion files {mesh} failed: {e.Message}");
            return null;
        }
    }

    private MaterialsFetchResult FetchMaterials(string mesh)
    {
        try
        {
            var info = MeshMaterials.Resolve(_host, mesh);
            if (info == null) return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), false);
            var candidates = info.Candidates
                .Select(x => new MaterialCandidate(x.Mdf2, x.Hit, x.Total))
                .ToArray();
            return new MaterialsFetchResult(candidates, _host.Materials.Ready);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh material candidates {mesh} failed: {e.Message}");
            return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), false);
        }
    }
}
