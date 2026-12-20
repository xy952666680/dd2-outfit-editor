using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 掩码解析：负数要当成无符号位表，坏的返回 false ----
    private static void Masks()
    {
        Check("parse.empty", WorkspaceState.TryParseMask("", out var e) && e == 0);
        Check("parse.null", WorkspaceState.TryParseMask(null, out var n) && n == 0);
        Check("parse.dec", WorkspaceState.TryParseMask("1073747971", out var d) && d == 1073747971UL);
        Check("parse.hex", WorkspaceState.TryParseMask("0x1F", out var h) && h == 31UL);
        Check("parse.negative", WorkspaceState.TryParseMask("-1", out var neg) && neg == ulong.MaxValue);
        Check("parse.bad", !WorkspaceState.TryParseMask("abc", out _));
    }

    // ---- 可见性：空/U/坏掩码/越界一律可见；只有明确关掉的位不可见 ----
    private static void Visibility()
    {
        Check("allow.null", MaskView.Allows(null, 3));
        Check("allow.U", MaskView.Allows("U", 3));
        Check("allow.bad", MaskView.Allows("abc", 3));
        Check("allow.outOfRange", MaskView.Allows("0", 64));
        Check("allow.on", MaskView.Allows("2", 1));
        Check("allow.off", !MaskView.Allows("2", 0));

        var visible = MaskView.Compute("5", [0, 1, 2], "main");
        Eq("compute.count", 3, visible.Count);
        Eq("compute.gid0", true, visible[0]);
        Eq("compute.gid1", false, visible[1]);
        Eq("compute.gid2", true, visible[2]);
    }

    // ---- 掩码位：MaskBit 与 MaskView.Allows 对「数字掩码」必须同语义 ----
    private static void MaskBits()
    {
        Eq("maskbit.zero", 1UL, WorkspaceState.MaskBit(0));
        Eq("maskbit.63", 1UL << 63, WorkspaceState.MaskBit(63));
        Eq("maskbit.neg", 0UL, WorkspaceState.MaskBit(-1));
        Eq("maskbit.64", 0UL, WorkspaceState.MaskBit(64));

        foreach (var (raw, gid) in new[] { ("5", 0), ("5", 1), ("5", 2), ("0", 63), ("-1", 40), ("1073747971", 10) })
        {
            WorkspaceState.TryParseMask(raw, out var mask);
            var bitOn = (mask & WorkspaceState.MaskBit(gid)) != 0;
            Eq($"maskbit.{raw}.{gid}", MaskView.Allows(raw, gid), bitOn);
        }
    }
}
