using System.Globalization;
using System.Numerics;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 单个样式相对原值的导出差异。规则逐条照搬旧 export/diff.js，确保生成的 MME JSON 字段名和值类型不变。
/// </summary>
public static class StyleDiff
{
    public const string ExtraPrefix = "#x#";

    public static readonly string[] Suffixes =
    [
        "MeshID", "SkinID", "SubMeshID", "SubSkinID", "PartsEnable", "SubPartsEnable",
        "UseChain", "UseGpuCloth", "UseShellFur", "SubUseChain", "SubUseGpuCloth", "SubUseShellFur",
    ];

    private static readonly Dictionary<string, string> PartNamePrefixes = new(StringComparer.Ordinal)
    {
        ["am"] = "Am",
        ["bd"] = "Bd",
        ["bt"] = "Bt",
        ["wb"] = "Wb",
        ["lg"] = "Lg",
        ["wl"] = "Wl",
        ["one"] = "",
    };

    private static readonly BigInteger MaxSafeInteger = new(9007199254740991UL);
    private static readonly BigInteger UInt64Mask = (BigInteger.One << 64) - 1;
    private static readonly BigInteger Int64Boundary = BigInteger.One << 63;
    private static readonly BigInteger UInt64Boundary = BigInteger.One << 64;

    public static Dictionary<string, object?>? Diff(
        StyleRow working,
        StyleRow? original,
        Func<string, string?>? nameOf = null,
        bool locked = false)
    {
        ArgumentNullException.ThrowIfNull(working);
        if (locked) return null;

        // 旧代码 origAll[__i] || s：没有原始行时等同于自比，结果必然无差异。
        original ??= working;

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (part, workingSlots) in working.Parts ?? new Dictionary<string, PartSlots>())
        {
            original.Parts.TryGetValue(part, out var originalSlots);
            var workingValues = workingSlots.ToArray();
            var prefix = "_" + (PartNamePrefixes.TryGetValue(part, out var namePrefix) ? namePrefix : "");

            for (var i = 0; i < PartSlots.Count; i++)
            {
                var originalValue = originalSlots?[i] ?? "";
                var workingValue = workingValues[i] ?? "";
                if (string.Equals(originalValue, workingValue, StringComparison.Ordinal) ||
                    workingValue == "U" || workingValue.Length == 0)
                {
                    continue;
                }

                var key = prefix + Suffixes[i];
                if (i < 4)
                {
                    var id = ToUInt32(JsNumber(workingValue));
                    if (id == 0)
                    {
                        result[key] = 0;
                    }
                    else
                    {
                        var idText = id.ToString(CultureInfo.InvariantCulture);
                        var name = nameOf?.Invoke(idText);
                        result[key] = string.IsNullOrEmpty(name) ? (long)id : name;
                    }
                }
                else if (i < 6)
                {
                    // 旧逻辑即使 numOrStr 返回 null 也会写进差异对象，序列化后是 JSON null。
                    result[key] = NumOrStr(workingValue);
                }
                else
                {
                    result[key] = JsNumber(workingValue) == 1;
                }
            }
        }

        foreach (var (key, workingValue) in working.Extra ?? new Dictionary<string, string>())
        {
            var originalValue = original.Extra != null && original.Extra.TryGetValue(key, out var value) ? value : "";
            if (string.Equals(originalValue ?? "", workingValue ?? "", StringComparison.Ordinal)) continue;

            var converted = NumOrStr(workingValue);
            if (converted != null) result[key] = converted;
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>旧 numOrStr：U/null/空串 → null；安全整数以内给 JSON 数字，超出给 64 位有符号整数字符串。</summary>
    public static object? NumOrStr(string? value)
    {
        if (value is null || value.Length == 0 || value == "U") return null;

        var text = value.Trim();
        if (!TryParseJsBigInteger(text, out var parsed)) return null;

        var unsigned = parsed & UInt64Mask;
        if (unsigned <= MaxSafeInteger) return (long)unsigned;

        var signed = unsigned >= Int64Boundary ? unsigned - UInt64Boundary : unsigned;
        return signed.ToString(CultureInfo.InvariantCulture);
    }

    public static int EditedCount(
        IEnumerable<StyleRow> workings,
        Func<StyleRow, StyleRow?> originalOf,
        Func<string, string?>? nameOf,
        Func<StyleRow, bool> isLocked)
    {
        ArgumentNullException.ThrowIfNull(workings);
        ArgumentNullException.ThrowIfNull(originalOf);
        ArgumentNullException.ThrowIfNull(isLocked);

        var count = 0;
        foreach (var row in workings)
        {
            if (Diff(row, originalOf(row), nameOf, isLocked(row)) != null) count++;
        }
        return count;
    }

    private static bool TryParseJsBigInteger(string text, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (text.Length == 0) return true;

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return TryParseRadix(text[2..], 16, out value);
        if (text.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
            return TryParseRadix(text[2..], 8, out value);
        if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
            return TryParseRadix(text[2..], 2, out value);

        return BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseRadix(string digits, int radix, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (digits.Length == 0) return false;

        foreach (var ch in digits)
        {
            var digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1,
            };
            if (digit < 0 || digit >= radix) return false;
            value = value * radix + digit;
        }
        return true;
    }

    /// <summary>JS Number() 的常用子集：十进制/指数、0x/0o/0b；解析失败按 NaN 处理。</summary>
    private static double JsNumber(string? value)
    {
        if (value is null) return double.NaN;
        var text = value.Trim();
        if (text.Length == 0) return 0;
        if (text is "Infinity" or "+Infinity") return double.PositiveInfinity;
        if (text is "-Infinity") return double.NegativeInfinity;
        if (text is "NaN") return double.NaN;

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("0o", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
        {
            return TryParseJsBigInteger(text, out var big)
                ? (double)big
                : double.NaN;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : double.NaN;
    }

    /// <summary>JS 的 ToUint32：先转 double，再按 2^32 取模，NaN/Infinity/0 都落到 0。</summary>
    private static uint ToUInt32(double number)
    {
        if (double.IsNaN(number) || double.IsInfinity(number) || number == 0) return 0;

        const double modulus = 4294967296d;
        var integer = Math.Truncate(number);
        var wrapped = integer % modulus;
        if (wrapped < 0) wrapped += modulus;
        return (uint)wrapped;
    }
}
