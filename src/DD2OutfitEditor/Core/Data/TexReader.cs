using System.Text.RegularExpressions;
using Hexa.NET.DirectXTex;
using ReeLib;

namespace DD2OutfitEditor.Core;

public sealed record TexInfo(string name, string format, int width, int height, int mips, int bytes, string? pak);

/// <summary>
/// .tex -> DDS。REE Engine 的贴图本来就是 BC1/BC5/BC7 块压缩，
/// 直接转成 DDS 丢给 WebGL 的 s3tc/rgtc/bptc 扩展，不用解码成位图。
/// </summary>
public static partial class TexReader
{
    /// <summary>DXGI_FORMAT_R8G8B8A8_UNORM / R8_UNORM（Hexa 绑定按 int 传格式）。</summary>
    private const int DxgiRgba8Unorm = 28;
    private const int DxgiR8Unorm = 61;

    [GeneratedRegex(@"\.tex\.\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSuffix();

    /// <summary>mdf2 里写的是 'Character/_kit/.../xxx_ALBD.tex'，取基名查库。</summary>
    public static string NameOf(string texPath)
    {
        var p = texPath.Replace('\\', '/');
        var file = p[(p.LastIndexOf('/') + 1)..];
        file = VersionSuffix().Replace(file, "");
        if (file.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        return file.ToLowerInvariant();
    }

    public static TexInfo? Info(GameFiles files, string texName)
    {
        var bytes = files.Read(texName, "tex");
        if (bytes == null) return null;
        using var fh = new FileHandler(new MemoryStream(bytes), files.PathOf(texName, "tex")!);
        var tex = new TexFile(fh);
        tex.Read();
        return new TexInfo(texName, tex.Header.format.ToString(), tex.Header.width, tex.Header.height,
                           tex.Header.mipCount, bytes.Length, files.SourceOf(texName, "tex"));
    }

    /// <summary>按已知字节转 DDS（路径探测命中时用，pak 里没有对应清单项）。</summary>
    public static byte[]? ToDdsRaw(byte[] bytes, string path, int maxMips, out string? error)
    {
        error = null;
        try
        {
            using var fh = new FileHandler(new MemoryStream(bytes), path);
            var tex = new TexFile(fh);
            tex.Read();
            using var outMs = new MemoryStream();
            var outHandler = new FileHandler(outMs, path + ".dds");
            tex.ConvertToDDS(outHandler, maxMipCount: Math.Max(1, maxMips));
            outMs.Position = 0;
            return outMs.ToArray();
        }
        catch (Exception e)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>返回完整 DDS 文件字节（含 128 字节头 + 全部 mip）。</summary>
    public static byte[]? ToDds(GameFiles files, string texName, int maxMips, out string? error)
    {
        error = null;
        var bytes = files.Read(texName, "tex");
        if (bytes == null) { error = "tex_not_found"; return null; }

        try
        {
            using var fh = new FileHandler(new MemoryStream(bytes), files.PathOf(texName, "tex")!);
            var tex = new TexFile(fh);
            tex.Read();

            using var outMs = new MemoryStream();
            var outHandler = new FileHandler(outMs, texName + ".dds");
            // 只取前几级 mip：1024² BC7 全量 1.4MB，3 级就够看
            tex.ConvertToDDS(outHandler, maxMipCount: Math.Max(1, maxMips));
            outMs.Position = 0;
            return outMs.ToArray();
        }
        catch (Exception e)
        {
            error = e.Message;
            AppPaths.Log($"tex to DDS failed {texName}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// 解成 PNG（只有「要像素」的用法走这里：缝线的 `Stitch_NAM` 只有 A 通道有内容，
    /// 前端拿到的是 CompressedTexture，画不进 canvas）。用包里已有的 DirectXTex 解码。
    /// <para><paramref name="channel"/> = 'a' 时输出「A 摊进灰度」的单通道 PNG（额小、可直接当 alphaMap）。</para>
    /// </summary>
    public static byte[]? ToPng(GameFiles files, string texName, char channel, out string? error)
    {
        // 只要首级 mip：PNG 用不到 mip 链
        var dds = ToDds(files, texName, 1, out error);
        if (dds == null) return null;
        return PngOfDds(dds, channel, out error);
    }

    /// <summary>已知字节的 .tex（pak 清单里没有的路径探测命中）：同样解成 PNG。</summary>
    public static byte[]? ToPngRaw(byte[] bytes, string path, char channel, out string? error)
    {
        var dds = ToDdsRaw(bytes, path, 1, out error);
        if (dds == null) return null;
        return PngOfDds(dds, channel, out error);
    }

    private static unsafe byte[]? PngOfDds(byte[] dds, char channel, out string? error)
    {
        error = null;
        var path = Path.Combine(Path.GetTempPath(), "dd2tex-" + Guid.NewGuid().ToString("N") + ".png");
        TexMetadata meta = default;
        // Hexa 的 ScratchImage 是「原生对象句柄」：必须先 Create，再把句柄地址传给 out 参数
        ScratchImage image = default;
        ScratchImage flat = default;
        ScratchImage alpha = default;
        var hasAlpha = false;
        try
        {
            image = DirectXTex.CreateScratchImage();
            flat = DirectXTex.CreateScratchImage();
            alpha = DirectXTex.CreateScratchImage();
            fixed (byte* src = dds)
            {
                var hr = DirectXTex.LoadFromDDSMemory(src, (nuint)dds.Length, DDSFlags.None, &meta, &image);
                if (hr < 0) { error = "dds_load_failed"; return null; }
            }

            // Hexa 绑定把 DXGI 格式当 int 传；DXGI_FORMAT_R8G8B8A8_UNORM = 28（d3du.h 固定值）
            var hr2 = DirectXTex.Decompress(image.GetImage(0, 0, 0), DxgiRgba8Unorm, &flat);
            if (hr2 < 0) { error = "decompress_failed"; return null; }

            // 单通道摊灰度：a/r/g/b（渔网遮罩在 NRRA 的 B 通道；缝线覆盖在 A 通道）
            var chIdx = channel switch { 'r' or 'R' => 0, 'g' or 'G' => 1, 'b' or 'B' => 2, 'a' or 'A' => 3, _ => -1 };
            if (chIdx >= 0)
            {
                var src = flat.GetImage(0, 0, 0);
                var width = (int)src->Width;
                var height = (int)src->Height;
                var sRow = (int)src->RowPitch;
                if (width <= 0 || height <= 0 || sRow <= 0) { error = "bad_image"; return null; }

                // R8_UNORM = 61：单通道摊进灰度，PNG 只剩一个通道（缝线那张 1MB → 几十 KB）
                var hrI = DirectXTex.Initialize2D(alpha, DxgiR8Unorm, (nuint)width, (nuint)height, 1, 1, CPFlags.None);
                if (hrI < 0) { error = "init_alpha_failed"; return null; }
                hasAlpha = true;

                var dst = alpha.GetImage(0, 0, 0);
                var dRow = (int)dst->RowPitch;
                for (var y = 0; y < height; y++)
                {
                    var sp = src->Pixels + y * sRow;
                    var dp = dst->Pixels + y * dRow;
                    for (var x = 0; x < width; x++) dp[x] = sp[x * 4 + chIdx];
                }

                var hr3 = DirectXTex.SaveToPNGFile(dst, path);
                if (hr3 < 0) { error = "png_save_failed"; return null; }
                return File.ReadAllBytes(path);
            }

            var hr4 = DirectXTex.SaveToPNGFile(flat.GetImage(0, 0, 0), path);
            if (hr4 < 0) { error = "png_save_failed"; return null; }
            return File.ReadAllBytes(path);
        }
        catch (Exception e)
        {
            error = e.Message;
            return null;
        }
        finally
        {
            if (hasAlpha) { try { alpha.Release(); } catch { } }
            try { flat.Release(); } catch { }
            try { image.Release(); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
