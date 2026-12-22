using ReeLib;

namespace DD2OutfitEditor.Core;

public sealed record MdfTexture(string type, string path);
/* DD2 的「改色」材质：贴图完全一样，差别只在 mdf2 参数 BaseColor（实测 bt_m=1,1,1 / bt_m_20=0.2,0.2,0.2） */
public sealed record MdfColor(float r, float g, float b, float a);
public sealed record MdfDetail(float[] tiling, float rotation, float baseScale, float useSecondaryUV,
    float normalBlend, float roughnessBlend, float metallic, float metallicMode, float cavity,
    float colorIntensity, float colorMode, float colorInvert);

/* ATOC / MSKM 各自的「用哪套 UV」开关（Character_Detail 材质参数，W 形同 DetailMap_UseSecondaryUV）。
   2026-12-22 抓帧 PS_GBuffer（pants_523/537，PS 605 反汇编）实证：shader 把 ATOC 采两次（uv0/uv1），
   B 通道（occlusion）按 slot 56c0（= OcclusionMap_UseSecondaryUV）线性插值，G 通道按 slot 56c1（= CavityMap_UseSecondaryUV）。 */
public sealed record MdfUvSwitches(float occlUseSecondaryUV, float cavityUseSecondaryUV, float maskUseSecondaryUV);

public sealed record MdfMaterial(string name, string mmtr, MdfTexture[] textures, MdfColor? baseColor, MdfPattern? pattern = null, MdfDetail? detail = null,
    MdfUvSwitches? uvSwitches = null, float? specularReflectance = null);
/* Character_Pattern 模板的花纹字段（语义由 Nsight 抓帧钉死）：
   tiling = <scaleU, scaleV, offsetU, offsetV>（乘数），rotation 单位是「圈」（shader 里 ×2π），
   useALBC / useAlphaTest / useSecondaryUV 是开关，alphaTestRef 是阈值；
   其余是抓帧 PS 724/722 里参与公式的参数：ignoreAlphaMap（ATOC.r 忽略）、dissolveRate、normalBlend（Base_NormalBlend）、
   baseRoughnessBlend、patternMetallic、patternCavity */
public sealed record MdfPattern(float[] tiling, float rotation, float useALBC, float useAlphaTest, float useSecondaryUV, float alphaTestRef,
    float ignoreAlphaMap = 0, float dissolveRate = 0, float normalBlend = 1, float baseRoughnessBlend = 0, float patternMetallic = 1, float patternCavity = 1,
    float metallicParam = 1, float roughnessParam = 1);
public sealed record MdfJson(string name, MdfMaterial[] materials, string? error = null);

public static class MdfReader
{
    /* 诊断用：把 mdf2 材质头里的公开字段/属性原样导出来，看有没有调色参数 */
    public static object DumpHeader(string name, byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mdf = new MdfFile(fh);
        mdf.Read();
        var rows = new List<object>();
        foreach (var m in mdf.Materials)
        {
            var h = m.Header;
            var fields = new Dictionary<string, string>();
            foreach (var f in h.GetType().GetFields())
            {
                object? v = null;
                try { v = f.GetValue(h); } catch { }
                fields[f.Name] = Str(v);
            }
            foreach (var pr in h.GetType().GetProperties())
            {
                object? v = null;
                try { v = pr.GetValue(h); } catch { }
                fields[pr.Name] = Str(v);
            }
            var members = new List<string>();
            foreach (var pr in m.GetType().GetProperties()) members.Add("P:" + pr.Name + ":" + pr.PropertyType.Name);
            foreach (var fd in m.GetType().GetFields()) members.Add("F:" + fd.Name + ":" + fd.FieldType.Name);
            var pars = new List<string>();
            foreach (var pr in m.Parameters)
            {
                var t = pr.GetType();
                var bits = new List<string>();
                foreach (var fd in t.GetFields())
                {
                    object? v = null;
                    try { v = fd.GetValue(pr); } catch { }
                    bits.Add(fd.Name + "=" + Str(v));
                }
                foreach (var pp in t.GetProperties())
                {
                    object? v = null;
                    try { v = pp.GetValue(pr); } catch { }
                    bits.Add(pp.Name + "=" + Str(v));
                }
                pars.Add(string.Join(" ", bits));
            }
            // 全量参数（原来只给前 6 条）：花纹/花纹 alpha 之类规则都在 Parameters 里，抠规则要看全（dev 端点，只 --headless）
            rows.Add(new { h.matName, h.mmtrPath, fields, members, paramSample = pars.Take(400).ToArray(), paramCount = pars.Count });
        }
        return new { name, materials = rows };
    }

    /* 读一个材质参数（标量/向量都转成 float[]；找不到返回 null） */
    static float[]? ReadParam(object material, string paramName)
    {
        try
        {
            var pars = material.GetType().GetField("Parameters")?.GetValue(material) as System.Collections.IEnumerable;
            if (pars == null) return null;
            foreach (var p in pars)
            {
                var t = p.GetType();
                string? nm = t.GetProperty("paramName")?.GetValue(p) as string
                          ?? t.GetField("paramName")?.GetValue(p) as string;
                if (!string.Equals(nm, paramName, StringComparison.OrdinalIgnoreCase)) continue;

                var vec = t.GetProperty("parameter")?.GetValue(p) ?? t.GetField("parameter")?.GetValue(p);
                if (vec == null) return null;
                // "<0.2, 0.2, 0.2, 1>" / "0.03" 这种 ToString 足够稳（Vector4 / 自定义 RGBA / float 都适用）
                var txt = vec.ToString() ?? "";
                var nums = txt.Trim('<', '>', ' ')
                    .Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => float.TryParse(x.Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : float.NaN)
                    .ToArray();
                return nums.Length > 0 && nums.All(x => !float.IsNaN(x)) ? nums : null;
            }
        }
        catch { }
        return null;
    }

    /* 从材质参数里读 BaseColor（RE Engine 的改色就是它，贴图不变） */
    static MdfColor? ReadBaseColor(object material)
    {
        var nums = ReadParam(material, "BaseColor");
        if (nums == null || nums.Length < 3) return null;
        return new MdfColor(nums[0], nums[1], nums[2], nums.Length > 3 ? nums[3] : 1f);
    }

    /* Character_Pattern 的花纹参数（没有 Pattern_Tiling_Offset 就不是花纹材质） */
    static MdfPattern? ReadPattern(object material)
    {
        var tiling = ReadParam(material, "Pattern_Tiling_Offset");
        if (tiling == null || tiling.Length < 2) return null;
        float One(string n, float d = 0f) => ReadParam(material, n) is { Length: > 0 } v ? v[0] : d;
        return new MdfPattern(
            tiling.Length >= 4 ? new[] { tiling[0], tiling[1], tiling[2], tiling[3] } : new[] { tiling[0], tiling[1], 0f, 0f },
            One("Pattern_Rotation"), One("PatternMap_UseALBC"), One("PatternMap_UseAlphaTest"),
            One("PatternMap_UseSecondaryUV"), One("AlphaTestRef"),
            One("Ignore_AlphaMap"), One("DissolveRate"), One("Base_NormalBlend", 1f),
            One("Base_RoughnessBlend"), One("Pattern_Metallic", 1f), One("Pattern_Cavity", 1f),
            One("Metallic", 1f), One("Roughness", 1f));
    }

    /* Character_Detail 的 DetailMap 参数（PS 571 实测：uv = R(DetailMap_Rotation·2π)·uv(0/1) × (DetailMap_Tiling_Offset.xy × BaseDetail_TilingScale) + offset.zw；
       DetailMap r/g = 细节切线法线（2c−0.996），a = 细节粗糙度（0.5 中心），b = 细节颜色/金属权重（1 中心）） */
    static MdfDetail? ReadDetail(object material)
    {
        var tiling = ReadParam(material, "DetailMap_Tiling_Offset");
        if (tiling == null || tiling.Length < 2) return null;
        float One(string n, float d = 0f) => ReadParam(material, n) is { Length: > 0 } v ? v[0] : d;
        return new MdfDetail(
            tiling.Length >= 4 ? new[] { tiling[0], tiling[1], tiling[2], tiling[3] } : new[] { tiling[0], tiling[1], 0f, 0f },
            One("DetailMap_Rotation"), One("BaseDetail_TilingScale", 1f), One("DetailMap_UseSecondaryUV"),
            One("Detail_NormalBlend"), One("Detail_RoughnessBlend"), One("Detail_Metallic", 1f), One("Detail_MetalicMode"),
            One("Detail_Cavity"), One("DetailColorIntensity"), One("DetailColorMode"), One("DetailColorInvert"));
    }

    /* ATOC/MSKM 的 UseSecondaryUV 开关（不依赖 DetailMap 参数是否存在：独立读）。全 0 → null（不塞进 JSON）。 */
    static MdfUvSwitches? ReadUvSwitches(object material)
    {
        float One(string n) => ReadParam(material, n) is { Length: > 0 } v ? v[0] : 0f;
        var occl = One("OcclusionMap_UseSecondaryUV");
        var cav = One("CavityMap_UseSecondaryUV");
        var mask = One("MaskMap_UseSecondaryUV");
        if (occl == 0f && cav == 0f && mask == 0f) return null;
        return new MdfUvSwitches(occl, cav, mask);
    }

    /* SpecularReflectance（slot 58c0，F0 乘数；Character_Detail 的 ATOC.g 乘在它上面）。参数缺席 → null。 */
    static float? ReadSpecularReflectance(object material)
        => ReadParam(material, "SpecularReflectance") is { Length: > 0 } v ? v[0] : null;

    static string Str(object? v)
    {
        if (v == null) return "";
        switch (v)
        {
            case System.Collections.IEnumerable e and not string:
                var parts = new List<string>();
                foreach (var x in e) parts.Add(Str(x));
                return "[" + string.Join(",", parts) + "]";
            default:
                var s = v.ToString() ?? "";
                return s.Length > 120 ? s[..120] : s;
        }
    }

    public static MdfJson Export(string name, byte[] bytes, string entryPath)
    {
        using var fh = new FileHandler(new MemoryStream(bytes), entryPath);
        var mdf = new MdfFile(fh);
        mdf.Read();

        var list = new List<MdfMaterial>(mdf.Materials.Count);
        foreach (var m in mdf.Materials)
        {
            var tex = m.Textures
                .Select(t => new MdfTexture(t.texType, t.texPath))
                .ToArray();
            list.Add(new MdfMaterial(m.Header.matName, m.Header.mmtrPath, tex, ReadBaseColor(m), ReadPattern(m), ReadDetail(m), ReadUvSwitches(m), ReadSpecularReflectance(m)));
        }
        return new MdfJson(name, list.ToArray());
    }
}
