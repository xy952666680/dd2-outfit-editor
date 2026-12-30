using DD2OutfitEditor.Core;
using System.Text;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 架构硬规则：Core 不碰 UI、组件不写文件/不自己存设置、JS 不用 localStorage ----
    private static void Arch()
    {
        var root = Core.UiLint.FindRepoRoot(AppContext.BaseDirectory);
        if (root == null)
        {
            Check("arch.repoRoot", false, AppContext.BaseDirectory);
            return;
        }
        var allowPath = Path.Combine(root, "src", "DD2OutfitEditor", "ArchLint.allow");
        var allow = File.Exists(allowPath) ? File.ReadAllLines(allowPath) : [];
        var violations = Core.ArchLint.Scan(root, allow);
        Check($"arch.rules（{Core.ArchLint.RuleIds.Length} 条）",
            violations.Count == 0,
            string.Join(" | ", violations.Take(6).Select(v => $"{v.Rule} {v.File}:{v.Line}")));
    }

    /// <summary>UI 规范棘轮：面板里不允许出现裸控件/硬编码颜色（存量按 UiLint.allow 基线，只减不增）。
    /// 排查：dotnet run --project src/DD2OutfitEditor -- --ui-lint</summary>
    private static void UiLint()
    {
        var root = Core.UiLint.FindRepoRoot(AppContext.BaseDirectory);
        if (root == null)
        {
            Check("UI 规范：定位仓库根", false, AppContext.BaseDirectory);
            return;
        }
        var allow = Path.Combine(root, "src", "DD2OutfitEditor", "UiLint.allow");
        var over = Core.UiLint.Excess(root, allow);
        Check($"UI 规范：裸控件/硬编码颜色不超基线（基线 {Core.UiLint.LoadBaseline(allow).Count} 项）",
            over.Count == 0,
            string.Join(" | ", over.Take(6).Select(v => $"{v.File}:{v.Line} {v.Rule} — {v.Text}")));
    }

    // ---- 壳生成插座：调用方只认 IShellBuilder，坏实现能整个换掉 ----------------------------------
    /// <summary>假插座：只为断言「生产方法真的把壳交给注入的实现」这类接线。</summary>
    private sealed class FakeShellBuilder(bool ready) : IShellBuilder
    {
        public int Calls;
        public bool IsReady { get; } = ready;
        public byte[] Rebuild(byte[] template, string payload)
        {
            Calls++;
            return [.. template, .. Encoding.UTF8.GetBytes("|fake:" + payload)];
        }
    }

    /// <summary>
    /// 为什么要降级：真正跑到壳那一步要一整套 AppHost（pak 索引 + 材质索引 + 真网格），
    /// 现有测试一条都不用 AppHost（全是纯函数 + 一份真模板壳）。所以这里守三件不需要夹具的事：
    /// ① 没库时必须报错且不碰任何资产（假实现，0 次调用）；② 默认实现与静态 PfbBuilder 等价（逐字节）；
    /// ③ 真模板壳能过默认实现（插座不是空壳）。
    /// </summary>
    private static void ShellBuilderSeam()
    {
        // ① IsReady=false：返回错误码、一个壳都不生成。用一个真存在但内容是垃圾的文件，
        //    证明「没库」在读完资产之前就拦住了——不然会把垃圾当网格硬解析一遍。
        var junk = Path.Combine(Path.GetTempPath(), "dd2oe-shell-" + Guid.NewGuid().ToString("N") + ".mesh");
        File.WriteAllBytes(junk, [1, 2, 3, 4]);
        try
        {
            var notReady = new FakeShellBuilder(ready: false);
            // host 传 null：这条分支必须在碰 host 之前返回，否则就是空引用而不是错误码
            var blocked = NewAssetService.Build(null!, new NewAssetInput(junk), notReady);
            Eq("shellseam.not-ready", "pfb_library_missing", blocked.Error);
            Eq("shellseam.not-ready-no-call", 0, notReady.Calls);
            Eq("shellseam.not-ready-no-files", 0, blocked.Files.Count);

            // 输入错误先于库状态报（顺序写死在 Build 开头，别让「没库」把「没网格」盖掉）
            var noMesh = NewAssetService.Build(null!, new NewAssetInput(junk + ".nope"), notReady);
            Eq("shellseam.input-first", "mesh_missing", noMesh.Error);
        }
        finally
        {
            try { File.Delete(junk); } catch { /* 清理失败不影响断言 */ }
        }

        // ② 默认实现 = 现有静态实现：IsReady 同源、产物逐字节相同（换实现时这条会红）
        IShellBuilder def = RszShellBuilder.Instance;
        Eq("shellseam.ready", PfbBuilder.HasRszLibrary, def.IsReady);

        var tpl = FindTemplate("mesh");
        Check("shellseam.template", tpl != null, AppPaths.PfbTemplateDir);
        if (tpl == null || !def.IsReady) return;

        const string payload = "Character/_kit/_equipment/pants/9001/pants_9001_wl_f.mesh";
        var viaSeam = def.Rebuild(tpl, payload);
        var viaStatic = PfbBuilder.Rebuild(tpl, payload);
        Check("shellseam.bytes", viaSeam.AsSpan().SequenceEqual(viaStatic), $"{viaSeam.Length} vs {viaStatic.Length}");
        Eq("shellseam.payload", payload, PfbBuilder.ReadPayload(viaSeam));
    }

    // ---- pak 读取插座：GameFiles 只认 IPakArchiveStore，换库 / 换测试实现不动调用方 ----------
    /// <summary>假条目：路径可以为空（pak v4 的未知条目）。</summary>
    private sealed class FakePakEntry(string? path, ulong hash) : IPakEntry
    {
        public string? Path { get; } = path;
        public ulong PathHash { get; } = hash;
    }


    /// <summary>假 archive：不碰磁盘，任何条目读出来都是同一串固定字节。</summary>
    private sealed class FakePakArchive(string filePath) : IPakArchive
    {
        public static readonly byte[] Bytes = [11, 22, 33, 44, 55];

        public string FilePath { get; } = filePath;

        public IReadOnlyList<IPakEntry> Entries { get; } =
        [
            new FakePakEntry("natives/stm/character/_kit/_equipment/pants/001/pants_001_lg_f.mesh", 1),
            new FakePakEntry("natives/stm/character/_kit/_equipment/pants/001/pants_001_lg_m.mesh", 2),
            new FakePakEntry(null, 3),   // 无路径条目：探测清单外文件时靠 hash 命中，调用方必须容忍
        ];

        public bool Disposed { get; private set; }

        public void Read(IPakEntry entry, Stream destination) => destination.Write(Bytes, 0, Bytes.Length);

        public void Dispose() => Disposed = true;
    }

    /// <summary>假插座：Open 交出一只假 archive；hash 一律转问默认实现（算法只该有一份）。</summary>
    private sealed class FakePakStore : IPakArchiveStore
    {
        public int Opens;
        public FakePakArchive? Opened;

        public IPakArchive Open(string pakPath, IReadOnlyDictionary<ulong, string>? knownPaths = null, bool includeUnknowns = false)
        {
            Opens++;
            return Opened = new FakePakArchive(pakPath);
        }

        public IReadOnlyList<string> ManifestPaths(string pakPath, Action<string>? log = null) => [];

        public ulong HashOfPath(string path) => RslibPakArchiveStore.Instance.HashOfPath(path);
    }

    /// <summary>
    /// 为什么要有这条：pak 读取以前直接铺在 GameFiles 里（Pak 文件 / 条目 / 读取器 / hash 工具四样），
    /// 既测不了也换不了库。这里守三件不需要游戏数据的事：
    /// ① 默认实现的 hash 与库本身逐值相同（搬错一个常量，探测清单外文件就全废）；
    /// ② GameFiles 能吃注入的实现（构造不抛，空索引下的读数 / 读文件仍按「一条都没有」行事）；
    /// ③ 字节只经接口走（假 archive 回固定字节，证明调用方拿到的是接口给的东西）。
    /// </summary>
    private static void PakArchiveSeam()
    {
        // ① 真实现 = 库本身。这个常量是在改动前用 `ReeLib.PakUtils.GetFilepathHash` 对同一串路径算出来的
        //    （REE-Lib.dll 一个字节没动）；测试工程引用不到 REE-Lib 的程序集（主工程的 HintPath 引用不传递），
        //    所以只能写死值——搬错一位，探测清单外文件就会全部落空。
        const string path = "natives/stm/character/_kit/_equipment/pants/001/pants_001_lg_f.mesh";
        const ulong KnownHash = 13102456999451893881;   // = 0xB5D54738A1292079
        Eq("pakar.hash", KnownHash, RslibPakArchiveStore.Instance.HashOfPath(path));

        // ② 注入：没有游戏目录也能构造；未 Load 时所有读都只回空，不抛
        var fake = new FakePakStore();
        var files = new GameFiles(fake);
        Eq("pakar.store-injectable", 0, files.PakStats().Count());
        Eq("pakar.injectable-no-gamedir", null, files.GameDir);
        Eq("pakar.injectable-empty-read", null, files.Read("pants_001_lg_f", "mesh"));
        Eq("pakar.injectable-no-open", 0, fake.Opens);   // 构造不该顺手打开 pak（打开要几十秒）

        // ③ 字节只经接口：假 archive 三条条目，读哪条都是同一串固定字节
        var archive = fake.Open("fake.pak");
        Eq("pakar.fake-entries", 3, archive.Entries.Count);
        Eq("pakar.fake-unknown-path", null, archive.Entries[2].Path);   // 空路径要能原样传出来
        using (var ms = new MemoryStream())
        {
            archive.Read(archive.Entries[0], ms);
            Check("pakar.fake-archive-read", ms.ToArray().AsSpan().SequenceEqual(FakePakArchive.Bytes),
                string.Join(",", ms.ToArray()));
        }
        archive.Dispose();
        Check("pakar.fake-dispose", ((FakePakArchive)archive).Disposed);
    }
    // ---- 启动闸门：软件完整性（8 件随包文件）+ 探针「有数据不装、没数据才装」------------
    private static void StartupGate()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2oe-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // ① 空根 = 8 件全缺，键与顺序固定（闸门就按这份名单逐条列给用户）
            var listed = InstallCheck.Check(root);
            Eq("install.count", 8, listed.Count);
            Eq("install.keys", "pathlist,probe,rsz,tpl-mesh,tpl-skin,tpl-chain,tpl-clsp,lang-en",
                string.Join(",", listed.Select(x => x.Key)));

            // ② 照同一份路径铺出来 → 全在 = 0 缺失（闸门完全静默，不闪面板）
            foreach (var item in listed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Path)!);
                File.WriteAllBytes(item.Path, [1]);
            }
            Eq("install.complete", 0, InstallCheck.Check(root).Count);

            // ③ 0 字节算缺：杀软删过内容留个空壳占位，不能当「在」
            var langEn = listed.First(x => x.Key == "lang-en").Path;
            File.WriteAllBytes(langEn, []);
            var after = InstallCheck.Check(root);
            Eq("install.zeroByte", 1, after.Count);
            Eq("install.zeroByteKey", "lang-en", after[0].Key);
        }
        finally { try { Directory.Delete(root, true); } catch { } }

        // ④ 探针判据只有一处（AppHost.PrepareProbe）：没有 REF 不装、数据完整不动、不完整当没数据清掉、已装不重写
        var game = Path.Combine(Path.GetTempPath(), "dd2oe-game-" + Guid.NewGuid().ToString("N"));
        try
        {
            var refDir = Path.Combine(game, "reframework");
            var json = Path.Combine(refDir, "data", "dd2_outfit_probe.json");
            var npc = Path.Combine(refDir, "data", "dd2_npc_probe.json");
            var state = Path.Combine(refDir, "data", "dd2_outfit_probe_state.json");
            var lua = Path.Combine(refDir, "autorun", "dd2_outfit_probe.lua");

            Eq("probe.noDir", "no_ref", AppHost.PrepareProbe(null).Reason);
            Eq("probe.noRef", "no_ref", AppHost.PrepareProbe(game).Reason);   // 目录都不存在

            // 一份数据自带 complete：complete!=true → 不完整，当没数据清掉（连带老版本遗留的 npc / state 两份）
            Directory.CreateDirectory(Path.GetDirectoryName(json)!);
            File.WriteAllText(json, "{\"complete\":false,\"stage\":\"missing_enum\"}");
            File.WriteAllText(npc, "{}");
            File.WriteAllText(state, "{\"ok\":false}");
            Eq("probe.incompleteReport", false, AppHost.ProbeDataComplete(game));
            Eq("probe.incompleteStage", "missing_enum", AppHost.ReadProbeReport(game)?.Stage);
            Eq("probe.incompleteCleared", "stale_cleared", AppHost.PrepareProbe(game).Reason);
            Check("probe.incompleteDeleted", !File.Exists(json) && !File.Exists(npc) && !File.Exists(state),
                "不完整的数据应被清掉（含遗留的 npc / state）");

            // 读不出来也算不完整
            File.WriteAllBytes(json, [1, 2, 3]);
            Eq("probe.unreadableStage", "unreadable", AppHost.ReadProbeReport(game)?.Stage);
            Eq("probe.unreadableCleared", "stale_cleared", AppHost.PrepareProbe(game).Reason);
            Check("probe.unreadableDeleted", !File.Exists(json), "读不出来的数据应被清掉");

            // complete=true → 数据就位
            File.WriteAllText(json, "{\"complete\":true,\"styles\":{}}");
            Eq("probe.dataComplete", true, AppHost.ProbeDataComplete(game));
            Eq("probe.dataPresent", "data_present", AppHost.PrepareProbe(game).Reason);

            // 冻结（删脚本）：数据不完整不冻；完整且数据比脚本新才删 lua
            Directory.CreateDirectory(Path.GetDirectoryName(lua)!);
            File.WriteAllBytes(lua, [1]);
            File.WriteAllText(json, "{\"complete\":false}");
            File.SetLastWriteTimeUtc(json, DateTime.UtcNow.AddSeconds(5));
            Check("probe.freezeNeedsComplete", !AppHost.FreezeProbe(game, null) && File.Exists(lua), "数据不完整不该冻结");
            File.WriteAllText(json, "{\"complete\":true}");
            File.SetLastWriteTimeUtc(json, DateTime.UtcNow.AddSeconds(5));
            Check("probe.freezeOk", AppHost.FreezeProbe(game, null) && !File.Exists(lua), "数据完整才删 lua");

            File.Delete(json);
            File.WriteAllBytes(lua, [1]);
            Eq("probe.alreadyInstalled", "already_installed", AppHost.PrepareProbe(game).Reason);
        }
        finally { try { Directory.Delete(game, true); } catch { } }
    }
}
