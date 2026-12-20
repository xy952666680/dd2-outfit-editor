using System.Buffers.Binary;
using System.Text;
using ReeLib;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 从游戏自己的 `.pfb` 生成新壳。结构（用 REE-Lib 解析出来的真实类型，不是猜的）：
/// <code>
/// 0x00..  固定头（"PFB\0" + 计数 + 偏移），0x30 = RSZ 块起点
/// 0x60    路径（UTF-16LE）+ 0x0000（= ResourceInfo.Path）
/// 之后    RSZ：via.GameObject(Name) + via.Transform + app.PartSwap*Holder(资源字段)
/// </code>
/// 手抠字节改字符串会破坏 RSZ 字符串表（游戏加载即崩，实测），所以整份交给 REE-Lib 重写：
/// 改字段 → <see cref="ReeLib.OtherFiles.BaseFile.WriteTo(ReeLib.FileHandler)"/>（头部 + info 表 +
/// userdata + RSZ 一起重写成一份完整 pfb）→ 再用新 parser 读回来验一遍。
///
/// 两个坑（都是实测踩出来的，别改回去）：
/// 1. 类型库必须是「与游戏 pfb 的类 crc 对得上」的那份。读
///    <c>%APPDATA%\REE-Lib</c> 下 REE-Content-Editor 维护的那份会抛
///    <c>charCount N too large</c>（via.Transform crc 0x4FEDEDA7 vs 文件 0x239D8ECD）。
///    所以类型库**随包带一份**（`res/rsz/rsz_template.json.gz`），首次用到时解到 `data/`，
///    不联网、不读 CC 那份。
/// 2. 不能只写 RSZ 块再和旧头部拼起来——那样产物 info 表是旧的，读回来直接报
///    <c>Stream length must be non-negative</c>。必须 <c>WriteTo</c> 整份重写。
/// </summary>
public static class PfbBuilder
{
    /// <summary>路径串起点（ReadPayload 用；写入由 REE-Lib 自己算）。</summary>
    private const int PathOffset = 0x60;

    /// <summary>内置类型库（49 MB 的 json 压成 ~6 MB 随 exe 发）。</summary>
    private const string BuiltinLibraryName = "rsz_template.json.gz";

    /// <summary>类型库 json 小于这个就当坏的（真实的那份 49 MB）。</summary>
    private const long MinLibraryBytes = 20_000_000;

    private static readonly object Gate = new();
    private static RszParser? _parser;
    private static bool _tried;

    /// <summary>
    /// 类型库路径：`data/rsz_template.json` 已解好就用它，否则从内置 `res/rsz/*.gz` 解出来。
    /// 都没有就 null（调用方必须报错，不许出坏包）。
    /// </summary>
    public static string? TemplatePath
    {
        get
        {
            var cache = Path.Combine(AppPaths.DataDir, "rsz_template.json");
            var gz = Path.Combine(AppPaths.RszDir, BuiltinLibraryName);
            var r = BundledGz.EnsureExtracted(gz, cache, LooksValid);
            if (r.Extracted) AppPaths.Log($"pfb rsz: 内置类型库已解出 {new FileInfo(cache).Length / 1024 / 1024} MB");
            return r.Ready ? cache : null;
        }
    }

    /// <summary>类型库在不在（不在就没法重打壳，调用方必须报错而不是出一个坏包）。</summary>
    public static bool HasRszLibrary => Parser != null;

    /// <summary>
    /// 公用一份类型库（49 MB JSON，加载一次就够）。给「读游戏侧的 RSZ 数据」用（`NpcTable`），
    /// 只读，别在这里改任何状态。
    /// </summary>
    public static RszParser? SharedParser => Parser;

    private static RszParser? Parser
    {
        get
        {
            lock (Gate)
            {
                if (_tried) return _parser;
                _tried = true;
                var path = TemplatePath;
                if (path == null)
                {
                    AppPaths.Log("pfb rsz: 找不到类型库（res/rsz/rsz_template.json.gz 或 data/rsz_template.json）");
                    return null;
                }
                try
                {
                    _parser = new RszParser(path);
                    AppPaths.Log("pfb rsz: 类型库 " + path);
                }
                catch (Exception e)
                {
                    AppPaths.Log($"pfb rsz: 类型库加载失败（{e.GetType().Name}: {e.Message}）");
                    _parser = null;
                }
                return _parser;
            }
        }
    }

    /// <summary>
    /// 把模板壳里的资源路径换成 <paramref name="payload"/>
    /// （不带版本后缀，例如 <c>Character/_kit/_equipment/pants/931/pants_931_wl_f.mesh</c>）。
    /// 失败抛 <see cref="InvalidOperationException"/>——绝不返回「只换了头部」的壳。
    /// </summary>
    public static byte[] Rebuild(byte[] template, string payload)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (string.IsNullOrWhiteSpace(payload)) throw new ArgumentException("payload 不能为空", nameof(payload));
        var parser = Parser ?? throw new InvalidOperationException("没有可用的 REE-Lib 类型库（res/rsz/rsz_template.json.gz），无法重打 pfb 壳");
        if (template.AsSpan().IndexOf("RSZ\0"u8) < 0) throw new InvalidOperationException("壳模板里找不到 RSZ 块");

        return Build(parser, template, payload);
    }

    /// <summary>真正的重打：改字段 → 整份重写 → 读回自证。失败一律抛。</summary>
    private static byte[] Build(RszParser parser, byte[] template, string payload)
    {
        var name = Path.GetFileNameWithoutExtension(payload);
        try
        {
            using var src = new MemoryStream(template, writable: false);
            using var fh = new FileHandler(src, "template.pfb") { FileVersion = 18 };
            var pfb = new PfbFile(new RszFileOption(GameName.dd2, parser), fh);
            if (!pfb.Read()) throw new InvalidOperationException("REE-Lib 读不了这份壳模板");

            // 1) via.GameObject.Name
            var gameObject = pfb.RSZ.InstanceList.FirstOrDefault(i => i.RszClass?.name == "via.GameObject")
                ?? throw new InvalidOperationException("壳模板里没有 via.GameObject");
            gameObject.Values[0] = name;

            // 2) 资源字段按类型找、不按名字猜：
            //   mesh  → app.PartSwapMeshHolder._Mesh
            //   skin  → app.PartSwapMaterialHolder._Material
            //   clsp  → app.PartSwapCollisionShapePresetHolder._CollisionShapePresetAsset
            var touched = 0;
            foreach (var inst in pfb.RSZ.InstanceList)
            {
                for (var i = 0; i < inst.Fields.Length; i++)
                {
                    if (!inst.Fields[i].type.ToString().Contains("Resource", StringComparison.Ordinal)) continue;
                    inst.Values[i] = payload;
                    touched++;
                }
            }
            if (touched == 0) throw new InvalidOperationException("壳模板里没有资源字段，不知道要改哪");

            // 3) 文件级路径（0x60 那串）也要改，否则壳自称的路径还是模板的
            foreach (var res in pfb.ResourceInfoList) res.Path = payload;

            // 4) 整份重写（不是只写 RSZ 块）。saveFile:false——MemoryStream 自己就是结果，
            //    别让它按 FilePath 往磁盘写临时文件（旧实现因此会在工作目录留下 rsz.bin）。
            using var outMs = new MemoryStream();
            using (var outFh = new FileHandler(outMs, name + ".pfb") { FileVersion = 18 })
            {
                if (!pfb.WriteTo(outFh, saveFile: false)) throw new InvalidOperationException("REE-Lib 写壳失败");
            }
            var written = outMs.ToArray();

            // 注意：RSZ 块内部带绝对偏移，不能挪位置。所以这里直接用 REE-Lib 整份写出来的字节，
            // 不再自己拼头部（拼过一次，路径一变长就 read 越界）。它的 resourceInfo 是 8 字节、
            // 字符串表不按 16 对齐，跟原版壳差 8 字节——引擎读路径靠 pathOffset 字段，不受影响。

            // 5) 读回自证：改不对就不许交出去
            var readBack = ReadNames(written)
                ?? throw new InvalidOperationException("新壳读不回来（产物无效）");
            if (readBack.Path != payload)
                throw new InvalidOperationException($"新壳里的资源路径是 {readBack.Path}，不是 {payload}");
            if (ReadPayload(written) != payload)
                throw new InvalidOperationException($"新壳的文件级路径是 {ReadPayload(written)}，不是 {payload}");

            return written;
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception e)
        {
            throw new InvalidOperationException($"重打 pfb 壳失败（{e.GetType().Name}: {e.Message}）", e);
        }
    }

    /// <summary>读壳里的 (GameObject 名, 资源路径)——只给测试和读数用；没有类型库/读不了就返回 null。</summary>
    public static (string Name, string Path)? ReadNames(byte[] pfb)
    {
        if (Parser is not { } parser) return null;
        try
        {
            using var src = new MemoryStream(pfb, writable: false);
            using var fh = new FileHandler(src, "probe.pfb") { FileVersion = 18 };
            var file = new PfbFile(new RszFileOption(GameName.dd2, parser), fh);
            if (!file.Read()) return null;
            var go = file.RSZ.InstanceList.FirstOrDefault(i => i.RszClass?.name == "via.GameObject");
            var holder = file.RSZ.InstanceList.FirstOrDefault(i =>
                i.RszClass?.name is "app.PartSwapMeshHolder" or "app.PartSwapMaterialHolder"
                    or "app.PartSwapCollisionShapePresetHolder");
            if (go == null || holder == null) return null;
            var idx = Array.FindIndex(holder.Fields, f => f.type.ToString().Contains("Resource", StringComparison.Ordinal));
            if (idx < 0) return null;
            return (go.Values[0] as string ?? "", holder.Values[idx] as string ?? "");
        }
        catch (Exception e)
        {
            AppPaths.Log($"pfb rsz: 读壳失败（{e.GetType().Name}: {e.Message}）");
            return null;
        }
    }

    /// <summary>从壳里读回文件级资源路径——只给测试和读数用。</summary>
    public static string? ReadPayload(byte[] pfb)
    {
        if (pfb.Length < 0x40) return null;
        var resOff = (int)BinaryPrimitives.ReadUInt64LittleEndian(pfb.AsSpan(0x20));
        if (resOff <= 0 || resOff + 8 > pfb.Length) return null;
        var pathOff = (int)BinaryPrimitives.ReadUInt64LittleEndian(pfb.AsSpan(resOff));
        if (pathOff <= 0 || pathOff + 2 > pfb.Length) return null;

        var end = pathOff;
        while (end + 1 < pfb.Length && !(pfb[end] == 0 && pfb[end + 1] == 0)) end += 2;
        if (end == pathOff) return null;
        return Encoding.Unicode.GetString(pfb, pathOff, end - pathOff);
    }

    /// <summary>
    /// 粗验一份类型库：够大、是 JSON 对象、含核心类名 `via.Transform`。
    /// 不整体反序列化——49 MB 的 json 每次读个开头就够判断。
    /// </summary>
    public static bool LooksValid(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < MinLibraryBytes) return false;

            using var fs = File.OpenRead(path);
            var head = new byte[4];
            if (fs.Read(head, 0, 4) < 4) return false;
            var first = Array.FindIndex(head, b => b is not (byte)' ' and not (byte)'\n' and not (byte)'\r' and not (byte)'\t');
            if (first < 0 || head[first] != (byte)'{') return false;

            var needle = "via.Transform"u8.ToArray();
            const int chunk = 1 << 20;
            var buf = new byte[chunk + needle.Length];
            fs.Position = 0;
            var carry = 0;
            int read;
            while ((read = fs.Read(buf, carry, chunk)) > 0)
            {
                var span = buf.AsSpan(0, carry + read);
                if (span.IndexOf(needle) >= 0) return true;
                carry = Math.Min(needle.Length - 1, span.Length);
                span[^carry..].CopyTo(buf);
            }
            return false;
        }
        catch { return false; }
    }

    /// <summary>
    /// 功能验：用这份类型库真去解析一个「已知能读」的壳（`res/pfb-templates/mesh.pfb`）。
    /// 光看大小和类名不够——crc 变一变就会抛 charCount too large。没有样壳就不拦（返回 true）。
    /// </summary>
    public static bool ParsesSampleShell(string jsonPath)
    {
        var shell = Path.Combine(AppPaths.PfbTemplateDir, "mesh.pfb");
        if (!File.Exists(shell)) return true;
        try
        {
            var parser = new RszParser(jsonPath);
            using var fs = File.OpenRead(shell);
            using var fh = new FileHandler(fs, "mesh.pfb") { FileVersion = 18 };
            var pfb = new PfbFile(new RszFileOption(GameName.dd2, parser), fh);
            return pfb.Read() && pfb.RSZ.InstanceList.Any(i => i.RszClass?.name == "via.GameObject");
        }
        catch (Exception e)
        {
            AppPaths.Log($"pfb rsz: 样壳自检失败（{e.GetType().Name}: {e.Message}）");
            return false;
        }
    }
}
