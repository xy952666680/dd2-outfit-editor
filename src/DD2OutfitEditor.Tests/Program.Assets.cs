using System.Globalization;
using System.Text;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 导入资产登记表：内容特征 + 注销 ----
    // 判据只有一条：**同内容必须同 fp、差一个字节必须不同**。
    // 出包比对、恢复校验、编号占用全都建立在它上面，它错一处上面三条一起失效。
    private static void AssetFingerprints()
    {
        var dir = Path.Combine(AppPaths.DataDir, "asset-test");
        Directory.CreateDirectory(dir);
        var a = Path.Combine(dir, "a.bin");
        var b = Path.Combine(dir, "b.bin");
        File.WriteAllBytes(a, [1, 2, 3, 4]);
        File.WriteAllBytes(b, [1, 2, 3, 4]);

        Eq("asset.fp.same", AssetRegistry.FingerprintOf(a), AssetRegistry.FingerprintOf(b));
        Eq("asset.fp.len", 64, AssetRegistry.FingerprintOf(a).Length);

        File.WriteAllBytes(b, [1, 2, 3, 5]);
        Check("asset.fp.diff", AssetRegistry.FingerprintOf(a) != AssetRegistry.FingerprintOf(b));
        Check("asset.fp.lowercase", AssetRegistry.FingerprintOf(a) == AssetRegistry.FingerprintOf(a).ToLowerInvariant());

        // 登记 → 落盘 → 重读 → 注销
        var id = StylesBuilder.HashName("pants_9001_lg_f");
        var name = "pants_9001_lg_f";
        Eq("asset.id.matches_name", StylesBuilder.HashName(name).ToString(CultureInfo.InvariantCulture),
            id.ToString(CultureInfo.InvariantCulture));

        var reg = new AssetRegistry();
        reg.Upsert(new AssetRecord(id, name, 9001, "pants", "lg", "F", AssetRegistry.FingerprintOf(a)));
        Eq("asset.registry.byId", name, reg.FindById(id)?.Name ?? "");
        Eq("asset.registry.byName", id.ToString(CultureInfo.InvariantCulture),
            reg.FindByName(name)?.Id.ToString(CultureInfo.InvariantCulture) ?? "");
        Check("asset.registry.persist", File.Exists(AssetRegistry.FilePath));

        var reloaded = new AssetRegistry();
        Eq("asset.registry.reload_byId", name, reloaded.FindById(id)?.Name ?? "");
        Eq("asset.registry.reload_fp", AssetRegistry.FingerprintOf(a), reloaded.FindById(id)?.Fp ?? "");

        Check("asset.registry.remove", reloaded.Remove(name));
        Eq("asset.registry.gone", "", new AssetRegistry().FindById(id)?.Name ?? "");
        Eq("asset.registry.gone_byname", "", new AssetRegistry().FindByName(name)?.Name ?? "");

        try { Directory.Delete(dir, true); } catch { /* 测试残留，尽力清理 */ }

        // ---- 皮肤壳：材质表名字 -> 壳里写死的真实 mdf2 路径 ----
        // 壳里那条路径是明文 UTF-16LE，正则取第一条即可（不碰 REE-Lib 类型库）。
        const string kitMdf = "Character/_kit/_equipment/helm/900/helm_900_m.mdf2";
        var body = Encoding.Unicode.GetBytes(kitMdf);
        var shellBytes = new byte[48 + body.Length + 8];       // 头 48 B（含 PFB\0）+ 明文 + 尾 8 B 0
        shellBytes[0] = (byte)'P'; shellBytes[1] = (byte)'F'; shellBytes[2] = (byte)'B'; shellBytes[3] = 0;
        body.CopyTo(shellBytes, 48);
        Eq("shell.mdf", kitMdf, PartShells.MdfPathInShell(shellBytes) ?? "(null)");

        // 分类只能从路径取：壳名在 36 个地方前缀 ≠ 目录，反过来 map/stex、mesh 下的同名文件也不是壳
        var isShell = PartShells.IsSkinShellPath(
            "natives/STM/AppSystem/CharaEdit/ch000/Parts/helm/skin/helm_900_m.pfb.18", out var shellName);
        var notFurMask = PartShells.IsSkinShellPath(
            "natives/STM/AppSystem/CharaEdit/ch000/Parts/furmask/map/stex/Helm_900_f.pfb.18", out _);
        var notMesh = PartShells.IsSkinShellPath(
            "natives/STM/AppSystem/CharaEdit/ch000/Parts/helm/mesh/helm_900_f.pfb.18", out _);
        Check("shell.name", isShell && shellName == "helm_900_m" && !notFurMask && !notMesh,
            $"isShell={isShell} name={shellName} furmask={notFurMask} mesh={notMesh}");

        // 同名冲突时 _kit 优先于 ch（正反两种顺序都要一样），两个都在 _kit 就保留第一个
        const string kitP = "natives/STM/Character/_kit/_equipment/helm/900/helm_900_m.mdf2.51";
        const string chP = "natives/STM/Character/ch/ch28_000/_equipment/helm/900/helm_900_m.mdf2.51";
        Check("shell.prefer-kit",
            PartShells.PreferKitOverCh(kitP, chP) == kitP &&
            PartShells.PreferKitOverCh(chP, kitP) == kitP &&
            PartShells.PreferKitOverCh(kitP, kitP) == kitP);
    }
}
