namespace DD2OutfitEditor.Core;

/// <summary>进程级状态：设置 + 游戏文件索引 + 后台载入。</summary>
public sealed class AppHost
{
    // 载入串行化：RequestLoad 每次自增代次号，只有最新代次的结果能落到 Styles。
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private long _loadGeneration;
    public long LoadGeneration => Volatile.Read(ref _loadGeneration);

    public Settings Settings { get; private set; }
    public GameFiles Files { get; } = new();
    public string LoadState { get; private set; } = "未载入";

    /// <summary>Styles / Snapshot / Meshes 绑定成一个不可变状态，一次性 Volatile 发布（读方不会拿到半新半旧的组合）。</summary>
    private sealed record StyleState(StylesBuilder.DataPayload? Styles, StyleSnapshot Snapshot, MeshCatalog Meshes);

    private StyleState _state = new(null, StyleSnapshot.Empty, MeshCatalog.Empty);

    private static StyleState MakeState(StylesBuilder.DataPayload? value, HashSet<string> imported) =>
        new(value,
            value == null ? StyleSnapshot.Empty : new StyleSnapshot(value.styles.ToArray(), value.present),
            value == null ? MeshCatalog.Empty : MeshCatalog.FromPayload(value, imported));

    public StylesBuilder.DataPayload? Styles => Volatile.Read(ref _state).Styles;
    public StyleSnapshot Snapshot => Volatile.Read(ref _state).Snapshot;
    public MeshCatalog Meshes => Volatile.Read(ref _state).Meshes;

    private void SetStyles(StylesBuilder.DataPayload? value)
    {
        // 故意不发事件：空快照是「载入中」的中间态，发出去会让 UI 把
        // 筛选/选中/滚动当成「没数据」清掉。定稿统一由 LoadGame 末尾发一次 StylesChanged。
        Volatile.Write(ref _state, MakeState(value, ImportedSnapshot()));
    }

    private void SetMeshes(HashSet<string> imported)
    {
        var cur = Volatile.Read(ref _state);
        var next = cur with { Meshes = cur.Styles == null ? MeshCatalog.Empty : MeshCatalog.FromPayload(cur.Styles, imported) };
        Volatile.Write(ref _state, next);
    }

    /// <summary>
    /// 用户本次导入的新网格（不来自 pak）。它们要出现在候选列表里，
    /// 与「加载MOD」开关无关——那个开关只管扫不扫游戏目录。
    /// 后台载入线程（StylesChanged → RegisterImported）与 Blazor 线程都会改它，所以统一走 _importedGate；
    /// 对外只给快照（不暴露活集合，避免枚举时被另一个线程改掉）。
    /// </summary>
    private readonly object _importedGate = new();
    private readonly HashSet<string> _importedMeshes = new(StringComparer.Ordinal);
    public IReadOnlyCollection<string> ImportedMeshes
    {
        get { lock (_importedGate) return _importedMeshes.ToArray(); }
    }

    private HashSet<string> ImportedSnapshot()
    {
        lock (_importedGate) return new HashSet<string>(_importedMeshes, StringComparer.Ordinal);
    }

    /// <summary>登记一个新导入的网格名，并重建候选目录（不触发 StylesChanged，避免列表被清）。</summary>
    public void AddImportedMesh(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        HashSet<string> snap;
        lock (_importedGate)
        {
            if (!_importedMeshes.Add(name)) return;
            snap = new HashSet<string>(_importedMeshes, StringComparer.Ordinal);
        }
        SetMeshes(snap);
    }

    /// <summary>整批登记导入的网格名（一次重建候选目录；逐个 AddImportedMesh 会把 5 万条资源表重建 N 遍）。</summary>
    public void SetImportedMeshes(IEnumerable<string> names)
    {
        HashSet<string> snap;
        lock (_importedGate)
        {
            _importedMeshes.Clear();
            foreach (var name in names)
                if (!string.IsNullOrWhiteSpace(name)) _importedMeshes.Add(name);
            snap = new HashSet<string>(_importedMeshes, StringComparer.Ordinal);
        }
        SetMeshes(snap);
    }

    public void ClearImportedMeshes()
    {
        HashSet<string> snap;
        lock (_importedGate)
        {
            if (_importedMeshes.Count == 0) return;
            _importedMeshes.Clear();
            snap = new HashSet<string>(StringComparer.Ordinal);
        }
        SetMeshes(snap);
    }

    /// <summary>载入阶段。时序固定：Loading（LoadStarted）→ Ready/Failed（StylesChanged）。</summary>
    public enum LoadPhase { Idle, Loading, Ready, Failed }
    public LoadPhase Phase { get; private set; } = LoadPhase.Idle;
    public bool IsLoading => Phase == LoadPhase.Loading;

    /// <summary>
    /// 载入开始，只会先于 <see cref="StylesChanged"/> 发一次。
    /// 订阅方在这里做「换数据前必须做的事」（落盘改动）；**不要**在这里重置 UI 状态。
    /// </summary>
    public event Action? LoadStarted;

    /// <summary>数据定稿（Ready 或 Failed），每次载入只发一次；此刻 Snapshot 是最终快照。</summary>
    public event Action? StylesChanged;

    /// <summary>
    /// 后台数据代次变化（第11批统一入口）：在 <see cref="StylesChanged"/> 定稿之后发一次，
    /// 此时样式快照、材质索引、NPC 表（同一轮载入里先 Load）与 WorkspaceState 重载都已完成。
    /// UI 组件 / AppState 读「数据代次换了一轮」只订这一路，不再各订 StylesChanged + Npcs.Loaded；
    /// 数据管线内部（WorkspaceState / StyleFeed / MeshLookup / AssetRegistry 登记）仍订 StylesChanged 以保持原顺序。
    /// </summary>
    public event Action? DataChanged;

    /// <summary>启动流水线：路径清单 → 等游戏数据 → 动作集兼容表 → 就绪。</summary>
    public StartupPipeline Startup { get; } = new();

    /// <summary>设置项变化（候选过滤、显示开关这类会影响渲染的）。</summary>
    public event Action? SettingsChanged;
    public void NotifySettingsChanged() => SettingsChanged?.Invoke();

    /// <summary>
    /// 改设置并落盘。组件不许自己 `Settings.Save()`：写者只有这一处，
    /// 以后加原子写/迁移/审计都只改这里。
    /// </summary>
    public void UpdateSettings(Action<Settings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        change(Settings);
        Settings.Save();
        NotifySettingsChanged();
    }

    /// <summary>上一次载入失败的原因（样式数据损坏/为空/探针格式不对）；成功时清空。</summary>
    public string? LastLoadError { get; private set; }

    public MaterialIndex Materials { get; } = new();

    /// <summary>NPC 穿法表（pak 里 `EditDataTable_Npc.user.3`）；读失败就是空表，界面不显示任何 NPC。</summary>
    public NpcTable Npcs { get; } = new();

    /// <summary>
    /// 导入资产的登记表（<c>data/imports/index.json</c>）：id ↔ 内容特征（sha256）。
    /// 编号占用、缺失判定、出包比对都读它；引用关系不在里面（现算，见 <see cref="WorkspaceState.Referrers"/>）。
    /// </summary>
    public AssetRegistry Assets { get; } = new();
    public string? Url { get; set; }

    public AppHost()
    {
        Settings = Settings.Load();

        // 语言：settings 里没值（新装）就自动挑一个；挑不到/没语言包就英文
        if (string.IsNullOrWhiteSpace(Settings.Lang))
        {
            var (lang, why) = LanguageDetect.Pick();
            Settings.Lang = lang;
            try { Settings.Save(); } catch { }
            AppPaths.Log("Auto language: " + why + ", using " + lang);
        }
    }

    public void Start()
    {
        var dir = Settings.GameDir;

        // 没有目录时先按 Steam 注册表找一遍（找得到就不打扰用户）
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            var found = SteamLocator.TryFind(AppPaths.Log);
            if (!string.IsNullOrWhiteSpace(found))
            {
                dir = found;
                Settings.GameDir = found;
                try { Settings.Save(); } catch { }
                AppPaths.Log("Steam game dir found: " + found);
            }
        }

        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            _ = RequestLoad(dir);
        }
        else
        {
            LoadState = "没有找到游戏目录";
            AppPaths.Log("Game not found in Steam libraries; waiting for user to pick DD2.exe");
        }
    }

    /// <summary>
    /// 探针状态：**一个脚本（lua）+ 两个数据（json + npc json）**。
    /// 「数据就位」= <c>json &amp;&amp; npcJson</c>（用户口径：三个都查、两个数据都在才算数，缺一个都不行）。
    /// </summary>
    public static (bool refDir, bool lua, bool json, bool npcJson) ProbeState(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return (false, false, false, false);
        var refDir = Path.Combine(gameDir, "reframework");
        var auto = Path.Combine(refDir, "autorun");
        var data = Path.Combine(refDir, "data");
        var lua = File.Exists(Path.Combine(auto, "dd2_outfit_probe.lua"));
        var json = File.Exists(Path.Combine(data, "dd2_outfit_probe.json"));
        var npcJson = File.Exists(Path.Combine(data, "dd2_npc_probe.json"));
        return (Directory.Exists(refDir), lua, json, npcJson);
    }

    /// <summary>探针两个数据都在吗（缺一个都不算「数据就位」）。</summary>
    public static bool ProbeDataComplete(string? gameDir)
    {
        var st = ProbeState(gameDir);
        return st.json && st.npcJson;
    }

    /// <summary>
    /// 清空探针数据：两个 json（样式表 + NPC）+ 运行状态文件。
    /// 用在「数据不完整（缺一个）/ 过期」和「重建数据库」这两种情况——缺一个就把旧的都清掉，然后重装脚本重抓。
    /// </summary>
    public static bool ClearProbeData(string? gameDir, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return false;
        var data = Path.Combine(gameDir, "reframework", "data");
        var changed = false;
        foreach (var name in new[] { "dd2_outfit_probe.json", "dd2_npc_probe.json", "dd2_outfit_probe_state.json" })
        {
            try
            {
                var path = Path.Combine(data, name);
                if (!File.Exists(path)) continue;
                File.Delete(path);
                changed = true;
                log?.Invoke("Probe data cleared: " + name);
            }
            catch (Exception e) { log?.Invoke($"Clearing {name} failed: {e.Message}"); }
        }
        return changed;
    }

    public sealed record ProbeReport(bool Ok, string Stage, string[] Missing);

    /// <summary>
    /// 读探针自己写的运行状态（reframework/data/dd2_outfit_probe_state.json）。
    /// 文件不存在 = 探针还没跑过（返回 null，交给「等待数据」态处理）。
    /// </summary>
    public static ProbeReport? ReadProbeReport(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return null;
        var path = Path.Combine(gameDir, "reframework", "data", "dd2_outfit_probe_state.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == System.Text.Json.JsonValueKind.True;
            var stage = root.TryGetProperty("stage", out var st) && st.ValueKind == System.Text.Json.JsonValueKind.String
                ? st.GetString() ?? ""
                : "";
            var missing = root.TryGetProperty("missing", out var miss) && miss.ValueKind == System.Text.Json.JsonValueKind.Array
                ? miss.EnumerateArray()
                      .Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String)
                      .Select(x => x.GetString() ?? "")
                      .Where(x => x.Length > 0)
                      .ToArray()
                : [];
            return new ProbeReport(ok, stage, missing);
        }
        catch { return null; }
    }

    /// <summary>载入成功后清掉失败标记，别让闸门一直挂着上次的错。</summary>
    public static void ClearProbeReport(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return;
        var path = Path.Combine(gameDir, "reframework", "data", "dd2_outfit_probe_state.json");
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) { AppPaths.Log("Clearing probe state failed: " + e.Message); }
    }

    /// <summary>
    /// 把探针脚本装进 reframework/autorun；返回是否有改动了游戏目录。
    /// 前提：用户已经装了 REFramework（用 MME 就一定有）。
    /// </summary>
    public static bool EnsureProbe(string gameDir, Action<string>? log = null, string[]? onlyReport = null, Action<string>? onError = null)
    {
        bool Fail(Exception e)
        {
            try { AppPaths.Log("Installing probe failed: " + e.Message); } catch { }
            try { onError?.Invoke(e.Message); } catch { }
            return false;
        }

        try
        {
            var refDir = Path.Combine(gameDir, "reframework");
            if (!Directory.Exists(refDir))
            {
                log?.Invoke("No reframework folder: install REFramework first (MeshModEnabler needs it)");
                return false;
            }
            var srcDir = Path.Combine(AppPaths.ProbeDir, "autorun");
            if (!Directory.Exists(srcDir)) return false;
            var auto = Path.Combine(refDir, "autorun");
            try { Directory.CreateDirectory(auto); }
            catch (Exception e) { return Fail(e); }

            var changed = false;
            foreach (var f in new[] { "dd2_outfit_probe.lua" })
            {
                try
                {
                    var s = Path.Combine(srcDir, f);
                    if (!File.Exists(s)) continue;
                    var d = Path.Combine(auto, f);
                    if (File.Exists(d)) continue;          // 不覆盖用户自己改过的版本
                    File.Copy(s, d);
                }
                catch (Exception e) { return Fail(e); }
                changed = true;
                log?.Invoke($"Probe script installed: autorun/{f}");
            }
            if (changed) log?.Invoke("Launch the game once; the probe writes the data table when you get in-game");
            return changed;
        }
        catch (Exception e) { return Fail(e); }
    }


    /// <summary>
    /// 「扫到数据就把探针删掉」：探针与数据同时存在时，说明这次扫描已经完成，
    /// 移除探针脚本，避免下次进游戏把用户可能已经改过的数据再覆盖一遍。
    /// 需要重新扫描时走顶栏「重建数据库」。
    /// </summary>
    public static bool FreezeProbe(string? gameDir, Action<string>? log = null)
    {
        var st = ProbeState(gameDir);
        // 一个脚本两个数据：两个 json 都在才删脚本（缺一个不冻，留给 PrepareProbe 清数据重装）
        if (!st.lua || !st.json || !st.npcJson) return false;
        // 只有「数据比探针新」才算这次跑完了：刚装的探针还没跑过，却因为有旧数据被当场删掉，
        // 用户在 REF 里点 Reset Scripts 就什么都加载不到（实测就是这么死的循环）。
        try
        {
            var luaPath0 = Path.Combine(gameDir!, "reframework", "autorun", "dd2_outfit_probe.lua");
            var jsonPath0 = Path.Combine(gameDir!, "reframework", "data", "dd2_outfit_probe.json");
            if (File.Exists(luaPath0) && File.Exists(jsonPath0) &&
                File.GetLastWriteTimeUtc(jsonPath0) < File.GetLastWriteTimeUtc(luaPath0))
                return false;
        }
        catch { }
        var auto = Path.Combine(gameDir!, "reframework", "autorun");
        var changed = false;
        foreach (var f in new[] { "dd2_outfit_probe.lua" })
        {
            var path = Path.Combine(auto, f);
            if (!File.Exists(path)) continue;
            try { File.Delete(path); changed = true; log?.Invoke($"Probe data present, removed autorun/{f} (data stays frozen)"); }
            catch (Exception e) { log?.Invoke($"Removing autorun/{f} failed: {e.Message}"); }
        }
        return changed;
    }

    /// <summary>
    /// 「有数据不碰探针、没数据补装探针」——**装探针的唯一判定处**。
    /// 启动流水线与闸门的「重新检测」都调它，别在两处各写一遍条件。
    /// 返回 <c>(是否装了, 原因)</c>，原因落日志用：`data_present` / `already_installed` / `no_ref` / `installed`。
    /// </summary>
    public static (bool Installed, string Reason) PrepareProbe(string? gameDir, Action<string>? log = null)
    {
        var st = ProbeState(gameDir);
        if (string.IsNullOrWhiteSpace(gameDir) || !st.refDir) return (false, "no_ref");
        // 两个数据都在：数据就位（装不装/删不删由 FreezeProbe 决定），这里什么都不做
        if (st.json && st.npcJson) return (false, "data_present");
        // 只有一个、缺另一个：旧数据不完整 —— 清空（两个 json + state），保证脚本在，让用户进游戏重抓
        if (st.json || st.npcJson)
        {
            ClearProbeData(gameDir, log);
            if (st.lua) return (false, "stale_cleared");
            return (EnsureProbe(gameDir, log), "stale_cleared");
        }
        if (st.lua) return (false, "already_installed");
        return (EnsureProbe(gameDir, log), "installed");
    }

    /// <summary>
    /// 清掉 data/ 里的全部缓存（路径清单、材质索引、动作集兼容表）。
    /// data/ 是生成目录：用户设置（settings.json）和视图偏好（prefs.json）都在软件根目录，
    /// webview2/ 是浏览器 profile，留着不动。
    /// </summary>
    public void ClearCaches()
    {
        MeshMaterials.Clear();   // 材质表重建后候选要重算
        foreach (var name in new[] { "dd2.list", "dd2.list.meta", "material-index.json", "motlist-compat.json" })
        {
            try
            {
                var p = Path.Combine(AppPaths.DataDir, name);
                if (!File.Exists(p)) continue;
                File.Delete(p);
                AppPaths.Log("Cache cleared: data/" + name);
            }
            catch (Exception e)
            {
                AppPaths.Log($"Clearing data/{name} failed: {e.Message}");
            }
        }
        MotlistCompat.Invalidate(this, "clear caches");
    }

    /// <summary>
    /// 重建数据库：清缓存 + 删旧数据 + 重新装探针。下次进游戏跑一次就能拿到新的完整 dump。
    /// </summary>
    public bool RebuildProbeData(Action<string>? log = null)
    {
        var dir = Settings.GameDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        ClearProbeData(dir, log);   // 两个 json + state 一起清
        EnsureProbe(dir, log);
        // 内存里的样式表也得清掉：/api/data 直接读 Styles，
        // 不清的话前端刷新后还能拿到旧数据，要等下一次 LoadGame 才会空。
        Phase = LoadPhase.Loading;
        LoadStarted?.Invoke();
        SetStyles(null);
        Phase = LoadPhase.Failed;
        StylesChanged?.Invoke();
        DataChanged?.Invoke();
        LoadState = "样式数据已清除，请启动游戏重新导出";
        // 重建数据库＝全清：data/ 里的缓存（路径清单/材质索引/动作集表）一起清，之后按需重建
        ClearCaches();
        return true;
    }

    /// <summary>
    /// 「界面真的能用」的唯一判据：载入**定稿**（`LoadGame` 跑完，含 `Materials.Build`）且样式表有内容。
    ///
    /// 别拿 `Styles != null` 当这个判据 —— `LoadGame` 是先 `Styles = styles` 再 `Materials.Build`
    /// （没缓存时扫一万多个 mdf2、数秒），最后才 `Phase = Ready` + 发 `StylesChanged`。
    /// 按 `Styles != null` 判会提前解锁，用户看到的就是「空白几秒、列表还没刷出来」。
    /// 闸门与启动流水线都读这一个属性。
    /// </summary>
    public bool Usable => Phase == LoadPhase.Ready && Styles is { error: null } s && s.styles.Count > 0;

    public sealed record RebuildResult(string status, int count, string dir);

    /// <summary>
    /// 重建数据库前置检查与执行（与 RequestLoad/LoadGame 共用 _loadGate 串行化，并自增代次让在途载入作废）。
    /// MME JSON 仍存在时只扫描并返回 mme_present，不触碰任何文件。
    /// </summary>
    public async Task<RebuildResult> RebuildDatabaseAsync()
    {
        Interlocked.Increment(ref _loadGeneration);   // 在途的 LoadGame 拿到锁后会发现已过时并放弃
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var gameDir = Settings.GameDir;
            var dir = MmeDb.DirOf(gameDir);
            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
                return new RebuildResult("failed", 0, dir);

            var mods = MmeDb.Scan(gameDir);
            if (mods.Length > 0)
                return new RebuildResult("mme_present", mods.Length, dir);

            Materials.Reset();
            var ok = RebuildProbeData(AppPaths.Log);
            return new RebuildResult(ok ? "needRun" : "failed", 0, dir);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>
    /// 唯一的游戏载入入口：所有需要重新载入的调用方都必须走这里。
    /// 每次调用自增代次号；真正的载入由 _loadGate 串行化，后发请求胜出。
    /// 拿到锁后若本次代次已不是最新，直接放弃；只有最新代次的结果会写入 Styles。
    /// </summary>
    public Task RequestLoad(string dir)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        // 载入放到线程池，避免阻塞 UI / HTTP 调用方；串行化由 _loadGate 负责。
        return Task.Run(() => RequestLoadAsync(dir, generation));
    }

    private async Task RequestLoadAsync(string dir, long generation)
    {
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsLatest(generation))
            {
                AppPaths.Log($"Load request superseded by newer generation ({generation} < {Volatile.Read(ref _loadGeneration)}), abandoned: {dir}");
                return;
            }
            LoadGame(dir, generation);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private bool IsLatest(long generation) => generation == Volatile.Read(ref _loadGeneration);

    /// <summary>
    /// 清空并重建材质索引：与 RequestLoad/LoadGame 共用 _loadGate 串行化，
    /// 避免和载入时的索引构建并发；晚到的载入会在拿到闸门后按最新文件集重建。
    /// </summary>
    public Task ClearMaterialsAsync() => Task.Run(async () =>
    {
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Materials.Reset();
            Materials.Build(Files, log: AppPaths.Log);
            MeshMaterials.Clear();   // 材质索引重建了：Resolve 按旧索引缓存的候选作废
        }
        finally
        {
            _loadGate.Release();
        }
    });

    /// <summary>
    /// 只允许由 RequestLoad 调用：这里不再做代次/串行化，直接改写 Files / Styles。
    /// </summary>
    private void LoadGame(string dir, long generation)
    {
        // 开头先清空上一套状态：失败时 /api/data 必须立刻回到 data_not_ready，
        // 不能把上一次的样式/材质列表继续留在界面上。
        // 这一步只发 LoadStarted（通知「数据要换了，先落盘」），不发 StylesChanged：
        // 空快照是中间态，发出去会被 UI 当成「没数据」把筛选/选中/滚动清掉。
        Phase = LoadPhase.Loading;
        LoadStarted?.Invoke();
        SetStyles(null);
        LastLoadError = null;
        Materials.Reset();

        LoadState = "正在载入 " + dir;
        try
        {
            var n = Files.Load(dir, Settings.LoadMods, s => LoadState = s);
            if (n == 0)
            {
                var reason = Files.Error ?? "清单为空";
                LoadState = "没有匹配到文件：" + reason;
                AppPaths.Log($"Load failed ({dir}): {reason}");
            }
            else
            {
                LoadState = $"已载入 {n} 个文件（{Files.PakPaths.Length} 个 pak）";
                LoadState = "正在读取样式数据";
                var styles = StylesBuilder.Build(Files, dir, AppPaths.Log);
                if (!IsLatest(generation))
                {
                    AppPaths.Log($"Load result stale, discarded (generation {generation}): {dir}");
                    return;
                }
                SetStyles(styles);
                // 只清「探针成功」写下的标记；失败标记要留着，否则闸门会立刻被旧数据盖掉
                if (ReadProbeReport(dir) is { Ok: true }) ClearProbeReport(dir);
                Materials.Build(Files, log: AppPaths.Log);
                MeshMaterials.Clear();   // 新索引建好：之前（Ready=false 期间）缓存的候选作废
                if (styles.error == null && styles.styles.Count > 0)
                {
                    // 数据确认可用才冻结探针（删 autorun 里的 lua），避免下次进游戏覆盖好数据；
                    // 数据坏了就留着探针，用户还能重新导出
                    FreezeProbe(dir, AppPaths.Log);
                    // NPC 表（探针名字 + 套装）跟样式表走**同一条载入逻辑**：在这里读，没有别的入口。
                    // 放在 Phase=Ready 之前——界面解锁时两张表都是这一轮的数据（含刚补抓到的名字）。
                    try { Npcs.Load(Files); }
                    catch (Exception e) { AppPaths.Log("npc load failed: " + e.Message); }
                    LoadState = $"就绪：{n} 个文件 / {styles.styles.Count} 个样式";
                }
                else if (styles.error != null)
                {
                    LastLoadError = styles.error switch
                    {
                        "probe_files_missing" => "找不到探针数据文件",
                        _ => "样式数据缺失（" + styles.error + "）",
                    };
                    LoadState = "样式数据缺失：" + styles.error;
                    AppPaths.Log($"Load failed ({dir}): style data missing {styles.error}");
                }
                else
                {
                    LastLoadError = "探针数据里一条样式都没有（格式可能变了）";
                    LoadState = "样式表为空";
                    AppPaths.Log($"Load failed ({dir}): style table is empty");
                }
            }
        }
        catch (Exception e)
        {
            if (IsLatest(generation))
            {
                SetStyles(null);
                Materials.Reset();
                // 解析崩了（JSON 截断/旧格式）：留一句给闸门显示，别让界面干等「正在载入」
                LastLoadError = e is System.Text.Json.JsonException
                    ? "探针数据解析失败（文件可能损坏或来自旧版本）"
                    : e.Message;
                LoadState = "载入失败：" + e.Message;
            }
            AppPaths.Log($"Load failed ({dir}): {e}");
        }
        finally
        {
            // 只有最新代次能定稿；被更新的请求顶掉时什么都不发，等它自己收尾
            if (IsLatest(generation))
            {
                var ok = Styles is { error: null } s && s.styles.Count > 0;
                Phase = ok ? LoadPhase.Ready : LoadPhase.Failed;
                StylesChanged?.Invoke();
                DataChanged?.Invoke();
            }
        }
        // LoadState 是给界面看的中文状态；日志里各分支已经写过英文细节，这里不再重复
    }
}
