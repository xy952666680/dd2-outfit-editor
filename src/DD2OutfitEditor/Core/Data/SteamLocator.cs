using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 在 Steam 库目录里找「龙之信条 2」的安装目录。
///
/// 做法：注册表拿 Steam 根目录 → 读 steamapps/libraryfolders.vdf 得到所有库 →
/// 逐个试 steamapps/common/Dragons Dogma 2，认「有 re_chunk_000.pak」的那个。
/// 全失败返回 null，交给用户手选；不猜别的盘（旧版按盘符硬猜，容易误判成别的游戏）。
/// </summary>
public static class SteamLocator
{
    private const string FolderName = "Dragons Dogma 2";

    public static string? TryFind(Action<string>? log = null)
    {
        try
        {
            var steam = SteamRoot();
            if (string.IsNullOrWhiteSpace(steam) || !Directory.Exists(steam))
            {
                log?.Invoke("Steam registry: root folder not found");
                return null;
            }
            log?.Invoke("Steam root: " + steam);

            foreach (var lib in Libraries(steam, log))
            {
                var candidate = Path.Combine(lib, "steamapps", "common", FolderName);
                if (!Directory.Exists(candidate)) continue;
                if (!File.Exists(Path.Combine(candidate, "re_chunk_000.pak"))) continue;
                log?.Invoke("Game dir found: " + candidate);
                return candidate;
            }
            log?.Invoke("Dragons Dogma 2 not found in Steam libraries");
        }
        catch (Exception e)
        {
            log?.Invoke("Scanning Steam folders failed: " + e.Message);
        }
        return null;
    }

    private static string? SteamRoot()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(@"Software\Valve\Steam");
                    if (key == null) continue;
                    if (key.GetValue("SteamPath") is string p && p.Length > 3) return p.Replace('/', '\\');
                    if (key.GetValue("InstallPath") is string i && i.Length > 3) return i.Replace('/', '\\');
                }
                catch { /* 没有权限/键不存在就换下一个 */ }
            }
        }
        return null;
    }

    /// <summary>Steam 根 + libraryfolders.vdf 里登记的所有库（去重）。</summary>
    private static IEnumerable<string> Libraries(string steamRoot, Action<string>? log)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (seen.Add(steamRoot)) yield return steamRoot;

        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;

        string text;
        try { text = File.ReadAllText(vdf); }
        catch (Exception e) { log?.Invoke("Reading libraryfolders.vdf failed: " + e.Message); yield break; }

        foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
        {
            var p = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', '\\');
            if (p.Length < 4) continue;
            if (seen.Add(p)) yield return p;
        }
    }
}
