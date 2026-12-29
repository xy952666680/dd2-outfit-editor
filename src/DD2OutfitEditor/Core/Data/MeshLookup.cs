using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

public sealed record DepsInfo(int Clsp, int Chain, bool HasClsp, bool HasChain);
public sealed record MaterialCandidate(string Mdf2, int Hit, int Total);

/// <summary>通过本机 HTTP 面读取网格伴随信息；只读，并按网格名缓存。</summary>
public sealed class MeshLookup : IDisposable
{
    private static readonly Regex MeshBasePattern =
        new(@"(?:_(?:am|bd|bt|wb|lg|wl))?_?[fm]$", RegexOptions.Compiled);
    private static readonly Regex MeshGenderPattern = new(@"_([fm])$", RegexOptions.Compiled);

    private readonly AppHost _host;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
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
        _http.Dispose();
    }

    public async Task<int[]> GidsAsync(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key) || Endpoint("/api/mesh?name=" + Uri.EscapeDataString(key)) == null)
            return Array.Empty<int>();

        var lazy = _gids.GetOrAdd(key,
            name => new Lazy<Task<int[]?>>(() => FetchGidsAsync(name), LazyThreadSafetyMode.ExecutionAndPublication));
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
        if (string.IsNullOrEmpty(key) || Endpoint("/api/mesh?name=" + Uri.EscapeDataString(key)) == null)
            return Array.Empty<(int Gid, int Count)>();

        var lazy = _groupInfo.GetOrAdd(key,
            name => new Lazy<Task<IReadOnlyList<(int Gid, int Count)>?>>(
                () => FetchGroupInfoAsync(name), LazyThreadSafetyMode.ExecutionAndPublication));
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
        if (string.IsNullOrEmpty(key) || Endpoint("/api/deps?mesh=" + Uri.EscapeDataString(key)) == null)
            return new DepsInfo(0, 0, false, false);

        var lazy = _deps.GetOrAdd(key,
            name => new Lazy<Task<DepsInfo?>>(() => FetchDepsAsync(name), LazyThreadSafetyMode.ExecutionAndPublication));
        var result = await lazy.Value;
        if (result == null)
        {
            // 抓取失败（服务忙 / 网络抖动 / 刚载入还没就绪）不要把 0 记住，撤掉缓存让下次重试
            _deps.TryRemove(key, out _);
            return new DepsInfo(0, 0, false, false);
        }
        return result;
    }

    public async Task<IReadOnlyList<MaterialCandidate>> MaterialsAsync(string? mesh)
    {
        var key = mesh?.Trim();
        if (string.IsNullOrEmpty(key) || Endpoint("/api/materials?mesh=" + Uri.EscapeDataString(key)) == null)
            return Array.Empty<MaterialCandidate>();

        var lazy = _materials.GetOrAdd(key,
            name => new Lazy<Task<MaterialsFetchResult>>(
                () => FetchMaterialsAsync(name), LazyThreadSafetyMode.ExecutionAndPublication));
        var result = await lazy.Value;
        if (!result.IndexReady || result.Candidates.Count == 0)
        {
            // Do not keep empty or index-not-ready results; a later request should retry.
            _materials.TryRemove(
                new KeyValuePair<string, Lazy<Task<MaterialsFetchResult>>>(key, lazy));
        }
        return result.Candidates;
    }

    public async Task<bool> OpenMmeDirAsync()
    {
        var endpoint = Endpoint("/api/open?what=mmemods");
        if (endpoint == null) return false;

        try
        {
            using var response = await _http.GetAsync(endpoint);
            if (!response.IsSuccessStatusCode) return false;
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("ok", out var ok) &&
                   ok.ValueKind == JsonValueKind.True;
        }
        catch (Exception e)
        {
            AppPaths.Log("Opening MME folder failed: " + e.Message);
            return false;
        }
    }

    public static string? PickMaterial(string mesh, IReadOnlyList<MaterialCandidate> candidates)
    {
        if (string.IsNullOrWhiteSpace(mesh) || candidates == null || candidates.Count == 0) return null;

        var full = candidates.Where(c => c.Hit == c.Total).ToList();
        var pool = full.Count > 0 ? full : candidates;
        var baseName = MeshBasePattern.Replace(mesh, "");
        var gender = MeshGenderPattern.Match(mesh) is { Success: true } match ? match.Groups[1].Value : "";
        var other = gender == "f" ? "m" : "f";

        var best = pool
            .Select(candidate => (candidate, score: Score(candidate)))
            .OrderByDescending(item => item.score)
            .ThenBy(item => item.candidate.Mdf2, StringComparer.Ordinal)
            .FirstOrDefault();
        return best.candidate?.Mdf2;

        int Score(MaterialCandidate candidate)
        {
            var score = 0;
            if (candidate.Mdf2 == mesh) score += 100;
            if (candidate.Mdf2.StartsWith(baseName, StringComparison.Ordinal)) score += 20;
            if (gender.Length > 0 && candidate.Mdf2.EndsWith("_" + gender, StringComparison.Ordinal)) score += 10;
            if (gender.Length > 0 && candidate.Mdf2.EndsWith("_" + other, StringComparison.Ordinal)) score -= 2;
            return score;
        }
    }

    private Uri? Endpoint(string path) =>
        Uri.TryCreate(_host.Url, UriKind.Absolute, out var baseUri) ? new Uri(baseUri, path) : null;

    private async Task<int[]?> FetchGidsAsync(string mesh)
    {
        var endpoint = Endpoint("/api/mesh?name=" + Uri.EscapeDataString(mesh));
        if (endpoint == null) return null;

        try
        {
            using var response = await _http.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync();
            return await ReadGidsAsync(stream);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh groups {mesh} failed: {e.Message}");
            return null;
        }
    }

    private async Task<IReadOnlyList<(int Gid, int Count)>?> FetchGroupInfoAsync(string mesh)
    {
        var endpoint = Endpoint("/api/mesh?name=" + Uri.EscapeDataString(mesh));
        if (endpoint == null) return null;

        try
        {
            using var response = await _http.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("groups", out var groups) ||
                groups.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var counts = new Dictionary<int, int>();
            foreach (var group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object ||
                    !group.TryGetProperty("gid", out var gidElement) ||
                    gidElement.ValueKind != JsonValueKind.Number ||
                    !gidElement.TryGetInt32(out var gid))
                {
                    continue;
                }

                counts[gid] = counts.TryGetValue(gid, out var current) ? current + 1 : 1;
            }

            return counts
                .OrderBy(pair => pair.Key)
                .Select(pair => (pair.Key, pair.Value))
                .ToArray();
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh group detail {mesh} failed: {e.Message}");
            return null;
        }
    }

    private async Task<DepsInfo?> FetchDepsAsync(string mesh)
    {
        var endpoint = Endpoint("/api/deps?mesh=" + Uri.EscapeDataString(mesh));
        if (endpoint == null) return null;

        try
        {
            using var response = await _http.GetAsync(endpoint);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var hasClsp = root.TryGetProperty("clsp", out var clsp) && clsp.ValueKind == JsonValueKind.Object;
            var hasChain = root.TryGetProperty("chain", out var chain) && chain.ValueKind == JsonValueKind.Object;
            var clothCount = hasClsp ? ReadInt(clsp, "presets") : 0;
            var chainCount = hasChain ? ReadInt(chain, "groups") : 0;
            return new DepsInfo(clothCount, chainCount, hasClsp, hasChain);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh companion files {mesh} failed: {e.Message}");
            return null;
        }
    }

    private async Task<MaterialsFetchResult> FetchMaterialsAsync(string mesh)
    {
        var endpoint = Endpoint("/api/materials?mesh=" + Uri.EscapeDataString(mesh));
        if (endpoint == null) return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), false);

        try
        {
            using var response = await _http.GetAsync(endpoint);
            if (!response.IsSuccessStatusCode)
                return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), false);
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), false);

            var indexReady = root.TryGetProperty("indexReady", out var ready) &&
                             ready.ValueKind == JsonValueKind.True;
            if (!root.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array)
            {
                return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), indexReady);
            }

            var result = new List<MaterialCandidate>();
            foreach (var item in candidates.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("mdf2", out var mdf2) ||
                    mdf2.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = mdf2.GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                result.Add(new MaterialCandidate(name, ReadInt(item, "hit"), ReadInt(item, "total")));
            }
            return new MaterialsFetchResult(result, indexReady);
        }
        catch (Exception e)
        {
            AppPaths.Log($"Reading mesh material candidates {mesh} failed: {e.Message}");
            return new MaterialsFetchResult(Array.Empty<MaterialCandidate>(), false);
        }
    }

    private static int ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number)
            ? number
            : 0;

    /// <summary>同步版：从网格字节里读出 gid 列表（导入时算 PartsEnable 掩码用）。</summary>
    public static int[] ReadGids(byte[] meshBytes)
    {
        using var stream = new MemoryStream(meshBytes);
        return ReadGidsAsync(stream).GetAwaiter().GetResult();
    }

    private static async Task<int[]> ReadGidsAsync(Stream stream)
    {
        var gids = new HashSet<int>();
        var buffer = new byte[128 * 1024];
        var state = new JsonReaderState(new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var carry = 0;
        var inGroups = false;
        var expectGroups = false;
        var expectGid = false;
        var groupDepth = 0;
        var inGids = false;
        var expectGids = false;
        var gidsDepth = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(carry));
            var final = read == 0;
            var total = carry + read;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, total), final, state);

            while (reader.Read())
            {
                if (expectGroups)
                {
                    expectGroups = false;
                    if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        inGroups = true;
                        groupDepth = 0;
                    }
                    continue;
                }

                // 顶层的 "gids"（含空组）优先于 groups[].gid
                if (expectGids)
                {
                    expectGids = false;
                    if (reader.TokenType == JsonTokenType.StartArray)
                    {
                        inGids = true;
                        gidsDepth = 0;
                    }
                    continue;
                }

                if (inGids)
                {
                    switch (reader.TokenType)
                    {
                        case JsonTokenType.StartArray:
                        case JsonTokenType.StartObject:
                            gidsDepth++;
                            break;
                        case JsonTokenType.EndArray:
                            if (gidsDepth == 0) inGids = false;
                            else gidsDepth--;
                            break;
                        case JsonTokenType.EndObject:
                            gidsDepth--;
                            break;
                        case JsonTokenType.Number when gidsDepth == 0:
                            if (reader.TryGetInt32(out var gid)) gids.Add(gid);
                            break;
                    }
                    continue;
                }

                if (!inGroups)
                {
                    if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
                    {
                        if (reader.ValueTextEquals("groups"u8)) expectGroups = true;
                        else if (reader.ValueTextEquals("gids"u8)) expectGids = true;
                    }
                    continue;
                }

                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        groupDepth++;
                        expectGid = false;
                        break;
                    case JsonTokenType.EndObject:
                        groupDepth--;
                        expectGid = false;
                        break;
                    case JsonTokenType.EndArray:
                        if (groupDepth == 0) inGroups = false;
                        else groupDepth--;
                        expectGid = false;
                        break;
                    case JsonTokenType.PropertyName when groupDepth == 1 && reader.ValueTextEquals("gid"u8):
                        expectGid = true;
                        break;
                    case JsonTokenType.Number when expectGid:
                        if (reader.TryGetInt32(out var gid)) gids.Add(gid);
                        expectGid = false;
                        break;
                }
            }

            if (final) break;
            state = reader.CurrentState;
            carry = total - (int)reader.BytesConsumed;
            if (carry >= buffer.Length) throw new JsonException("JSON token exceeds read buffer.");
            if (carry > 0) Buffer.BlockCopy(buffer, (int)reader.BytesConsumed, buffer, 0, carry);
        }

        return gids.Order().ToArray();
    }
}
