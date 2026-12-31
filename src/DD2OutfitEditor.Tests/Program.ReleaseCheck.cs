using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 云端版本比较：tag 归一化 / 新版判定 / 坏输入不判新版（纯逻辑，不联网） ----
    private static void ReleaseCheck()
    {
        Check("update.newerMinor", ReleaseChecker.IsNewer("2.1.0", "2.0.0"));
        Check("update.newerPatchV", ReleaseChecker.IsNewer("v2.0.1", "2.0.0"));
        Check("update.newerMajor", ReleaseChecker.IsNewer("10.0.0", "9.9.9"));
        Check("update.sameIsNotNewer", !ReleaseChecker.IsNewer("2.0.0", "2.0.0"));
        Check("update.olderIsNotNewer", !ReleaseChecker.IsNewer("1.9.9", "2.0.0"));
        Check("update.shortTagEqualsZeroSuffix", !ReleaseChecker.IsNewer("2.0", "2.0.0"));
        Check("update.prereleaseSuffixIgnored", !ReleaseChecker.IsNewer("2.0.0-beta.1", "2.0.0"));
        Check("update.suffixStillNewerCore", ReleaseChecker.IsNewer("2.1.0-rc1", "2.0.0"));
        Check("update.garbageIsNotNewer", !ReleaseChecker.IsNewer("nightly", "2.0.0"));
        Check("update.emptyCurrentIsNotNewer", !ReleaseChecker.IsNewer("2.0.0", ""));
        Eq("update.normalizeV", "2.1.0", ReleaseChecker.NormalizeTag(" v2.1.0 "));
        Eq("update.apiUrl", "https://api.github.com/repos/xy952666680/dd2-outfit-editor/releases/latest", ReleaseChecker.ReleasesApi);
        Eq("update.attempts", 5, ReleaseChecker.Attempts);          // 首次 + 重试 4 次
        Eq("update.timeout", 10, (int)ReleaseChecker.AttemptTimeout.TotalSeconds);
    }
}
