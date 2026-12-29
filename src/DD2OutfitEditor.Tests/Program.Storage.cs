using DD2OutfitEditor.Core;
using System.IO.Compression;
using System.Text;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 网格材质表：候选顺序按「样式表里这块网格实际配过多少次」，不是按名字猜 ----------
    private static void MeshMaterialCandidates()
    {
        var full = new MeshMaterialInfo("pants_001_lg_f",
            ["lg_001_0_1_Leather_mat", "lg_001_0_1_Iron_mat"],
            [("pants_201_lg_m_00", 1, 2), ("pants_001_lg_m", 2, 2), ("pants_001_lg_m_01", 2, 2)]);
        Eq("meshmat.bestFullCoverage", "pants_001_lg_m", full.BestMdf2);

        var partial = new MeshMaterialInfo("x",
            ["a", "b"],
            [("only_half", 1, 2), ("third", 0, 2)]);
        Eq("meshmat.noFullCoverage", null, partial.BestMdf2);

        // 805 那件事：三份表都覆盖同一个材质名（1/1 平手）。数据里只有 805 和它配对 → 805 必须排第一，
        // 不能靠「名字同族」也不该退回原始顺序。
        var cand = new List<(string mdf2, int hit, int total)>
        {
            ("pants_036_wl_00_f", 1, 1), ("pants_232_wl_f_01", 1, 1), ("pants_805_wl_f", 1, 1),
        };
        var partners = new Dictionary<(string Mesh, string Mdf), int>
        {
            [("pants_805_wl_f", "pants_805_wl_f")] = 3,
            [("pants_805_wl_f", "pants_036_wl_00_f")] = 0,
        };
        var ordered = MeshMaterials.OrderByCooccurrence(partners, "pants_805_wl_f", cand);
        Check("meshmat.fullCoveragePredicate",
            MeshMaterials.IsFullCoverage(7, 7) && MeshMaterials.IsFullCoverage(8, 7) &&
            !MeshMaterials.IsFullCoverage(6, 7) && !MeshMaterials.IsFullCoverage(0, 0));

        Eq("meshmat.cooccurrenceFirst", "pants_805_wl_f", ordered[0].mdf2);
        Eq("meshmat.cooccurrenceKeepsRest", "pants_036_wl_00_f", ordered[1].mdf2);

        // 数据里没配过（裸网格 531 那种）：顺序原样不动，不替它猜。
        var none = new Dictionary<(string Mesh, string Mdf), int>();
        var same = MeshMaterials.OrderByCooccurrence(none, "pants_531_lg_f", cand);
        Eq("meshmat.noCooccurrenceKeepsOrder", "pants_036_wl_00_f", same[0].mdf2);
    }

    // ---- 落盘：成功后没有 .tmp；目标被占时 Save 返回 false 并留 LastError（不静默假装成功）----
    private static void Persistence()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-edits-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new EditStore(root);
            Eq("store.path", Path.Combine(root, "edits.json"), store.FilePath);

            var ok = store.Save(new EditsPayload());
            Check("store.saveOk", ok && File.Exists(store.FilePath) && !File.Exists(store.FilePath + ".tmp"));

            // 把 edits.json 换成同名目录 → Move 失败；必须返回 false 而不是静默通过
            File.Delete(store.FilePath);
            Directory.CreateDirectory(store.FilePath);
            var failed = store.Save(new EditsPayload());
            Check("store.saveFailed", !failed && store.LastError != null, store.LastError);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 同上 */ }
        }
    }

    // ---- 安全写文件：全仓一份实现（同目录临时文件 + 原子改名）------------------------
    private static void AtomicWrites()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dd2oe-atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "x.json");
            AtomicFile.WriteText(file, "one");
            Eq("atomic.roundtrip", "one", File.ReadAllText(file));
            Eq("atomic.no-temp", 1, Directory.GetFiles(dir).Length);   // 只剩目标文件，不留 .tmp

            AtomicFile.WriteText(file, "two");
            Eq("atomic.overwrite", "two", File.ReadAllText(file));

            // 目标被同名目录占着 → 抛异常，且不留半截临时文件
            var blocked = Path.Combine(dir, "blocked.json");
            Directory.CreateDirectory(blocked);
            var threw = false;
            try { AtomicFile.WriteText(blocked, "x"); }
            catch (IOException) { threw = true; }
            catch (UnauthorizedAccessException) { threw = true; }
            Check("atomic.throws", threw);
            Check("atomic.throws-no-temp", !File.Exists(AtomicFile.TempPathOf(blocked)));

            // JSON 三档：可读档缩进 + 中文不转义；紧凑档不缩进 + 中文不转义
            var readable = System.Text.Json.JsonSerializer.Serialize(new { name = "上衣" }, JsonStyle.Readable);
            Check("jsonstyle.readable", readable.Contains('\n') && readable.Contains("上衣"));
            var compact = System.Text.Json.JsonSerializer.Serialize(new { name = "上衣" }, JsonStyle.Compact);
            Check("jsonstyle.compact", !compact.Contains('\n') && compact.Contains("上衣"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    // ---- edits.json 版本：更高版本只备份不载入；更旧版本迁移并留备份 ----
    private static void EditsVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-ver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new EditStore(root);

            File.WriteAllText(store.FilePath, "{\"version\":99,\"styles\":{}}");
            var future = store.Load();
            Check("edits.futureSkipped",
                future == null && store.LoadWarning == "newer_version" &&
                store.LastBackupPath != null && File.Exists(store.LastBackupPath));
            Check("edits.futureKept", File.Exists(store.FilePath));   // 原文件保持原样，不清空

            File.WriteAllText(store.FilePath, "{\"version\":0,\"styles\":{\"x|F\":{}}}");
            var old = store.Load();
            Check("edits.oldMigrated",
                old != null && old.Version == EditsPayload.CurrentVersion && store.LoadWarning == "migrated");
            Check("edits.oldBackup", store.LastBackupPath != null && File.Exists(store.LastBackupPath));

            File.WriteAllText(store.FilePath, "{\"version\":1,\"styles\":{}}");
            var same = store.Load();
            Check("edits.sameVersion", same != null && store.LoadWarning == null && store.LastBackupPath == null);

            // 坏 JSON：不能静默当空表 —— 原文先备份、告警标明 corrupt
            File.WriteAllText(store.FilePath, "{not json");
            var bad = store.Load();
            Check("edits.corrupt",
                bad == null && store.LoadWarning == "corrupt" &&
                store.LastBackupPath != null && File.Exists(store.LastBackupPath));
            Check("edits.corrupt.backupContent",
                store.LastBackupPath != null && File.ReadAllText(store.LastBackupPath) == "{not json");
            Eq("edits.corrupt.kept", "{not json", File.ReadAllText(store.FilePath));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 同上 */ }
        }
    }

    // ---- MOD 影响统计：Count / Breakdown 共用一份 15s 缓存；Invalidate 立刻重算 ----
    private static void ModIndexCaching()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-modidx-" + Guid.NewGuid().ToString("N"));
        var natives = Path.Combine(root, "natives");
        Directory.CreateDirectory(natives);
        try
        {
            File.WriteAllText(Path.Combine(natives, "tops_001_am_f_mskm.tex"), "x");
            ModIndex.Invalidate();
            Eq("modIndex.count", 1, ModIndex.Count(root));
            var b1 = ModIndex.Breakdown(root);
            Check("modIndex.breakdown", b1.Tex == 1 && b1.Struct == 0 && b1.Total == 1, $"{b1}");

            // 缓存期内不重扫
            File.WriteAllText(Path.Combine(natives, "tops_002_am_f.mesh.1"), "x");
            Eq("modIndex.cached", 1, ModIndex.Count(root));

            ModIndex.Invalidate();
            Eq("modIndex.invalidated", 2, ModIndex.Count(root));
            var b2 = ModIndex.Breakdown(root);
            Check("modIndex.breakdown2", b2.Tex == 1 && b2.Struct == 1 && b2.Total == 2, $"{b2}");
        }
        finally
        {
            ModIndex.Invalidate();
            try { Directory.Delete(root, true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    // ---- UpdateSettings 发 SettingsChanged；WebAssets.DiskRoot 不越界 ----
    private static void SettingsAndWebAssets()
    {
        var host = new AppHost();
        var notified = 0;
        host.SettingsChanged += () => notified++;
        var fullOnly = host.Settings.FullOnly;
        host.UpdateSettings(s => s.FullOnly = !fullOnly);
        host.UpdateSettings(s => s.FullOnly = fullOnly);
        Eq("settings.updateNotifies", 2, notified);

        var root = Path.Combine(Path.GetTempPath(), "dd2-web-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var outside = Path.Combine(Path.GetDirectoryName(root)!, "dd2-outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "secret");
        var savedRoot = WebAssets.DiskRoot;
        try
        {
            WebAssets.DiskRoot = root;
            Check("webAssets.traversal.blocked", WebAssets.Read("../" + Path.GetFileName(outside)) == null);
            Check("webAssets.dotdotAbs.blocked", WebAssets.Read(outside) == null);
            File.WriteAllText(Path.Combine(root, "ok.txt"), "ok");
            Check("webAssets.inside.ok",
                WebAssets.Read("ok.txt") is { Length: 2 } bytes && bytes[0] == 'o' && bytes[1] == 'k');
        }
        finally
        {
            WebAssets.DiskRoot = savedRoot;
            try { Directory.Delete(root, true); } catch { /* 清理失败不影响断言 */ }
            try { File.Delete(outside); } catch { /* 同上 */ }
        }
    }

    // ---- AssetRegistry：高版本只读不覆盖、损坏先备份再按空表 ----
    private static void AssetRegistryGuards()
    {
        var path = AssetRegistry.FilePath;
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var had = File.Exists(path);
        var original = had ? File.ReadAllText(path) : null;
        var prefix = Path.GetFileName(path);
        var createdBackups = new HashSet<string>();
        try
        {
            Directory.EnumerateFiles(dir, prefix + ".*-backup-*.json").ToList().ForEach(f => createdBackups.Add(f));

            File.WriteAllText(path,
                "{\"version\":99,\"assets\":[{\"id\":1,\"name\":\"x\",\"number\":1,\"category\":\"tops\",\"gender\":\"F\",\"fp\":\"aa\"}]}");
            var newer = new AssetRegistry();
            Check("registry.newer.readonly", newer.IsReadOnly && newer.Rows.Count == 0);
            newer.Upsert(new AssetRecord(2, "y", 2, "tops", "am", "F", "bb"));
            Check("registry.newer.notOverwritten", File.ReadAllText(path).Contains("\"version\":99"));

            File.WriteAllText(path, "{broken");
            var corrupt = new AssetRegistry();
            Check("registry.corrupt.empty", corrupt.Rows.Count == 0);
            var backups = Directory.GetFiles(dir, prefix + ".corrupt-backup-*.json");
            Check("registry.corrupt.backedUp", backups.Length > 0);
        }
        finally
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, prefix + ".*-backup-*.json"))
                    if (!createdBackups.Contains(f)) File.Delete(f);
            }
            catch { /* 备份清理失败不影响断言 */ }
            try
            {
                if (had) File.WriteAllText(path, original!);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch { /* 同上 */ }
        }
    }

    // ---- npc-edits.json：应用即落盘的形状（null 槽位 / 无发型也保真）+ 高版本只读 + 写失败不装作成功 ----
    private static void NpcEditsPersistence()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-npcedits-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new NpcEditStore(root);
            Eq("npcedits.path", Path.Combine(root, "npc-edits.json"), store.FilePath);

            var payload = new NpcEditsPayload
            {
                Costumes =
                {
                    [123u] = new Dictionary<int, Dictionary<string, string?>>
                    {
                        [0] = new Dictionary<string, string?> { ["Tops"] = "Tops_001", ["Backpack"] = null },
                    },
                },
                Hair = new Dictionary<uint, Dictionary<int, string?>> { [123u] = new Dictionary<int, string?> { [1] = null } },
                Body = new Dictionary<uint, Dictionary<int, Dictionary<string, double>>>
                {
                    [123u] = new Dictionary<int, Dictionary<string, double>>
                    {
                        [0] = new Dictionary<string, double> { ["General_Height_Height"] = 187.5 },
                    },
                },
            };
            Check("npcedits.saveOk", store.Save(payload) && File.Exists(store.FilePath) && !File.Exists(store.FilePath + ".tmp"));

            var loaded = store.Load();
            Check("npcedits.roundtrip",
                loaded != null &&
                loaded.Costumes.TryGetValue(123u, out var bySet) &&
                bySet[0]["Tops"] == "Tops_001" &&
                bySet[0].ContainsKey("Backpack") && bySet[0]["Backpack"] == null &&
                loaded.Hair[123u].TryGetValue(1, out var hair) && hair == null &&
                Math.Abs(loaded.Body[123u][0]["General_Height_Height"] - 187.5) < 1e-9);

            // 更高版本：备份、不载入、之后 Save 一律拒写（别把新字段盖掉）
            File.WriteAllText(store.FilePath, "{\"version\":99,\"costumes\":{}}");
            var future = store.Load();
            Check("npcedits.futureSkipped",
                future == null && store.LoadWarning == "newer_version" &&
                store.LastBackupPath != null && File.Exists(store.LastBackupPath));
            Check("npcedits.futureKept", File.Exists(store.FilePath));
            var refused = store.Save(new NpcEditsPayload());
            Check("npcedits.futureRefuseSave", !refused && store.LastError != null);

            // 目标被同名目录占着 → Save 返回 false 并留 LastError
            File.Delete(store.FilePath);
            Directory.CreateDirectory(store.FilePath);
            var blocked = new NpcEditStore(root).Save(new NpcEditsPayload());
            Check("npcedits.saveFailed", !blocked);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    // ---- res/ 只有一个地址（Core/AppPaths），且不许再往里扔「第二个读者」的副本 ------------------
    /// <summary>
    /// res/ 是随包拷的可替换资源目录（壳模板 / 类型库 / 路径清单 / 探针脚本），
    /// wwwroot/ 是编译期嵌进 exe 的网页资源——两者别混。这里守的是「地址在、内容对、没有野副本」。
    /// </summary>
    private static void AssetRoots()
    {
        Eq("roots.res", true, Directory.Exists(AppPaths.ResDir));
        Eq("roots.paths", true, Directory.Exists(AppPaths.PathListDir));
        Eq("roots.rsz", true, Directory.Exists(AppPaths.RszDir));
        Eq("roots.templates", true, Directory.Exists(AppPaths.PfbTemplateDir));
        Eq("roots.probe", true, Directory.Exists(AppPaths.ProbeDir));

        // 四个壳模板缺一个，NewAssetService 的兜底就整组失效（它要求四份齐）
        Eq("roots.templates-count", 4, Directory.GetFiles(AppPaths.PfbTemplateDir, "*.pfb").Length);

        // res/ 下不许再出现滑块副本：真数据源是 wwwroot/data/（嵌进 exe，走 WebAssets.Read），
        // res/*.json 那份没人该读，但 StylesBuilder 扫 res/*.json 时会把它们当候选——属「第二个读者」。
        Eq("roots.no-slider-copies", 0, Directory.GetFiles(AppPaths.ResDir, "*-sliders.json").Length);

        // 路径清单随包只带 .gz：27 MB 明文不该进仓库，也不该被 build 拷成第二份——
        // MSBuild 的 PreserveNewest 不删已移除的源文件，留下就会盖过 .gz、让解压路永远没人走。
        Eq("roots.no-plain-pathlist", false, File.Exists(Path.Combine(AppPaths.PathListDir, "dd2.list")));

        // wwwroot 不进输出目录（它是 EmbeddedResource），所以判据走 WebAssets，不看磁盘
        Eq("roots.wwwroot-data", true, WebAssets.Read("data/body-sliders.json") is { Length: > 0 });
    }

    // ---- 网页资源的开发期磁盘模式（Debug 构建的 --web-from-disk）------------------------------
    /// <summary>
    /// 磁盘上有就用磁盘上的、没有回落嵌入资源。这条只有 Debug 构建会打开；
    /// 回落是必须的：新增文件才算数，已有文件改名/删掉时页面不能整片白掉。
    /// </summary>
    private static void WebAssetsDiskMode()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dd2oe-web-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "ui"));
        try
        {
            // 默认写 UTF-8 无 BOM：读回来逐字比较才不会多出一个 \uFEFF
            File.WriteAllText(Path.Combine(dir, "ui", "zz-probe.css"), "disk-content");

            WebAssets.DiskRoot = dir;
            var disk = WebAssets.Read("ui/zz-probe.css");
            Eq("webassets.disk-override", "disk-content", disk == null ? null : Encoding.UTF8.GetString(disk));
            Eq("webassets.has-disk", true, WebAssets.Has("ui/zz-probe.css"));

            // 磁盘上没有的（但确实嵌进 exe）必须回落，否则开发模式下页面会少一整片样式
            var embedded = WebAssets.Read("ui/tokens.css");
            Check("webassets.disk-fallback", embedded is { Length: > 0 });
        }
        finally
        {
            WebAssets.DiskRoot = null;
            try { Directory.Delete(dir, true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    // ---- 随包 .gz 一份读法：内存读（路径清单）与解一次落盘（RSZ 类型库）----------------------
    /// <summary>
    /// 两条用法各守一遍：<see cref="BundledGz.OpenText"/> 不落盘、<see cref="BundledGz.EnsureExtracted"/>
    /// 只解一次且解完要复验。gz 由测试工程自己写（测试不受 A17 约束，能直接 new GZipStream）。
    /// </summary>
    private static void BundledGzTool()
    {
        // 每个用例一个临时目录：解压往同目录写临时文件，共用目录会互相干扰（.tmp 计数 / 内容覆盖）
        static void InTemp(string prefix, Action<string> body)
        {
            var dir = Path.Combine(Path.GetTempPath(), $"dd2oe-{prefix}-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { body(dir); }
            finally { try { Directory.Delete(dir, true); } catch { /* 清理失败不影响断言 */ } }
        }

        static void WriteGz(string path, string text)
        {
            using var fs = File.Create(path);
            using var gz = new GZipStream(fs, CompressionMode.Compress);
            var bytes = Encoding.UTF8.GetBytes(text);
            gz.Write(bytes, 0, bytes.Length);
        }

        static string Lines(string path)
        {
            using var reader = BundledGz.OpenText(path);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line) lines.Add(line);
            return string.Join("|", lines);
        }

        static int TempFiles(string dir) => Directory.GetFiles(dir, "*" + AtomicFile.TempSuffix).Length;

        // 1. .gz 走内存解压，逐行读回与原文相等
        InTemp("gz-text", dir =>
        {
            var gz = Path.Combine(dir, "dd2.list.gz");
            WriteGz(gz, "第一行\n第二行\n第三行");
            Eq("gz.text-roundtrip", "第一行|第二行|第三行", Lines(gz));
        });

        // 2. 非 .gz 走同一入口，当普通文本
        InTemp("gz-plain", dir =>
        {
            var plain = Path.Combine(dir, "dd2.list");
            File.WriteAllText(plain, "aaa\nbbb", new UTF8Encoding(false));
            Eq("gz.plain-text", "aaa|bbb", Lines(plain));
        });

        // 3. 目标不存在 → 解压落盘，目标可用，目录不留 .tmp
        InTemp("gz-once", dir =>
        {
            const string text = "{\"classes\":[]}";
            var gz = Path.Combine(dir, "t.json.gz");
            WriteGz(gz, text);
            var target = Path.Combine(dir, "t.json");

            var r = BundledGz.EnsureExtracted(gz, target, f => File.Exists(f));
            Check("gz.extract-once", r.Extracted && r.Ready, $"{r}");
            Eq("gz.extract-once-content", text, File.ReadAllText(target));
            Eq("gz.extract-no-temp", 0, TempFiles(dir));
        });

        // 4. 目标已可用 → 不重解，且不许覆盖已有内容
        InTemp("gz-reuse", dir =>
        {
            var gz = Path.Combine(dir, "t.json.gz");
            WriteGz(gz, "来自 gz 的内容");
            var target = Path.Combine(dir, "t.json");
            File.WriteAllText(target, "已存在的那份", new UTF8Encoding(false));

            var r = BundledGz.EnsureExtracted(gz, target, f => File.Exists(f));
            Check("gz.extract-reuse", !r.Extracted && r.Ready, $"{r}");
            Eq("gz.extract-reuse-kept", "已存在的那份", File.ReadAllText(target));
        });

        // 5. 目标在但不算可用（半截缓存）→ 重新解压并覆盖；「什么算可用」由调用方定义
        InTemp("gz-restale", dir =>
        {
            var big = new string('x', 4000);
            var gz = Path.Combine(dir, "t.json.gz");
            WriteGz(gz, big);
            var target = Path.Combine(dir, "t.json");
            File.WriteAllText(target, "半截", new UTF8Encoding(false));

            var r = BundledGz.EnsureExtracted(gz, target, f => File.Exists(f) && new FileInfo(f).Length > 1000);
            Check("gz.extract-restale", r.Extracted && r.Ready, $"{r}");
            Eq("gz.extract-restale-content", big, File.ReadAllText(target));
        });

        // 6. 坏 gz → 不抛、不伪造成功：目标没被建出来，也不留 .tmp
        InTemp("gz-corrupt", dir =>
        {
            var gz = Path.Combine(dir, "t.json.gz");
            File.WriteAllBytes(gz, [0x00, 0x01, 0x02, 0x03, 0x04]);
            var target = Path.Combine(dir, "t.json");

            var r = BundledGz.EnsureExtracted(gz, target, f => File.Exists(f));
            Check("gz.extract-corrupt", !r.Extracted && !r.Ready, $"{r}");
            Check("gz.extract-corrupt-no-target", !File.Exists(target));
            Eq("gz.extract-corrupt-no-temp", 0, TempFiles(dir));
        });
    }
}
