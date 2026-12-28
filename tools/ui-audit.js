// UI 规范一致性审计（在真程序里跑，读的是渲染后的实际值）
//
// 用法：
//   1) 直接跑：./DD2OutfitEditor.exe --ui-audit            （离屏窗口加载完执行本脚本，打印 AUDIT 行并以退出码表示结果）
//      —— 已接进 tools/check.sh 第 7 步（可选步：无 WebView2 / 已有 GUI 实例在跑时跳过）
//   2) 或自己来：./DD2OutfitEditor.exe --headless → logs/app.log 里有 start http://127.0.0.1:<port>
//      浏览器打开该 URL，把本文件内容当表达式执行（或 python tools/cdp-eval.py -f tools/ui-audit.js）
//   3) 返回 textBad > 0 就是有按钮没跟上规格
//
// 判据来源：docs/ui-spec.md §3 控件规格表（按「按钮属于哪种控件」分别查，不再一刀切）：
//   .ui-btn               高 24（data-size="sm" → 20）/ 左右内边距 6 / 上下 0 / 字号 12 / 圆角 5
//   .ui-seg > button      高 24 / 左右 6 / 上下 0 / 字号 12（圆角归外框，不查）
//   .ui-seg--fill > button  min-height 24 / 左右 6 / 上下 3 / 字号 12（字放不下在段内折行）
//   .gatebox button       高 32(--h-gate-btn) / 左右 6 / 上下 0 / 字号 12 / 圆角 6（闸门卡自己的规格）
//   .lp-fgrid 格子里的 button  高 24 / 左右 6 / 上下 0 / 字号 12 / 圆角 0（左栏筛选满铺格子：直角、不留缝）
//   其它 button（不是 .ui-seg / .gatebox 的，如 .ui-btn / .tb-btn / .mq-npc-pick）按 .ui-btn 规格量（类名统一归 UiLint 管）
// 跳过：不可见的（浮层关着、宽或高 0）；例外类 wbtn / arrow / ui-x；无文字图标键
(function () {
    var EXCEPTIONS = ['wbtn', 'arrow', 'ui-x'];
    function num(v) { return parseFloat(v) || 0; }
    function near(a, b) { return Math.abs(a - b) <= 0.6; }
    var bad = [], n = 0;
    document.querySelectorAll('button').forEach(function (b) {
        var r = b.getBoundingClientRect();
        if (r.width < 1 || r.height < 1) return;          // 不可见（隐藏浮层里的）不查
        n++;
        var cls = (typeof b.className === 'string' ? b.className : '') || '';
        if (EXCEPTIONS.some(function (c) { return cls.indexOf(c) >= 0; })) return;
        var label = (b.textContent || '').replace(/[\s✕▶]/g, '');
        if (label.length === 0) return;                   // 图标键不套文字按钮规格
        var g = getComputedStyle(b);
        var kind, issues = [];
        var seg = b.closest('.ui-seg');
        if (b.closest('.gatebox')) kind = 'gate';
        else if (b.closest('.lp-fgrid')) kind = 'grid';
        else if (seg && seg.classList.contains('ui-seg--fill')) kind = 'seg-fill';
        else if (seg) kind = 'seg';
        else kind = 'btn';

        if (kind === 'gate') {
            if (!near(r.height, 32)) issues.push('h=' + Math.round(r.height));
            if (!near(num(g.borderRadius), 6)) issues.push('r=' + g.borderRadius);
            if (!near(num(g.paddingTop), 0)) issues.push('padT=' + g.paddingTop);
            if (!near(num(g.paddingLeft), 6)) issues.push('padL=' + g.paddingLeft);
            if (!near(num(g.fontSize), 12)) issues.push('fs=' + g.fontSize);
        } else if (kind === 'grid') {
            // 左栏满铺筛选格子里的控件（用户口径：直角、不留缝；线由栅格画，控件自己无描边）
            if (!near(r.height, 24)) issues.push('h=' + Math.round(r.height));
            if (!near(num(g.borderRadius), 0)) issues.push('r=' + g.borderRadius);
            if (!near(num(g.paddingTop), 0)) issues.push('padT=' + g.paddingTop);
            if (!near(num(g.paddingLeft), 6)) issues.push('padL=' + g.paddingLeft);
            if (!near(num(g.fontSize), 12)) issues.push('fs=' + g.fontSize);
        } else if (kind === 'seg' || kind === 'seg-fill') {
            if (kind === 'seg') {
                if (!near(r.height, 24)) issues.push('h=' + Math.round(r.height));
                if (!near(num(g.paddingTop), 0)) issues.push('padT=' + g.paddingTop);
            } else {
                if (r.height < 23.4) issues.push('h=' + Math.round(r.height));
                if (!near(num(g.paddingTop), 3)) issues.push('padT=' + g.paddingTop);
            }
            if (!near(num(g.paddingLeft), 6)) issues.push('padL=' + g.paddingLeft);
            if (!near(num(g.fontSize), 12)) issues.push('fs=' + g.fontSize);
        } else {
            // 不是 .ui-seg 也不是 .gatebox 的按钮（.ui-btn / .tb-btn / .mq-npc-pick …）都按 .ui-btn 规格度量；
            // 类名是否统一归 UiLint 管，这里只量渲染出来的值
            var sm = b.getAttribute('data-size') === 'sm';
            if (!near(r.height, sm ? 20 : 24)) issues.push('h=' + Math.round(r.height));
            if (!near(num(g.paddingTop), 0)) issues.push('padT=' + g.paddingTop);
            if (!near(num(g.paddingLeft), 6)) issues.push('padL=' + g.paddingLeft);
            if (!near(num(g.borderRadius), 5)) issues.push('r=' + g.borderRadius);
            if (!near(num(g.fontSize), 12)) issues.push('fs=' + g.fontSize);
        }
        if (issues.length) {
            bad.push({ cls: cls || '(无类)', kind: kind, txt: (b.textContent || '').trim().slice(0, 8), issues: issues });
        }
    });
    // 行高/对齐暂不固化：一行一行拆的时候再逐屏定（用户 2026-12-05 决定）
    return JSON.stringify({ total: n, textBad: bad.length, text: bad });
})();
