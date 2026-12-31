using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;
using System.IO.Compression;
using System.Text;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 链条：Chain1 以 ChainNodes.Count 为准，不按 group 末尾 _N 截断 ----------
    private static void Chains()
    {
        var bones = new[] { "Helmet_Feather_0", "Helmet_Feather_1", "Helmet_Feather_2", "Helmet_Feather_3", "Helmet_Feather_4" };
        var a = ChainReader.MapChain1Bones("Helmet_Feather_4", 5, bones);
        Check("chain1.feather5", a.matched && a.reason == null && a.bones.Length == 5 && a.bones[4] == "Helmet_Feather_4");

        var hoodBones = new[] { "L_Hood_Chain_0", "L_Hood_Chain_1", "L_Hood_Chain_2" };
        var b = ChainReader.MapChain1Bones("L_Hood_Chain_2", 3, hoodBones);
        Check("chain1.hood3", b.matched && b.bones[2] == "L_Hood_Chain_2");

        var c = ChainReader.MapChain1Bones("Helmet_Feather_4", 6, bones);
        Check("chain1.count_authority", !c.matched && c.reason != null);

        var unknown = ChainReader.Export("x", new byte[8], "x.chain", bones);
        Check("chain.unknown_magic", unknown.error == "unknown_magic" && unknown.groups.Length == 0);
    }

    // ---- 导出弹窗的行：每 (样式, 性别) 一行，男女分两条写（不合并）----
    private static void ExportRows()
    {
        ExportEntry Entry(string style, string gender, int number, string item) =>
            new(new StyleRow { Style = style, Gender = gender, Number = number, Item = item },
                new Dictionary<string, object?> { ["p"] = null });

        var both = new[] { Entry("pants_001_lg", "F", 1, "守卫下装"), Entry("pants_001_lg", "M", 1, "守卫下装") };
        var split = ExportGrouping.Build(both);
        Eq("exportRows.split.count", 2, split.Count);
        Eq("exportRows.split.keys", "pants_001_lg|F,pants_001_lg|M", string.Join(",", split.Select(r => r.Key)));
        Eq("exportRows.split.genders", "F,M", string.Join(",", split.Select(r => r.Genders[0])));
        Check("exportRows.split.singleEntry", split.All(r => r.Entries.Count == 1));
        Eq("exportRows.split.num", 1, split[0].Number);
        Check("exportRows.split.label", split[0].HasItem && split[0].Label == "守卫下装", split[0].Label);

        // 没有物品名：显示名退回样式名（编号只在分类内唯一，同号不同分类靠这一列分）
        var noItem = ExportGrouping.Build([Entry("Pants_3060", "F", 3060, "")]);
        Check("exportRows.noItem.label", !noItem[0].HasItem && noItem[0].Label == "Pants_3060", noItem[0].Label);
        Eq("exportRows.noItem.key", "Pants_3060|F", noItem[0].Key);

        Eq("exportRows.empty", 0, ExportGrouping.Build([]).Count);
    }

    // ---- 打包：目录结构 / modinfo CRLF / 只含差异 / 重名 _2 / 原子写不留 .part ----
    private static void Packing()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var row = new StyleRow { Style = "pants_523_wl_f", Category = "Pants", Gender = "F", Number = 523 };
            var diff = new Dictionary<string, object?>
            {
                ["p"] = new Dictionary<string, object?> { ["wl"] = new[] { "111" } },
            };
            var files = ExportService.BuildPackFiles([new ExportEntry(row, diff)]);
            var folder = ExportService.FolderOf(row);
            Eq("pack.folder", "Pants.523.F", folder);

            var ini = files.Single(f => f.path == "modinfo.ini");
            Check("pack.modinfoCrlf",
                ini.content.Contains("\r\nname=Pants.523.F\r\n", StringComparison.Ordinal) &&
                ini.content.EndsWith("\r\n", StringComparison.Ordinal),
                ini.content.Replace("\r\n", "\\r\\n"));

            var jsonPath = ExportService.JsonPathOf(row);
            Check("pack.jsonPath", jsonPath == "reframework/data/MeshModEnabler/database/pants/Female/pants_523_wl_f.json", jsonPath);

            var first = Packer.Pack(root, "MME_JSON_v1.0", files);
            Check("pack.ok", first.path != null && first.items == files.Count && File.Exists(first.path), first.error);
            Eq("pack.noPartLeft", 0, Directory.GetFiles(root, "*.part").Length);

            using (var zip = ZipFile.OpenRead(first.path!))
            {
                var names = zip.Entries.Select(e => e.FullName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                Check("pack.entryPaths", names.Length == 2 &&
                    names[0] == folder + "/modinfo.ini" &&
                    names[1] == folder + "/" + jsonPath,
                    string.Join(" | ", names));

                var json = new StreamReader(zip.GetEntry(folder + "/" + jsonPath)!.Open()).ReadToEnd();
                Check("pack.jsonOnlyDiff", json.Contains("\"wl\"", StringComparison.Ordinal) && !json.Contains("\r\n", StringComparison.Ordinal));
            }

            var second = Packer.Pack(root, "MME_JSON_v1.0", files);
            Eq("pack.dupSuffix", "MME_JSON_v1.0_2.zip", Path.GetFileName(second.path));

            Eq("pack.empty", "nothing_to_pack", Packer.Pack(root, "x", []).error);
            Eq("pack.missingDir", "mods_dir_not_found", Packer.Pack(Path.Combine(root, "nope"), "x", files).error);

            // 坏条目名要早退且不留 .tmp（校验在建临时文件之前）
            var badDir = Path.Combine(root, "bad");
            Directory.CreateDirectory(badDir);
            var bad = Packer.Pack(badDir, "Bad", [new PackFile("", "../evil.txt", "x")]);
            Eq("pack.badEntry", "bad_entry_name", bad.error ?? "(null)");
            Eq("pack.badEntry.noTemp", 0, Directory.GetFiles(badDir).Length);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* 临时目录清理失败不算用例失败 */ }
        }
    }

    // ---- 单条导出：JSON 文本与落盘一致，原子写不留 .tmp ----
    private static void ExportJson()
    {
        var root2 = Path.Combine(Path.GetTempPath(), "dd2-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root2);
        try
        {
            var row = new StyleRow { Style = "pants_523_wl_f", Category = "Pants", Gender = "F", Number = 523 };
            var diff = new Dictionary<string, object?> { ["p"] = new Dictionary<string, object?> { ["wl"] = new[] { "111" } } };
            var entry = new ExportEntry(row, diff);

            var text = ExportService.JsonTextOf(entry);
            var target = Path.Combine(root2, "sub", ExportService.DefaultJsonName(row));
            var written = ExportService.SaveJsonTo(target, entry);

            Eq("json.path", target, written);
            Check("json.exists", File.Exists(target));
            Eq("json.content", text, File.ReadAllText(target));
            Eq("json.noTmp", 0, Directory.GetFiles(root2, "*.tmp", SearchOption.AllDirectories).Length);
            Check("json.lf", !text.Contains("\r\n", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(root2, true); } catch { /* 同上 */ }
        }
    }

    /// <summary>
    /// 新增资产：名字解析 / 编号挑空 / 壳重建（用模板自己的路径重建必须逐字节相同）。
    /// 壳的布局是实测结论：0x30 是 RSZ 偏移、0x60 起是 UTF-16 路径，只有这个偏移随路径长度变。
    /// </summary>
    private static void NewAssets()
    {
        Check("name.parse.pants",
            NewAssetService.TryParse("pants_931_wl_f", out var c1, out var n1, out var p1, out var g1)
            && c1 == "pants" && n1 == 931 && p1 == "wl" && g1 == "f",
            $"{c1}/{n1}/{p1}/{g1}");
        Check("name.parse.5digit",
            NewAssetService.TryParse("pants_10001_wl_f", out _, out var n2, out _, out _) && n2 == 10001,
            n2.ToString());
        Check("name.parse.helm",
            NewAssetService.TryParse("helm_003_f", out var c3, out _, out var p3, out _) && c3 == "helm" && p3 == null,
            $"{c3}/{p3}");
        Check("name.reject.missing-part", !NewAssetService.TryParse("pants_001_f", out _, out _, out _, out _));
        Check("name.reject.unknown-category", !NewAssetService.TryParse("weapon_001_f", out _, out _, out _, out _, out _));

        // 兽人形态是独立的一套，_beast 必须原样保留在名字里
        Check("name.parse.beast",
            NewAssetService.TryParse("helm_900_f_beast", out var cb, out var nb, out var pb, out var gb, out var bb)
            && cb == "helm" && nb == 900 && pb == null && gb == "f" && bb,
            $"{cb}/{nb}/{pb}/{gb}/{bb}");
        Eq("name.compose.beast", "helm_931_f_beast", NewAssetService.Compose("helm", 931, null, "f", true));

        Eq("name.compose.pants", "pants_931_wl_f", NewAssetService.Compose("pants", 931, "wl", "f"));
        Eq("name.compose.helm", "helm_003_f", NewAssetService.Compose("helm", 3, null, "f"));

        var taken = new[] { "pants_900_wl_f", "pants_901_wl_f" };
        Eq("name.free-number", 902, NewAssetService.NextFreeNumber("pants", "wl", "f", taken, 900));
        // 四位数是常态（9000 起）：壳由 REE-Lib 重新序列化，名字多长都合法
        var auto = NewAssetService.NextFreeNumber("pants", "wl", "f", ["pants_001_wl_f"]);
        var autoName = NewAssetService.Compose("pants", auto, "wl", "f");
        Eq("name.auto-start", "pants_9000_wl_f", autoName);

        var tpl = FindTemplate("mesh");
        Check("pfb.template.found", tpl != null);
        if (tpl != null)
        {
            var original = PfbBuilder.ReadPayload(tpl);
            Check("pfb.payload.read", original == "Character/_kit/_equipment/tops/777/tops_777_wb_m.mesh", original);
            var again = PfbBuilder.Rebuild(tpl, original!);
            Eq("pfb.rebuild.payload2", original, PfbBuilder.ReadPayload(again));
            // dataOffset 必须正好指着 RSZ 块（壳由 REE-Lib 整份重写，偏移由它算，不再固定 0x60）
            var dataOffset = (int)BitConverter.ToUInt64(again, 0x30);
            Eq("pfb.rebuild.offset",
                BitConverter.ToString(again, dataOffset, 4),
                BitConverter.ToString("RSZ\0"u8.ToArray()));
        }

        // 壳里的 Name / 资源字段由 REE-Lib 整份重写（类型库 = 内置 res/rsz/rsz_template.json.gz → data/ 缓存）。
        Check("pfb.rsz-library", PfbBuilder.HasRszLibrary, "找不到 REE-Lib 类型库（res/rsz/rsz_template.json.gz）");

        // 类型库随包带一份（res/rsz/rsz_template.json.gz，首次用到时解到 data/）：内置那份必须
        // 能真解析一个样壳，否则 pfb 壳会重打成坏的。
        var libPath = PfbBuilder.TemplatePath;
        Check("rsz.library.local", libPath != null && PfbBuilder.LooksValid(libPath), libPath ?? "null");
        Check("rsz.library.sample-shell", libPath != null && PfbBuilder.ParsesSampleShell(libPath));
        Check("rsz.library.reject-missing", !PfbBuilder.LooksValid(Path.Combine(AppPaths.DataDir, "no-such-lib.json")));
        var gameDir = Environment.GetEnvironmentVariable("DD2_GAME_DIR");
        if (string.IsNullOrWhiteSpace(gameDir)) gameDir = @"D:\Games\steamapps\common\Dragons Dogma 2";
        var gamePfb = Path.Combine(gameDir,
            "natives", "STM", "AppSystem", "CharaEdit", "ch000", "Parts", "pants", "wl", "mesh",
            "pants_001_wl_f.pfb.18");
        if (!PfbBuilder.HasRszLibrary || !File.Exists(gamePfb))
        {
            Skip("pfb.rsz.rebuild", $"本机没有游戏样壳（设 DD2_GAME_DIR 指向游戏目录后跑）：{gamePfb}");
        }
        else
        {
            var vanilla = File.ReadAllBytes(gamePfb);
            const string longer2 = "Character/_kit/_equipment/pants/10001/pants_10001_wl_f.mesh";
            var built2 = PfbBuilder.Rebuild(vanilla, longer2);
            Eq("pfb.rsz.payload", longer2, PfbBuilder.ReadPayload(built2));
            var names = PfbBuilder.ReadNames(built2);
            Check("pfb.rsz.names", names != null && names.Value.Name == "pants_10001_wl_f"
                && names.Value.Path == longer2, names?.ToString() ?? "null");
            Check("pfb.rsz.grows", built2.Length > vanilla.Length, $"{built2.Length} vs {vanilla.Length}");
        }

        // 包结构：没有根条目、没有 AddonFor —— 每条 modinfo.ini 都带 NameAsBundle=<MOD名>（FMM 按它归成 bundle）
        var itemIni = FmmBundle.ModInfoText("001 pants_931_wl_f", "MyMod", "x");
        Check("bundle.modinfo.name", itemIni.Contains("Name=001 pants_931_wl_f", StringComparison.Ordinal));
        Check("bundle.modinfo.nameasbundle", itemIni.Contains("NameAsBundle=MyMod", StringComparison.Ordinal));
        Check("bundle.modinfo.no-addonfor", !itemIni.Contains("AddonFor", StringComparison.Ordinal));

        // 整包结构：一层开关项（模型项自带松散资产），没有 DD2OE 根文件夹
        var item = new FmmBundle.BundleItem(931, "pants_931_wl_f", "pants_931_wl_f", "d",
            [("natives/STM/Character/_kit/_equipment/pants/931/pants_931_wl_f.mesh.260421070", new byte[] { 1, 2, 3 })]);
        var bundle = FmmBundle.Build([], [item], "MyMod");
        var entries = bundle.Select(Packed).ToList();
        Check("bundle.no-root-folder",
            !entries.Any(e => e.StartsWith(FmmBundle.DefaultName + "/", StringComparison.Ordinal)),
            string.Join(" | ", entries));
        Check("bundle.assets-group", entries.Contains(FmmBundle.LabelFolder(false) + "/modinfo.ini"), string.Join(" | ", entries));
        Check("bundle.assets-item", entries.Contains(FmmBundle.ItemFolder(false, "pants_931_wl_f") + "/modinfo.ini"), string.Join(" | ", entries));
        Check("bundle.group-nameasbundle",
            FmmBundle.ModInfoText(FmmBundle.AssetsTitle, "MyMod", "x").Contains("NameAsBundle=MyMod", StringComparison.Ordinal) &&
            FmmBundle.ModInfoText(FmmBundle.ScriptsTitle, "MyMod", "x").Contains("NameAsBundle=MyMod", StringComparison.Ordinal));

        // 两个分支同时在：脚本组在前、资产组在后，条目都摊在 zip 顶层（层级靠 NameAsBundle）
        var scriptItem = new FmmBundle.BundleItem(1, "Pants.001.F", "[001] Pants_001 F", "3 field(s) changed",
            [("reframework/data/MeshModEnabler/database/pants/Female/Pants_001.json", new byte[] { 7 })]);
        var both = FmmBundle.Build([scriptItem], [item], "MyMod").Select(Packed).ToList();
        Check("bundle.scripts-first",
            both.IndexOf(FmmBundle.ItemFolder(true, "[001] Pants_001 F") + "/modinfo.ini") <
            both.IndexOf(FmmBundle.ItemFolder(false, "pants_931_wl_f") + "/modinfo.ini"),
            string.Join(" | ", both));
        Check("bundle.scripts-item", both.Contains(FmmBundle.ItemFolder(true, "[001] Pants_001 F") + "/modinfo.ini"), string.Join(" | ", both));
        Check("bundle.assets-after-scripts",
            both.IndexOf(FmmBundle.LabelFolder(true) + "/modinfo.ini") < both.IndexOf(FmmBundle.LabelFolder(false) + "/modinfo.ini"),
            string.Join(" | ", both));
        // 每条 modinfo.ini（标签 + 条目）都带 NameAsBundle=<MOD名>、都不带 AddonFor
        var bothFiles = FmmBundle.Build([scriptItem], [item], "MyMod");
        var scriptIni = bothFiles.First(f => f.folder == FmmBundle.ItemFolder(true, "[001] Pants_001 F") && f.path == "modinfo.ini");
        var labelIni = bothFiles.First(f => f.folder == FmmBundle.LabelFolder(true) && f.path == "modinfo.ini");
        Check("bundle.all-nameasbundle",
            bothFiles.Where(f => f.path == "modinfo.ini")
                .All(f => Encoding.UTF8.GetString(f.content).Contains("NameAsBundle=MyMod", StringComparison.Ordinal)) &&
            bothFiles.Where(f => f.path == "modinfo.ini")
                .All(f => !Encoding.UTF8.GetString(f.content).Contains("AddonFor", StringComparison.Ordinal)) &&
            Encoding.UTF8.GetString(scriptIni.content).Contains("Name=" + FmmBundle.ItemName(true, "[001] Pants_001 F"), StringComparison.Ordinal) &&
            Encoding.UTF8.GetString(labelIni.content).Contains("Name=" + FmmBundle.ScriptsFolder, StringComparison.Ordinal),
            scriptIni.folder);
        Check("bundle.scripts-json", both.Contains(
            FmmBundle.ItemFolder(true, "[001] Pants_001 F") + "/reframework/data/MeshModEnabler/database/pants/Female/Pants_001.json"));
        // zip 里只有一层文件夹：Scripts / Assets / <序号-条目>（四条 modinfo.ini，没有根条目那份）
        Check("bundle.one-level",
            both.Count(p => p.EndsWith("modinfo.ini", StringComparison.Ordinal)) == 4 &&
            both.Where(p => p.EndsWith("modinfo.ini", StringComparison.Ordinal))
                .All(p => p.Split('/').Length == 2) &&
            both.Contains(FmmBundle.ItemFolder(true, "[001] Pants_001 F") + "/modinfo.ini") &&
            both.Contains(FmmBundle.ItemFolder(false, "pants_931_wl_f") + "/modinfo.ini"),
            string.Join(";", both));

        // 组内按编号（不是按字符串）：3500 必须排在 001 之后
        var scriptLate = new FmmBundle.BundleItem(3500, "Tops.3500.F", "[3500] Tops_3500 F", "d", []);
        var ordered = FmmBundle.Build([scriptLate, scriptItem], [item], "MyMod").Select(Packed).ToList();
        Check("bundle.order-by-number",
            ordered.IndexOf(FmmBundle.ItemFolder(true, "[001] Pants_001 F") + "/modinfo.ini") <
            ordered.IndexOf(FmmBundle.ItemFolder(true, "[3500] Tops_3500 F") + "/modinfo.ini"),
            string.Join(" | ", ordered));

        // 导出的包要纯英文：所有 modinfo.ini 必须是 ASCII（FMM 对非 ASCII 路径/名称不友好）
        var allModInfo = FmmBundle.Build([scriptItem, scriptLate], [item], "MyMod")
            .Where(f => f.path.EndsWith("modinfo.ini", StringComparison.Ordinal));
        Check("bundle.modinfo-ascii", allModInfo.All(f => f.content.All(b => b < 128)));

        // 新导入的网格：候选里必须出现，且 id 能由名字算出来——
        // 少了任一条，用户在字段面板里选了它也会被写回 "0"（= 不穿），表现就是「选不了」。
        var emptyPayload = new StylesBuilder.DataPayload([], new(), [], new(), null);
        var imported = MeshCatalog.FromPayload(emptyPayload, ["tops_9000_am_f"]);
        Check("mesh.imported-candidate", imported.Candidates("am", "F", "Tops").Contains("tops_9000_am_f"));
        Check("mesh.imported-id", StylesBuilder.HashName("tops_9000_am_f") == NewAssetService.IdOf("tops_9000_am_f"));

        // 导出只带用到的资产：差异里出现过的 id 才算「用到」
        var usedIds = ExportService.UsedIds(
        [
            new ExportEntry(null!, new Dictionary<string, object?> { ["_WlMeshID"] = "1234", ["_WlSkinID"] = 5678u }),
        ]);
        Check("export.used-ids", usedIds.Contains("1234") && usedIds.Contains("5678") && usedIds.Count == 2,
            string.Join(",", usedIds));

        // 差异里的值是名字（不是哈希）：SelectUsed 必须按名字/材质名认得出来
        var usedNames = ExportService.UsedIds(
            [new ExportEntry(null!, new Dictionary<string, object?> { ["_WlMeshID"] = "pants_9004_wl_f", ["_WlSkinID"] = "pants_909_wl_m_00" })]);
        var assetA = new NewAssetManifest("pants_9004_wl_f", 3524193361, "pants", "wl", "f", 9004,
            "pants_909_wl_m_00", null, []);
        var assetB = new NewAssetManifest("pants_9005_wl_f", 3594278566, "pants", "wl", "f", 9005,
            "pants_909_wl_m_00", null, []);
        var assetC = new NewAssetManifest("pants_9006_wl_f", 1127163679, "pants", "wl", "f", 9006,
            "tops_850_am_m", null, []);
        var picked = NewAssetState.SelectUsed([assetA, assetB, assetC], usedNames);
        Check("export.pick-used", picked.Count == 1 && picked[0].Name == "pants_9004_wl_f",
            string.Join(",", picked.Select(p => p.Name)));

        // 新网格：SkinID 必须跟 MeshID 对齐（官方示例的规则），原版网格不动
        var aligned = NewAssetState.AlignSkinIds(
            new Dictionary<string, object?>
            {
                ["_WlMeshID"] = "pants_9004_wl_f",
                ["_WlSkinID"] = "pants_909_wl_m_00",
                ["_LgMeshID"] = "3123540899",
            },
            new Dictionary<string, NewAssetManifest>
            {
                ["pants_9004_wl_f"] = new("pants_9004_wl_f", 3524193361, "pants", "wl", "f", 9004,
                    "pants_909_wl_m_00", null, [], [0, 1, 2]),
            });
        Check("export.align-skin",
            Equals(aligned["_WlSkinID"], 3524193361u) && Equals(aligned["_WlMeshID"], 3524193361u)
            && Equals(aligned["_LgMeshID"], "3123540899") && !aligned.ContainsKey("_WlPartsEnable")
            && !aligned.ContainsKey("_LgSkinID"),
            $"{aligned["_WlSkinID"]}|{aligned.ContainsKey("_LgSkinID")}");
        // 用户自己调过掩码就不许被 ALL 覆盖
        var alignedMask = NewAssetState.AlignSkinIds(
            new Dictionary<string, object?>
            {
                ["_WlMeshID"] = "pants_9004_wl_f",
                ["_WlPartsEnable"] = "0x401",
            },
            new Dictionary<string, NewAssetManifest>
            {
                ["pants_9004_wl_f"] = new("pants_9004_wl_f", 3524193361, "pants", "wl", "f", 9004,
                    "pants_909_wl_m_00", null, []),
            });
        Check("export.keep-user-mask", Equals(alignedMask["_WlPartsEnable"], "0x401"),
            Convert.ToString(alignedMask["_WlPartsEnable"]));

        var alignedJson = ExportService.SerializeDiff(aligned);
        Check("export.no-orphan-cloth",
            Equals(aligned["_WlUseChain"], false) && Equals(aligned["_WlUseGpuCloth"], false),
            $"{aligned["_WlUseChain"]}/{aligned["_WlUseGpuCloth"]}");
        Check("export.align-json",
            alignedJson.Contains("\"_WlSkinID\": 3524193361", StringComparison.Ordinal)
            && !alignedJson.Contains("\"3524193361\"", StringComparison.Ordinal),
            alignedJson.Replace("\n", " "));

        Check("bundle.item-payload", entries.Contains(
            FmmBundle.ItemFolder(false, "pants_931_wl_f") + "/natives/STM/Character/_kit/_equipment/pants/931/pants_931_wl_f.mesh.260421070"));
        Check("bundle.empty", FmmBundle.Build([], []).Count == 0);

        // 包名校验：只许英文/数字/空格/_.-；不合法不替用户改（界面给提示 + 禁用导出，导出入口拦 bad_mod_name）；
        // NormalizeName 只 trim、空回落默认名
        Check("bundle.name.valid", FmmBundle.IsValidName("my mod_-1.a") && FmmBundle.IsValidName(FmmBundle.DefaultName));
        Check("bundle.name.invalid",
            !FmmBundle.IsValidName("我的MOD") && !FmmBundle.IsValidName("a b!") && !FmmBundle.IsValidName("   "));
        Eq("bundle.name.trim", "我的MOD", FmmBundle.NormalizeName("  我的MOD  "));
        Eq("bundle.name.fallback", FmmBundle.DefaultName, FmmBundle.NormalizeName("   "));

        // 落盘清单：序列化 → 反序列化必须原样回来（data/imports/<名字>/asset.json 就是这份）
        var manifest = new DD2OutfitEditor.Web.NewAssetManifest(
            "pants_931_wl_f", 4097368269, "pants", "wl", "f", 931, "pants_900_wl_m", null,
            ["natives/a.mesh", "reframework/data/MeshModEnabler/prefabs/PantsWl/pants_931_wl_f.json"]);
        var manifestJson = System.Text.Json.JsonSerializer.Serialize(
            manifest, DD2OutfitEditor.Web.NewAssetManifest.Json);
        var manifestBack = System.Text.Json.JsonSerializer.Deserialize<DD2OutfitEditor.Web.NewAssetManifest>(
            manifestJson, DD2OutfitEditor.Web.NewAssetManifest.Json);
        Check("manifest.roundtrip",
            manifestBack != null && manifestBack.Name == manifest.Name && manifestBack.Id == manifest.Id
            && manifestBack.Number == 931 && manifestBack.Files.Count == 2, manifestJson);

        // 跨槽（把上衣件写进裤子槽）：槽位键 → 部位段、分类归一、同槽判定、目标槽位的新名字
        var spWlOk = NewAssetService.TrySlotPart("_WlMeshID", out var spWl);
        var spWbSubOk = NewAssetService.TrySlotPart("_WbSubMeshID", out var spWbSub);
        var spLgSubOk = NewAssetService.TrySlotPart("_LgSubMeshID", out var spLgSub);
        var spNoneOk = NewAssetService.TrySlotPart("_MeshID", out var spNone);
        var spSubNoneOk = NewAssetService.TrySlotPart("_SubMeshID", out var spSubNone);
        Check("retarget.slot-part",
            spWlOk && spWl == "wl" && spWbSubOk && spWbSub == "wb" && spLgSubOk && spLgSub == "lg" &&
            spNoneOk && spNone == null && spSubNoneOk && spSubNone == null &&
            !NewAssetService.TrySlotPart("_WlSkinID", out _) &&
            !NewAssetService.TrySlotPart("_WlPartsEnable", out _),
            $"{spWlOk}|{spWl}|{spWbSubOk}|{spWbSub}|{spLgSubOk}|{spLgSub}|{spNoneOk}|{spSubNoneOk}");
        Eq("retarget.category", "pants", NewAssetService.AssetCategoryOf("Pants"));
        Eq("retarget.category.helm", "helm", NewAssetService.AssetCategoryOf("Helm"));
        Check("retarget.category.bad", NewAssetService.AssetCategoryOf("Weapon") == null);
        Check("retarget.same-slot",
            NewAssetService.SameSlot("pants", "wl", "pants", "wl") &&
            NewAssetService.SameSlot("tops", "wb", "tops", "wb") &&
            !NewAssetService.SameSlot("tops", "wb", "pants", "wl") &&
            !NewAssetService.SameSlot("pants", "wl", "pants", "lg"));
        Eq("retarget.catalog-key", "PantsWl", NewAssetService.CatalogKeyOf("Pants", "wl"));
        Eq("retarget.name", "pants_9001_wl_f",
            NewAssetService.RetargetName("tops_9000_wb_f", "pants", "wl", ["pants_9000_wl_f"]) ?? "null");
        Eq("retarget.name.beast", "tops_9002_wb_f_beast",
            NewAssetService.RetargetName("pants_9005_wl_f_beast", "tops", "wb",
                ["tops_9000_wb_f_beast", "tops_9001_wb_f_beast"]) ?? "null");
        Check("retarget.name.bad-part", NewAssetService.RetargetName("tops_9000_wb_f", "pants", null, []) == null);

        // 跨槽生成标记：Kind=cross-slot（+From）才进网格管理「跨槽网格列表」那一段；导入库原件没有这两个字段
        var autoManifest = manifest with { Kind = NewAssetState.KindCrossSlot, From = "tops_9000_wb_f" };
        var autoJson = System.Text.Json.JsonSerializer.Serialize(autoManifest, DD2OutfitEditor.Web.NewAssetManifest.Json);
        var autoBack = System.Text.Json.JsonSerializer.Deserialize<DD2OutfitEditor.Web.NewAssetManifest>(
            autoJson, DD2OutfitEditor.Web.NewAssetManifest.Json);
        Check("retarget.manifest-auto",
            autoManifest.IsCrossSlot && autoBack != null && autoBack.IsCrossSlot && autoBack.From == "tops_9000_wb_f",
            autoJson);
        Check("retarget.manifest-manual",
            manifest.IsImport && !manifestJson.Contains("\"Kind\"", StringComparison.Ordinal) &&
            !manifestJson.Contains("\"From\"", StringComparison.Ordinal), manifestJson);

        // MOD 包解析：同一位置 N 份变体要并排落进同一组，包名取 NameAsBundle
        var pkgDir = Path.Combine(Path.GetTempPath(), "dd2oe-pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pkgDir);
        try
        {
            var zipPath = Path.Combine(pkgDir, "pkg.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                void Add(string name, string text)
                {
                    var e = zip.CreateEntry(name);
                    using var w = new StreamWriter(e.Open());
                    w.Write(text);
                }
                const string pantsMesh = "natives/stm/character/_kit/_equipment/pants/900/pants_900_wl_f.mesh.260421070";
                Add("ver-r/modinfo.ini", "Name=legWear 01\nNameAsBundle=Ver.R Test\n");
                Add("ver-r/" + pantsMesh, "x");
                Add("ver-r/natives/stm/character/_kit/_equipment/pants/900/pants_900_wl_f.mdf2.51", "x");
                Add("ver-r2/" + pantsMesh, "x");
                Add("ver-r3/natives/stm/character/_kit/_equipment/tops/003/tops_003_bd_f.mesh.260421070", "x");
            }

            var pkg = ModPackageReader.Read(zipPath);
            Check("pkg.no-error", pkg.Error == null, pkg.Error);
            Eq("pkg.name", "Ver.R Test", pkg.Name);
            Eq("pkg.items", 3, pkg.ItemCount);
            var pants = pkg.Parts.FirstOrDefault(p => p.Category == "pants" && p.Part == "wl");
            Check("pkg.pants-group", pants != null && pants.Items.Count == 2, pants?.Items.Count.ToString());
            Eq("pkg.variant-sources", 2,
                pants?.Items.Select(i => i.Source).Distinct(StringComparer.Ordinal).Count() ?? -1);
            Check("pkg.mdf-paired", pants?.Items.FirstOrDefault()?.MdfEntry != null);

            // 解压护栏（S2）：条目数 / 总大小 / modinfo 读取量 / 单条目解压上限
            Eq("pkg.limit.entries", "package_too_large",
                ModPackageReader.Read(zipPath, new ModPackageLimits(MaxEntries: 2)).Error ?? "(null)");
            Eq("pkg.limit.total", "package_too_large",
                ModPackageReader.Read(zipPath, new ModPackageLimits(MaxTotalBytes: 2)).Error ?? "(null)");
            var capped = ModPackageReader.Read(zipPath, new ModPackageLimits(MaxModInfoBytes: 4));
            Check("pkg.limit.modinfoCapped", capped.Error == null && capped.Name == "pkg", $"{capped.Error}|{capped.Name}");
            var extractDir = Path.Combine(pkgDir, "extract");
            var pantsMeshEntry = pants!.Items[0].MeshEntry;
            Check("pkg.extract.limitRefused",
                ModPackageReader.Extract(zipPath, pantsMeshEntry, extractDir, new ModPackageLimits(MaxEntryBytes: 0)) == null &&
                !Directory.Exists(extractDir));
            var extracted = ModPackageReader.Extract(zipPath, pantsMeshEntry, extractDir);
            Check("pkg.extract.ok", extracted != null && File.Exists(extracted), extracted ?? "null");
        }
        finally
        {
            try { Directory.Delete(pkgDir, true); } catch { /* 清理失败不影响断言 */ }
        }

        // 真打一次 zip，再读回来核对条目名
        var dir = Path.Combine(Path.GetTempPath(), "dd2oe-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var packed = Packer.PackBinary(dir, "DD2OE-test", FmmBundle.Build([], [item], "DD2OE-test"));
            Check("pack.ok", packed.error == null && packed.path != null, packed.error);
            Check("pack.zip-name", packed.path != null && Path.GetFileName(packed.path) == "DD2OE-test.zip", packed.path ?? "null");
            if (packed.path != null)
            {
                using var zip = ZipFile.OpenRead(packed.path);
                var names = zip.Entries.Select(e => e.FullName).ToList();
                Check("pack.has-asset", names.Contains(FmmBundle.ItemFolder(false, "pants_931_wl_f") + "/modinfo.ini"), string.Join(";", names));
                var payload = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("pants_931_wl_f.mesh.260421070", StringComparison.Ordinal));
                Check("pack.payload-bytes", payload != null && payload.Length == 3);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static string Packed(PackBinFile f) => string.IsNullOrEmpty(f.folder) ? f.path : f.folder + "/" + f.path;
}
