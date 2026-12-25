// UI 清理检查（node，零依赖）：死 CSS / 孤儿 Razor 组件 / 没人用的 JS 导出。
//
// 用法：
//   node tools/ui-clean.mjs                 查一遍；新出现的项（不在基线里）直接非 0 退出
//   node tools/ui-clean.mjs --write-baseline 把当前结果写成基线（迁移/清理后收紧用）
//
// 口径（与 ui-lint 的 over-baseline 同款：只减不增）：
//   dead-css       `wwwroot/ui/*.css` 里定义的类，在任何 Razor 标记 / C# / JS 文本、或其它 CSS 文件
//                  （含面板 <style>）的选择器里都没出现过 → 死样式。（面板 <style> 里的死样式由
//                  UiLint 的 css-orphan 管；这里补的是 wwwroot/ui/*.css 这块盲区。）
//                  动态拼接的类（`'rsz-' + x` 这种）按前缀豁免，同 UiLint.DynamicPrefix。
//   orphan-razor   `Web/Components/**/*.razor` 里，除 `@page` 路由页和入口（App/Routes/MainLayout/_Imports）
//                  外，文件名在本文件之外没有任何引用（`<Foo`、`@layout Foo`、C# `nameof(Foo)` 都算）。
//   unused-export  `wwwroot/js/**/*.js` 里 `export function/const/...` 的名字，在其它 JS / Razor / C# /
//                  tools/*.mjs 里都找不到引用（含 `window.__dd2Island` 挂出去的名字）。
//
// 基线文件：tools/ui-clean.baseline（每行一条 finding 键，# 开头注释）。只许减不许增。

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const APP = path.join(ROOT, 'src', 'DD2OutfitEditor');
const WEB = path.join(APP, 'Web');
const COMPONENTS = path.join(WEB, 'Components');
const UI_CSS_DIR = path.join(APP, 'wwwroot', 'ui');
const JS_DIR = path.join(APP, 'wwwroot', 'js');
const BASELINE = path.join(ROOT, 'tools', 'ui-clean.baseline');
const SKIP_DIRS = new Set(['bin', 'obj', 'node_modules', '.git']);
const rel = (p) => path.relative(ROOT, p).replace(/\\/g, '/');

function walk(dir, exts) {
  const out = [];
  if (!fs.existsSync(dir)) return out;
  const stack = [dir];
  while (stack.length) {
    const cur = stack.pop();
    let entries;
    try { entries = fs.readdirSync(cur, { withFileTypes: true }); } catch { continue; }
    for (const e of entries) {
      const p = path.join(cur, e.name);
      if (e.isDirectory()) { if (!SKIP_DIRS.has(e.name)) stack.push(p); continue; }
      if (exts.some((x) => e.name.toLowerCase().endsWith(x))) out.push(p);
    }
  }
  return out.sort();
}

const read = (p) => { try { return fs.readFileSync(p, 'utf8'); } catch { return ''; } };

// Razor 去掉 <style>…</style>（样式块里出现的类名是「定义」，不是「使用」）
function stripStyleBlocks(text) {
  return text.replace(/<style\b[^>]*>[\s\S]*?<\/style>/gi, ' ');
}

// CSS 文本 → 选择器里出现的类名集合（去掉注释 / 字符串 / url()，只解析 rule prelude，@规则 prelude 跳过）
function cssClasses(css) {
  let s = css.replace(/\/\*[\s\S]*?\*\//g, '');
  s = s.replace(/"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'/g, '""');
  s = s.replace(/url\([^)]*\)/gi, 'url()');
  const classes = new Set();
  let buf = '';
  for (const ch of s) {
    if (ch === '{') {
      const prelude = buf.trim();
      buf = '';
      if (!prelude || prelude.startsWith('@')) continue;      // @media / @keyframes 的前导不是选择器
      for (const m of prelude.matchAll(/\.(-?[A-Za-z_][A-Za-z0-9_-]*)/g)) classes.add(m[1]);
    } else if (ch === '}') {
      buf = '';
    } else {
      buf += ch;
    }
  }
  return classes;
}

const escapeRe = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const hasToken = (text, name) => new RegExp(`(?<![A-Za-z0-9_-])${escapeRe(name)}(?![A-Za-z0-9_-])`).test(text);

// ── 收集 ────────────────────────────────────────────────────────────────
const razorFiles = walk(COMPONENTS, ['.razor']);
const uiCssFiles = walk(UI_CSS_DIR, ['.css']);
const jsFiles = walk(JS_DIR, ['.js']);

// 「使用」文本：所有 Razor（去 style 块）/ C# / JS / HTML
const usageTexts = [];
for (const f of walk(APP, ['.razor', '.cs', '.js', '.html'])) usageTexts.push(stripStyleBlocks(read(f)));
const allUsage = usageTexts.join('\n');
// 动态拼接前缀：`'rsz-' + x` / `'foo-' + n`
const dynamicPrefixes = new Set();
for (const m of allUsage.matchAll(/['"]([^'"\n]*[-_])['"]\s*\+/g)) dynamicPrefixes.add(m[1]);

// 各源里的「选择器类名」：wwwroot/ui/*.css + 每个面板 <style>
const cssSources = [];
for (const f of uiCssFiles) cssSources.push({ key: rel(f), classes: cssClasses(read(f)) });
for (const f of razorFiles) {
  const text = read(f);
  const m = text.match(/<style\b[^>]*>([\s\S]*?)<\/style>/i);
  if (m) cssSources.push({ key: rel(f) + '#style', classes: cssClasses(m[1]) });
}

// ── 1) 死 CSS（wwwroot/ui/*.css） ─────────────────────────────────────────
const deadCss = [];
for (const src of cssSources) {
  if (!src.key.startsWith('src/DD2OutfitEditor/wwwroot/ui/')) continue;
  for (const cls of [...src.classes].sort()) {
    let used = hasToken(allUsage, cls);
    if (!used) {
      for (const other of cssSources) {
        if (other.key !== src.key && other.classes.has(cls)) { used = true; break; }
      }
    }
    if (!used) {
      for (const p of dynamicPrefixes) if (cls.startsWith(p)) { used = true; break; }
    }
    if (!used) deadCss.push(`dead-css|${src.key}|.${cls}`);
  }
}

// ── 2) 孤儿 Razor 组件 ────────────────────────────────────────────────────
const ENTRY = new Set(['_Imports', 'App', 'Routes', 'MainLayout']);
const textFiles = walk(APP, ['.razor', '.cs', '.html', '.js']);
const fileTexts = new Map(textFiles.map((f) => [f, read(f)]));
const orphanRazor = [];
for (const f of razorFiles) {
  const base = path.basename(f, '.razor');
  if (ENTRY.has(base)) continue;
  const self = read(f);
  if (/^\s*@page\b/m.test(self)) continue;      // 路由页：按 URL 进，不需要被别的组件引用
  let referenced = false;
  for (const [other, text] of fileTexts) {
    if (other === f) continue;
    if (hasToken(text, base)) { referenced = true; break; }
  }
  if (!referenced) orphanRazor.push(`orphan-razor|${rel(f)}`);
}

// ── 3) 没人用的 JS 导出 ───────────────────────────────────────────────────
const jsTexts = new Map();
for (const f of jsFiles) jsTexts.set(f, read(f));
// 导入方能出现的地方：其它 JS + Razor（去 style）/ C# / tools/*.mjs / tools/*.js
const consumerTexts = new Map();
for (const f of [...walk(APP, ['.razor', '.cs', '.html']), ...walk(path.join(ROOT, 'tools'), ['.mjs', '.js'])]) {
  if (jsFiles.includes(f)) continue;
  consumerTexts.set(f, stripStyleBlocks(read(f)));
}
for (const [f, text] of jsTexts) consumerTexts.set(f, text);
const unusedExport = [];
for (const f of jsFiles) {
  const text = jsTexts.get(f);
  const names = new Set();
  for (const m of text.matchAll(/^\s*export\s+(?:default\s+)?(?:async\s+)?(?:function|const|let|var|class)\s+([A-Za-z_$][\w$]*)/gm)) names.add(m[1]);
  for (const m of text.matchAll(/^\s*export\s*\{([^}]*)\}/gm)) {
    for (const part of m[1].split(',')) {
      const t = part.trim();
      if (!t) continue;
      const as = t.split(/\s+as\s+/);
      names.add((as[1] || as[0]).trim());
    }
  }
  for (const name of [...names].sort()) {
    let used = false;
    for (const [other, otext] of consumerTexts) {
      if (other === f) continue;
      if (hasToken(otext, name)) { used = true; break; }
    }
    if (!used) unusedExport.push(`unused-export|${rel(f)}|${name}`);
  }
}

// ── 汇总 / 基线 ───────────────────────────────────────────────────────────
const findings = [...new Set([...deadCss, ...orphanRazor, ...unusedExport])].sort();
const counts = {
  deadCss: deadCss.length,
  orphanRazor: orphanRazor.length,
  unusedExport: unusedExport.length,
};
const writeBaseline = process.argv.includes('--write-baseline');

if (writeBaseline) {
  const head = [
    '# UI 清理检查基线（tools/ui-clean.mjs）：每行一条 finding 键。只许减，不许加。',
    '# 键格式：dead-css|<css相对路径>|.<类名> · orphan-razor|<razor相对路径> · unused-export|<js相对路径>|<名字>',
    '# 迁移/清理掉一处后跑 node tools/ui-clean.mjs --write-baseline 收紧。',
  ];
  fs.writeFileSync(BASELINE, head.concat(findings).join('\n') + '\n', 'utf8');
  console.log(`baseline -> ${rel(BASELINE)} (dead-css=${counts.deadCss}, orphan-razor=${counts.orphanRazor}, unused-export=${counts.unusedExport})`);
  process.exit(0);
}

const base = new Set();
if (fs.existsSync(BASELINE)) {
  for (const raw of read(BASELINE).split(/\r?\n/)) {
    const line = raw.trim();
    if (line && !line.startsWith('#')) base.add(line);
  }
}
const newOnes = findings.filter((f) => !base.has(f));
const stale = [...base].filter((b) => !findings.includes(b));
console.log(`ui-clean: dead-css=${counts.deadCss}, orphan-razor=${counts.orphanRazor}, unused-export=${counts.unusedExport}; over baseline=${newOnes.length}, stale=${stale.length}`);
if (newOnes.length) {
  console.log('  NEW（不在基线里，必须清掉或按流程处理，别往基线里加）：');
  for (const k of newOnes.slice(0, 40)) console.log('    ' + k);
  if (newOnes.length > 40) console.log(`    … 还有 ${newOnes.length - 40} 条`);
  process.exit(1);
}
if (stale.length) console.log(`  （基线里有 ${stale.length} 条已清掉，可跑 node tools/ui-clean.mjs --write-baseline 收紧）`);
process.exit(0);
