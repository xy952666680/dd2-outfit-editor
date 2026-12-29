using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

/// <summary>一条架构越界：规则编号 + 位置 + 命中的那行。</summary>
public sealed record ArchViolation(string Rule, string File, int Line, string Text);

/// <summary>
/// 架构硬规则的机器化检查（`--arch-lint`）。
///
/// 为什么要有：这些边界以前只写在 architecture.md 里，靠人读、靠记；
/// 结果同一类问题反复出现（UI 自己写文件 / 自己判掩码位 / 自己存 localStorage /
/// 事件从别处发）。规则编号 + 扫描 + `tools/check.sh` 之后，越界在 CI 里就会红。
///
/// 每条规则都对应 architecture.md 的一节；新增规则必须同时改三处：
/// 本文件、architecture.md 的规则表、tools/check.sh（已经串好，不用改脚本）。
/// </summary>
public static class ArchLint
{
    public static readonly string[] RuleIds =
    [
        "A1-core-no-ui",        // Core 不许引用 Web / Shell / WinForms
        "A2-ui-no-write",       // 组件不许写文件
        "A3-ui-no-settings",    // 组件不许自己 Settings.Save()
        "A4-ui-no-maskbit",     // 组件不许自己算掩码位
        "A5-ui-no-fs-scan",     // 组件不许扫目录
        "A6-js-no-storage",     // JS 不许 localStorage
        "A7-core-js-no-three",  // js/core 不许 import three / scene
        "A8-event-funnel",      // 载入事件只能由 AppHost 发
        "A9-ui-no-filter-lock",  // 组件不许自己推筛选锁（值走 Core/FilterScope）
        "A10-js-material-exit",  // JS 只有 mesh.js 能注入材质（albedo/BaseColor/MaskMap/金属兜底）
        "A11-js-visible-exit",   // JS 只有 island / mesh.js 能写 mesh.visible
        "A12-preview-two-policies", // 「当前装备」只有编辑页 / 批量页两条策略工厂
        "A13-atomic-write",         // 临时文件 + 改名只有一份实现（Core/AtomicFile.cs）
        "A14-ui-subscription",      // 组件订了事件必须退订（否则销毁后 handler 还挂在单例上）
        "A15-asset-roots",          // res/ 路径只许从 AppPaths 算
        "A16-pak-archive",          // pak 读取只有一份实现（Core/Data/RslibPakArchive.cs）
        "A17-bundled-gz",           // 随包 .gz 只有一份读法（Core/BundledGz.cs）
    ];

    private sealed record Rule(string Id, string[] Dirs, string[] Exts, Regex Pattern, bool SkipComments, string[]? AllowFiles = null);

    private static readonly Rule[] Rules =
    [
        new("A1-core-no-ui",
            ["src/DD2OutfitEditor/Core"],
            [".cs"],
            new Regex(@"using\s+DD2OutfitEditor\.(Web|Shell)\b|System\.Windows\.Forms|Microsoft\.Web\.WebView2", RegexOptions.Compiled),
            SkipComments: true),

        new("A2-ui-no-write",
            ["src/DD2OutfitEditor/Web/Components"],
            [".razor", ".cs"],
            new Regex(@"\bFile\.(WriteAllText|WriteAllTextAsync|WriteAllBytes|WriteAllLines|Create|Delete|Move|Copy)|Directory\.(CreateDirectory|Delete)\b", RegexOptions.Compiled),
            SkipComments: true),

        new("A3-ui-no-settings",
            ["src/DD2OutfitEditor/Web/Components"],
            [".razor", ".cs"],
            new Regex(@"Settings\.Save\s*\(", RegexOptions.Compiled),
            SkipComments: true),

        new("A4-ui-no-maskbit",
            ["src/DD2OutfitEditor/Web/Components"],
            [".razor", ".cs"],
            // 只禁「自己写位运算」；`WorkspaceState.TryParseMask` 是唯一实现，调它没问题
            new Regex(@"\b1UL\s*<<", RegexOptions.Compiled),
            SkipComments: true),

        new("A5-ui-no-fs-scan",
            ["src/DD2OutfitEditor/Web/Components"],
            [".razor", ".cs"],
            new Regex(@"Directory\.(GetFiles|GetDirectories|EnumerateFiles|EnumerateDirectories)\b", RegexOptions.Compiled),
            SkipComments: true),

        new("A6-js-no-storage",
            ["src/DD2OutfitEditor/wwwroot/js"],
            [".js"],
            new Regex(@"\b(localStorage|sessionStorage)\b", RegexOptions.Compiled),
            SkipComments: true),

        new("A7-core-js-no-three",
            ["src/DD2OutfitEditor/wwwroot/js/core"],
            [".js"],
            new Regex(@"^\s*import[\s\S]*?from\s+['""][^'""]*(three|viewer/scene)[^'""]*['""]", RegexOptions.Compiled),
            SkipComments: false),

        new("A8-event-funnel",
            ["src/DD2OutfitEditor"],
            [".cs"],
            // 只有 AppHost 能发「载入」这一对事件；别处再发就是第二条时序
            new Regex(@"\b(StylesChanged|DataChanged|LoadStarted)\?\.Invoke\s*\(", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Core/AppHost.cs"]),

        new("A10-js-material-exit",
            ["src/DD2OutfitEditor/wwwroot/js"],
            [".js"],
            // 「哪张材质表、哪张贴图、什么颜色」只能由 mesh.js:applyMaterials 决定。
            // 以前假人路径自己又写了一份（mannequin.js），缺 BaseColor → 换材质看上去没反应。
            new Regex(@"applyBareMetal\s*\(|applyMaskMap\s*\(|\.color\.setRGB\(|m\.baseColor|mesh\.baseColor", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["viewer/mesh.js"]),

        new("A11-js-visible-exit",
            ["src/DD2OutfitEditor/wwwroot/js"],
            [".js"],
            // 可见性（掩码 / 基线）只有一个实现：island:setVisibleFromMask；
            // 装配层写基线也在 island，mesh.js 只在建网格时给默认值。
            new Regex(@"__dd2BaseVisible\s*=|\.visible\s*=[^=]", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["island/preview-island.js", "viewer/mesh.js"]),

        new("A9-ui-no-filter-lock",
            ["src/DD2OutfitEditor/Web/Components"],
            [".razor"],
            // 「假人有性别就锁筛选」这类推导只能出现在 Core/FilterScope；组件里写 ?? 就是第二份锁语义
            new Regex(@"Mannequin\.Gender\s*\?\?|\?\?\s*Mannequin\.Gender", RegexOptions.Compiled),
            SkipComments: true),

        new("A12-preview-two-policies",
            ["src/DD2OutfitEditor"],
            [".cs"],
            // 「当前装备」只有三条策略工厂，且都住在 Core/Preview：样式编辑 EditorPreview（整行 + 焦点）、
            // 网格编辑 FileEditPreview（绑定那一张网格）、批量 BatchPreview（当前焦点那一份）。
            // 别处再 new 一份 PreviewSpec，就是两页显示规则各写一遍。
            new Regex(@"new\s+PreviewSpec\s*\(", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Core/Preview/EditorPreview.cs", "Core/Preview/FileEditPreview.cs", "Core/Preview/BatchPreview.cs"]),

        new("A13-atomic-write",
            ["src/DD2OutfitEditor"],
            [".cs"],
            // 临时文件 + 改名只能有一份实现（Core/AtomicFile.cs）；别处手写 .tmp 或 File.Move 就是第二份
            new Regex(@"\bFile\.Move\s*\(|""\.tmp""", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Core/AtomicFile.cs"]),

        new("A15-asset-roots",
            ["src/DD2OutfitEditor"],
            [".cs"],
            // res/ 是随包拷的可替换资源目录，路径只许在 AppPaths 里拼一次；别处手拼就是第二个“仓库地址”。
            // 匹配的是那个多余的目录段（`Path.Combine(..., res, ...)`，也认 `@"res\probe"` 这种写法）；
            // 这里不把带引号的目录名写进正则，否则这条规则自己会被「按目录名 grep」命中，验收读数就不干净了。
            new Regex(@"Path\.Combine\([^;]*?\bres\b", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Core/AppPaths.cs"]),

        new("A16-pak-archive",
            ["src/DD2OutfitEditor"],
            [".cs"],
            // pak 读取只能长在 Core/Data/RslibPakArchive.cs 里；别处再引用第三方 pak 类型就是第二份实现。
            // 允许 Core/ArchLint.cs 是必须的：这条规则的源码里就写着那四个名字（与 A15 同一个道理），
            // 不排除它，规则会把自己判成违规，`--arch-lint` 永远红。
            new Regex(@"\b(PakFile|PakEntry|PakReader|PakUtils)\b", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Core/Data/RslibPakArchive.cs", "Core/ArchLint.cs"]),

        new("A17-bundled-gz",
            ["src/DD2OutfitEditor"],
            [".cs"],
            // 随包 .gz 只有一份读法（Core/BundledGz.cs）；别处再 new GZipStream 就是第二份解压代码
            new Regex(@"\bGZipStream\b", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Core/BundledGz.cs", "Core/ArchLint.cs"]),

        new("A18-no-ui-workspace-changed",
            ["src/DD2OutfitEditor/Web"],
            [".cs", ".razor"],
            // UI 不得再订 WorkspaceState.Changed：生产界面统一走 AppState.Changed → EditorContext.Changed 单广播（第5/12批）
            new Regex(@"\bWorkspace\s*\.\s*Changed\s*\+=", RegexOptions.Compiled),
            SkipComments: true),

        new("A19-no-web-styles-subscription",
            ["src/DD2OutfitEditor/Web"],
            [".cs", ".razor"],
            // Web 层除 ApiServer 的 imports 登记内部分支外，不再直接订 StylesChanged / Npcs.Loaded；统一订 Host.DataChanged
            new Regex(@"\.(StylesChanged|Npcs\.Loaded)\s*\+=", RegexOptions.Compiled),
            SkipComments: true,
            AllowFiles: ["Web/ApiServer.cs"]),
    ];

    /// <summary>A14 用：`<单例>.<事件> += <handler>;`（组件里订阅的写法）。</summary>
    private static readonly Regex SubscribePattern = new(@"\b([A-Za-z_]\w*\.[A-Za-z_]\w*)\s*\+=\s*([A-Za-z_]\w*)\s*;", RegexOptions.Compiled);

    /// <summary>扫整个仓库；`repoRoot` 是含 src/ 的那一层。</summary>
    public static IReadOnlyList<ArchViolation> Scan(string repoRoot, IEnumerable<string>? allowLines = null)
    {
        var allow = (allowLines ?? []).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<ArchViolation>();

        foreach (var rule in Rules)
        {
            foreach (var dir in rule.Dirs)
            {
                var full = Path.Combine(repoRoot, dir.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(full)) continue;

                foreach (var file in Enumerate(full, rule.Exts))
                {
                    var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
                    var lines = File.ReadAllLines(file);
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (rule.SkipComments && IsCommentOrEmpty(lines[i])) continue;
                        if (!rule.Pattern.IsMatch(lines[i])) continue;
                        if (allow.Contains(rule.Id + "|" + rel)) continue;
                        if (rule.AllowFiles != null && rule.AllowFiles.Any(a => rel.EndsWith(a, StringComparison.OrdinalIgnoreCase))) continue;
                        result.Add(new ArchViolation(rule.Id, rel, i + 1, lines[i].Trim()));
                    }
                }
            }
        }

        result.AddRange(ScanSubscriptions(repoRoot));
        return result;
    }

    /// <summary>订阅必须成对退订：组件订了单例事件却没 -=，组件销毁后 handler 还挂在单例上（内存与跨页面泄漏）。</summary>
    private static IEnumerable<ArchViolation> ScanSubscriptions(string repoRoot)
    {
        var dir = Path.Combine(repoRoot, Path.Combine("src", "DD2OutfitEditor", "Web", "Components"));
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Enumerate(dir, [".razor"]))
        {
            var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            var lines = File.ReadAllLines(file);
            var text = string.Join('\n', lines);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in SubscribePattern.Matches(lines[i]))
                {
                    var target = m.Groups[1].Value;
                    var handler = m.Groups[2].Value;
                    var evt = target[(target.LastIndexOf('.') + 1)..];
                    // 只认事件名（Changed / LoadStarted）；`line += "x"`、`scrollTop += e.deltaY` 这类不算
                    if (!evt.EndsWith("Changed", StringComparison.Ordinal) && !evt.EndsWith("LoadStarted", StringComparison.Ordinal)) continue;
                    var unsub = new Regex(@"\b" + Regex.Escape(target) + @"\s*-=\s*" + Regex.Escape(handler) + @"\s*;");
                    if (!unsub.IsMatch(text))
                        yield return new ArchViolation("A14-ui-subscription", rel, i + 1, lines[i].Trim());
                }
            }
        }
    }

    private static IEnumerable<string> Enumerate(string dir, string[] exts)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)) continue;
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)) continue;
            if (exts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) yield return f;
        }
    }

    private static bool IsCommentOrEmpty(string line)
    {
        var t = line.TrimStart();
        return t.Length == 0 || t.StartsWith("//") || t.StartsWith("*") || t.StartsWith("/*");
    }

    /// <summary>规则表（--arch-lint 打印用；也方便给文档和测试对表）。</summary>
    public static IReadOnlyList<string> Describe() =>
        Rules.Select(r => $"{r.Id}  {r.Dirs[0].Replace("src/DD2OutfitEditor/", "")}  {r.Pattern}").ToArray();
}