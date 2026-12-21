using System.Text.RegularExpressions;

namespace DD2OutfitEditor.Core;

public sealed record UiViolation(string File, int Line, string Rule, string Text);

/// <summary>
/// UI 规范静态检查（防「写着写着又裸写」）。
///
/// 规则只查**会产生技术债**的写法，不查风格偏好：
///   bare-select      面板里直接写 &lt;select&gt;  → 应该用 &lt;UiSelect&gt;
///   bare-option      &lt;option&gt; 子节点写进 UiSelect → 下拉已自绘，候选走 Options（SelectOption 列表）
///   bare-range       &lt;input type="range"&gt;     → 应该用 &lt;UiSlider&gt;
///   bare-checkbox    &lt;input type="checkbox"&gt;  → 应该用 &lt;UiCheck&gt;
///                    （bare-* 只看 Razor 标记：&lt;style&gt; 里的 CSS 选择器与 &lt;script&gt; 里 JS 拼的
///                      HTML 不是面板控件，不算违规）
///   hardcoded-color  &lt;style&gt; 里出现 #RRGGBB      → 应该用 var(--…)
///   px-spacing       &lt;style&gt; 里 padding/margin/gap 写死 px → 应该用 var(--sp-*)
///   px-font          &lt;style&gt; 里 font-size 写死 px       → 应该用 var(--fs-*)
///   px-size          &lt;style&gt; 里 width/height/列宽 写死 px → 应该用 var(--…)/calc()
///   stroke-color-in-text  文字色里用描边系 token（--accent / --line* / --ok-line / --sb-thumb*）→ 描边绿只许上框线（.arrow 箭头除外）
///   text-color-in-frame   框线（border* / outline* / box-shadow）里用文字绿（--fg / --accent-fg / --ok）→ 文字绿只许上字
///
/// 存量按「文件 + 规则 + 次数」记在 UiLint.allow 里当基线，**只允许减少**：
/// 新增裸写会让测试直接失败；迁移掉一处就把基线下调一处。
/// 只扫 Web/Components 下的面板，Ui/ 目录（组件本体）和 wwwroot 的 css 不受限。
/// </summary>
public static partial class UiLint
{
    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b")]
    private static partial Regex HexColor();

    /// <summary>padding / margin / gap 里出现 px 字面量（var(--sp-*) 不算）。</summary>
    [GeneratedRegex(@"\b(padding|margin|gap)(-[a-z]+)?\s*:\s*[^;]*?\d+(\.\d+)?px\b")]
    private static partial Regex PxSpacing();

    /// <summary>font-size 里出现 px 字面量（var(--fs-*) 不算）。</summary>
    /// <summary>尺寸类属性里的 px 字面量：padding/gap 由 PxSpacing 管，这里管框的大小。</summary>
    [GeneratedRegex(@"\b(width|height|min-width|min-height|max-width|max-height|grid-template-columns|flex-basis)\s*:\s*[^;]*?\d+(\.\d+)?px\b")]
    private static partial Regex PxSize();

    [GeneratedRegex(@"\bfont-size\s*:\s*[^;]*?\d+(\.\d+)?px\b")]
    private static partial Regex PxFont();

    /// <summary>文字色（color / -webkit-text-fill-color）里出现描边系 token：描边绿只许上框线。</summary>
    [GeneratedRegex(@"(?<![-\w])(color|-webkit-text-fill-color)\s*:\s*[^;{}]*?\bvar\(--(accent|line|line-hi|line-soft|ok-line|sb-thumb|sb-thumb-hi)\)")]
    private static partial Regex StrokeColorInText();

    /// <summary>框线（border* / outline* / box-shadow）里出现文字绿 token（--fg / --accent-fg / --ok）：文字绿只许上字。</summary>
    [GeneratedRegex(@"\b(box-shadow|outline|border(-top|-right|-bottom|-left)?(-color)?)\s*:\s*[^;{}]*?\bvar\(--(fg|accent-fg|ok)\)")]
    private static partial Regex TextColorInFrame();

    /// <summary>class="..." 属性值（含 Razor 表达式，后面按 token 过滤）。</summary>
    [GeneratedRegex("class=\"([^\"]*)\"")]
    private static partial Regex ClassAttr();

    /// <summary>样式里的类选择器，只取「小写带连字符」这种本地面板类（on/sel/hl 这类状态词不参与）。</summary>
    [GeneratedRegex(@"\.([a-z][a-z0-9]*(?:-[a-z0-9]+)+)\b")]
    private static partial Regex LocalClass();

    /// <summary>JS/C# 里 'rsz rsz-' + edge 这种半截类名。</summary>
    [GeneratedRegex("['\"]([^'\"]*-)['\"]?\\s*\\+")]
    private static partial Regex DynamicPrefix();

    /// <summary>从任意文本里挑出本地面板类的 token。</summary>
    [GeneratedRegex(@"\b([a-z][a-z0-9]*(?:-[a-z0-9]+)+)\b")]
    private static partial Regex LocalToken();

    public static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "DD2OutfitEditor", "Web", "Components")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    /// <summary>要检查的面板文件（相对仓库根，正斜杠）。</summary>
    public static IEnumerable<string> PanelFiles(string repoRoot)
    {
        var root = Path.Combine(repoRoot, "src", "DD2OutfitEditor", "Web", "Components");
        if (!Directory.Exists(root)) yield break;
        foreach (var file in Directory.EnumerateFiles(root, "*.razor", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            // 组件本体（Ui/）与布局壳不归这些规则管
            if (rel.Contains("/Components/Ui/")) continue;
            yield return rel;
        }
    }

    public static IReadOnlyList<UiViolation> Scan(string repoRoot)
    {
        var list = new List<UiViolation>();
        foreach (var rel in PanelFiles(repoRoot))
        {
            var path = Path.Combine(repoRoot, rel);
            string[] lines;
            try { lines = File.ReadAllLines(path); } catch { continue; }

            var inStyle = false;
            var inScript = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var lineNo = i + 1;

                if (line.Contains("<style", StringComparison.Ordinal)) inStyle = true;
                if (line.Contains("<script", StringComparison.Ordinal)) inScript = true;

                // 裸控件只查 Razor 标记区：CSS 选择器（input[type="range"]）与 JS 字符串里的
                // HTML 片段（关闭询问弹窗的 checkbox）都不是面板控件
                if (!inStyle && !inScript)
                {
                    if (line.Contains("<select", StringComparison.Ordinal))
                        list.Add(new UiViolation(rel, lineNo, "bare-select", line.Trim()));
                    if (line.Contains("<option", StringComparison.Ordinal))
                        list.Add(new UiViolation(rel, lineNo, "bare-option", line.Trim()));
                    if (line.Contains("type=\"range\"", StringComparison.Ordinal))
                        list.Add(new UiViolation(rel, lineNo, "bare-range", line.Trim()));
                    if (line.Contains("type=\"checkbox\"", StringComparison.Ordinal))
                        list.Add(new UiViolation(rel, lineNo, "bare-checkbox", line.Trim()));
                }

                if (inStyle && HexColor().IsMatch(line))
                    list.Add(new UiViolation(rel, lineNo, "hardcoded-color", line.Trim()));
                if (inStyle && PxSpacing().IsMatch(line))
                    list.Add(new UiViolation(rel, lineNo, "px-spacing", line.Trim()));
                if (inStyle && PxFont().IsMatch(line))
                    list.Add(new UiViolation(rel, lineNo, "px-font", line.Trim()));
                if (inStyle && PxSize().IsMatch(line))
                    list.Add(new UiViolation(rel, lineNo, "px-size", line.Trim()));

                if (line.Contains("</style>", StringComparison.Ordinal)) inStyle = false;
                if (line.Contains("</script>", StringComparison.Ordinal)) inScript = false;
            }
        }

        list.AddRange(ScanClasses(repoRoot));
        list.AddRange(ScanTokenRoles(repoRoot));
        return list;
    }

    /// <summary>
    /// token 角色检查（用户口径：字色只有一个绿，描边绿只上框线；两边的定义必须被机器守住，不能只写在注释里）：
    ///   stroke-color-in-text  color / -webkit-text-fill-color 里出现描边系 token（--accent / --line* / --ok-line / --sb-thumb*）；
    ///                         唯一例外：`.arrow` 箭头字形（用户口径「箭头统一描边绿」）。
    ///   text-color-in-frame   border* / outline* / box-shadow 里出现文字绿（--fg / --accent-fg / --ok）；
    ///                         灰色 --fg-dim / --fg-off 不算（灰没有独立框线 token）。
    /// 扫面板 &lt;style&gt; 与 wwwroot/ui/*.css（原先 ui-lint 只看面板，wwwroot 的 css 是盲区）。
    /// </summary>
    public static IReadOnlyList<UiViolation> ScanTokenRoles(string repoRoot)
    {
        var list = new List<UiViolation>();
        var sources = new List<(string Rel, string Css, int LineOffset)>();
        foreach (var rel in PanelFiles(repoRoot))
        {
            var text = ReadAll(Path.Combine(repoRoot, rel));
            if (text == null) continue;
            var style = StylePart(text);
            if (style.Length == 0) continue;
            var startAt = text.IndexOf("<style", StringComparison.Ordinal);
            sources.Add((rel, style, text[..startAt].Count(c => c == '\n')));
        }
        foreach (var css in EnumerateUiCss(repoRoot))
        {
            var text = ReadAll(css);
            if (text == null) continue;
            sources.Add((Path.GetRelativePath(repoRoot, css).Replace('\\', '/'), text, 0));
        }

        foreach (var (rel, css, lineOffset) in sources)
        {
            var lines = css.Replace("\r\n", "\n").Split('\n');
            var selector = "";
            for (var i = 0; i < lines.Length; i++)
            {
                var lineNo = lineOffset + i + 1;
                var buf = new System.Text.StringBuilder();
                var sel = selector;

                void CheckDecl(string decls)
                {
                    if (decls.Length == 0) return;
                    if (StrokeColorInText().IsMatch(decls) && !sel.Contains(".arrow", StringComparison.Ordinal))
                        list.Add(new UiViolation(rel, lineNo, "stroke-color-in-text", decls.Trim()));
                    if (TextColorInFrame().IsMatch(decls))
                        list.Add(new UiViolation(rel, lineNo, "text-color-in-frame", decls.Trim()));
                }

                foreach (var ch in lines[i])
                {
                    if (ch == '{')
                    {
                        sel = buf.ToString().Trim();
                        buf.Clear();
                    }
                    else if (ch == '}')
                    {
                        CheckDecl(buf.ToString());
                        buf.Clear();
                        sel = "";
                    }
                    else
                    {
                        buf.Append(ch);
                    }
                }
                CheckDecl(buf.ToString());
                selector = sel;
            }
        }
        return list;
    }

    /// <summary>
    /// 类名双向核对：
    ///   css-orphan     &lt;style&gt; 里定义了、但标记和 JS 都没用到的类（死样式）
    ///   css-undefined  标记里用到的本地面板类，没有任何 &lt;style&gt; 或 controls.css 定义它
    /// 只认「小写 + 连字符」的本地面板类（pf-/lp-/bp-/mq-…），状态词（on/sel/hl/chg）不参与，避免误报。
    /// </summary>
    public static IReadOnlyList<UiViolation> ScanClasses(string repoRoot)
    {
        var files = PanelFiles(repoRoot).ToList();

        // 全局定义：所有面板 <style> + wwwroot/ui/*.css
        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rel in files)
        {
            var text = ReadAll(Path.Combine(repoRoot, rel));
            if (text == null) continue;
            var style = StylePart(text);
            foreach (Match m in LocalClass().Matches(style)) defined.Add(m.Groups[1].Value);
        }
        foreach (var css in EnumerateUiCss(repoRoot))
            foreach (Match m in LocalClass().Matches(ReadAll(css) ?? "")) defined.Add(m.Groups[1].Value);

        // 全局使用：所有面板的 class="..." + Ui 组件本体渲染的类（UiSelect → ui-select、UiSlider → ui-range）
        // + wwwroot/js 里的字符串
        var used = new HashSet<string>(StringComparer.Ordinal);
        var markupTexts = new List<string>();
        foreach (var rel in files)
        {
            var text = ReadAll(Path.Combine(repoRoot, rel));
            if (text == null) continue;
            // 只看 </style> 之后的部分：标记 + @code + 内联 <script>
            var markup = MarkupPart(text);
            markupTexts.Add(markup);
            foreach (Match t in LocalToken().Matches(markup)) used.Add(t.Groups[1].Value);
        }
        var uiRoot = Path.Combine(repoRoot, "src", "DD2OutfitEditor", "Web", "Components", "Ui");
        if (Directory.Exists(uiRoot))
        {
            foreach (var f in Directory.EnumerateFiles(uiRoot, "*.razor"))
            {
                var text = ReadAll(f);
                if (text == null) continue;
                // Ui/ 组件本体是共享控件：它渲染的类（ui-select / ui-range / ui-btn …）
                // 面板的布局规则（.mq-frow > .ui-select）要能引用，不能当死样式
                foreach (Match t in LocalToken().Matches(text)) used.Add(t.Groups[1].Value);
            }
        }
        var dynamicPrefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in EnumerateJs(repoRoot).Concat(EnumerateCs(repoRoot))
                     .Select(f => ReadAll(f)).Concat(markupTexts))
        {
            if (text == null) continue;
            foreach (Match m in LocalToken().Matches(text)) used.Add(m.Groups[1].Value);
            // 'rsz rsz-' + edge 这类拼接：记下 "rsz-" 这样的前缀
            foreach (Match m in DynamicPrefix().Matches(text))
            {
                var parts = m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) dynamicPrefixes.Add(parts[^1]);
            }
        }

        bool PossiblyUsed(string cls) =>
            used.Contains(cls) || dynamicPrefixes.Any(prefix => cls.StartsWith(prefix, StringComparison.Ordinal));

        var list = new List<UiViolation>();
        foreach (var rel in files)
        {
            var text = ReadAll(Path.Combine(repoRoot, rel));
            if (text == null) continue;
            var lines = text.Replace("\r\n", "\n").Split('\n');

            var styleStart = Array.FindIndex(lines, l => l.Contains("<style", StringComparison.Ordinal));
            var styleEnd = Array.FindIndex(lines, l => l.Contains("</style>", StringComparison.Ordinal));
            if (styleEnd < 0) styleEnd = lines.Length - 1;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var inStyle = styleStart >= 0 && i >= styleStart && i <= styleEnd;

                // 死样式：本行定义了类，但整个项目没有任何标记 / JS 用到它
                if (inStyle)
                {
                    foreach (Match m in LocalClass().Matches(line))
                    {
                        var cls = m.Groups[1].Value;
                        if (!PossiblyUsed(cls)) list.Add(new UiViolation(rel, i + 1, "css-orphan", cls));
                    }
                }

                // 未定义：标记里用了本地面板类，但没有任何地方定义它
                if (line.Contains("class=\"", StringComparison.Ordinal))
                {
                    foreach (Match m in ClassAttr().Matches(line))
                        foreach (Match t in LocalToken().Matches(m.Groups[1].Value))
                            if (!defined.Contains(t.Groups[1].Value))
                                list.Add(new UiViolation(rel, i + 1, "css-undefined", t.Groups[1].Value));
                }
            }
        }
        return list;
    }

    private static string? ReadAll(string path)
    {
        try { return File.ReadAllText(path); } catch { return null; }
    }

    private static string StylePart(string text)
    {
        var start = text.IndexOf("<style", StringComparison.Ordinal);
        var end = text.IndexOf("</style>", StringComparison.Ordinal);
        return start >= 0 && end > start ? text[start..end] : "";
    }

    private static string MarkupPart(string text)
    {
        var start = text.IndexOf("</style>", StringComparison.Ordinal);
        return start >= 0 ? text[(start + 8)..] : text;
    }

    private static IEnumerable<string> EnumerateUiCss(string repoRoot)
    {
        var dir = Path.Combine(repoRoot, "src", "DD2OutfitEditor", "wwwroot", "ui");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.css") : [];
    }

    private static IEnumerable<string> EnumerateCs(string repoRoot)
    {
        var dir = Path.Combine(repoRoot, "src", "DD2OutfitEditor");
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            : [];
    }

    private static IEnumerable<string> EnumerateJs(string repoRoot)
    {
        var dir = Path.Combine(repoRoot, "src", "DD2OutfitEditor", "wwwroot", "js");
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.js", SearchOption.AllDirectories)
            : [];
    }

    /// <summary>读基线文件：每行 `相对路径|规则|次数`，# 开头是注释。</summary>
    public static Dictionary<string, int> LoadBaseline(string allowPath)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(allowPath)) return map;
        foreach (var raw in File.ReadAllLines(allowPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split('|');
            if (parts.Length < 3) continue;
            if (int.TryParse(parts[2].Trim(), out var n))
                map[parts[0].Trim() + "|" + parts[1].Trim()] = n;
        }
        return map;
    }

    /// <summary>超出基线的违规（这才是让测试失败的东西）。</summary>
    public static IReadOnlyList<UiViolation> Excess(string repoRoot, string allowPath)
    {
        var baseline = LoadBaseline(allowPath);
        var actual = Scan(repoRoot)
            .GroupBy(v => v.File + "|" + v.Rule, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var over = new List<UiViolation>();
        foreach (var (key, items) in actual)
        {
            baseline.TryGetValue(key, out var allowed);
            if (items.Count <= allowed) continue;
            // 只报超出的那几条，方便定位
            over.AddRange(items.OrderBy(v => v.Line).Skip(allowed));
        }
        return over.OrderBy(v => v.File, StringComparer.Ordinal).ThenBy(v => v.Line).ToArray();
    }

    /// <summary>生成基线文件内容（迁移后重跑用）。</summary>
    public static string BuildBaselineText(string repoRoot)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# UI 规范检查基线：`相对路径|规则|允许次数`。只减不增。");
        sb.AppendLine("# 迁移掉一处就把次数改小；新增裸控件请改成用 Ui/*.razor 组件，不要往这里加行。");
        foreach (var g in Scan(repoRoot)
                     .GroupBy(v => v.File + "|" + v.Rule, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.AppendLine($"{g.Key}|{g.Count()}");
        }
        return sb.ToString();
    }
}
