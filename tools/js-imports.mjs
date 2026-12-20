#!/usr/bin/env node
// js-imports.mjs —— 零依赖的 ES 模块图检查器（只用 node 内置模块）。
//
// 为什么要有它：check.sh 原来第 3 步只跑 `node --check`（纯语法）。语法合法但
// import 路径拼错、具名导入写错名字，照样能过语法关，一路走到运行期才炸；
// 而这些模块是手写的、没有打包器也没有类型检查，只有这里能拦住。
//
// 只做正则级扫描（不引 AST 库，仓库不装依赖、tools/ 下不许出现 node_modules）：
//   1. 每个「相对」import / export-from 的 specifier 必须解析到真实文件；
//   2. 每个具名导入（import { a, b as c }）与具名再导出（export { a } from）
//      必须在目标文件里真有同名导出（`b as c` 查 b；本地名 c 不查）。
// 非相对 specifier（如 'three'）一律跳过并完全不计数：本仓只有全局 THREE。
//
// 输出口径（父代理拿它做验收，别改格式）：
//   干净： js-imports: <files> files, <edges> edges, 0 problems         → exit 0
//   有问题：每行 `  ✗ <仓库相对路径>:<行号>  <说明>`，末行汇总            → exit 1
import { readFileSync, readdirSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const JS_DIR = join(ROOT, 'src', 'DD2OutfitEditor', 'wwwroot', 'js');

// 把注释抹成空格、但保留换行，这样「抹注释后的文本」与原文逐字节等长，
// 正则命中的 index 直接换算出的行号与编辑器里看到的一致。
// 必须跟踪字符串状态：'https://…' 里的 `//` 不是注释。
function stripComments(src) {
  const out = src.split('');
  let i = 0;
  const n = src.length;
  while (i < n) {
    const c = src[i];
    if (c === '/' && src[i + 1] === '/') {
      while (i < n && src[i] !== '\n') out[i++] = ' ';
    } else if (c === '/' && src[i + 1] === '*') {
      out[i++] = ' ';
      out[i++] = ' ';
      while (i < n && !(src[i] === '*' && src[i + 1] === '/')) {
        if (src[i] !== '\n') out[i] = ' ';
        i++;
      }
      if (i < n) {
        out[i++] = ' ';
        if (i < n) out[i++] = ' ';
      }
    } else if (c === '"' || c === "'" || c === '`') {
      const q = c;
      i++;
      while (i < n) {
        if (src[i] === '\\') {
          i += 2;
          continue;
        }
        if (src[i] === q) {
          i++;
          break;
        }
        i++;
      }
    } else {
      i++;
    }
  }
  return out.join('');
}

function walk(dir, acc) {
  for (const e of readdirSync(dir, { withFileTypes: true })) {
    const p = join(dir, e.name);
    if (e.isDirectory()) walk(p, acc);
    else if (e.isFile() && e.name.endsWith('.js')) acc.push(p);
  }
  return acc;
}

function relToRoot(p) {
  return relative(ROOT, p).split(sep).join('/');
}

const isRelative = spec => spec.startsWith('./') || spec.startsWith('../');

// 相对 specifier → 绝对路径；带扩展名的精确命中优先，其次补 .js / /index.js。
// 本仓全都是 './x.js' 写法，后两条只是为了别把合法写法当错。
function resolveSpecifier(fromFile, spec) {
  const base = resolve(dirname(fromFile), spec);
  const candidates = [base, base + '.js', join(base, 'index.js')];
  for (const cand of candidates) {
    try {
      if (readFileSync(cand)) return cand;
    } catch {
      /* 不存在就试下一个 */
    }
  }
  return null;
}

// 'a, b as c' → [{ imported: 'a', local: 'a' }, { imported: 'b', local: 'c' }]
// 导入 / 再导出两边都按「左边是目标里的名字」处理：b as c 只查 b，本地名 c 不查。
function parseNameList(text) {
  const out = [];
  for (const part of text.split(',')) {
    const t = part.trim();
    if (!t) continue;
    const m = /^([\w$]+)(?:\s+as\s+([\w$]+))?$/.exec(t);
    if (m) out.push({ imported: m[1], local: m[2] || m[1] });
  }
  return out;
}

// 一条语句里能出现的全部 shape。前缀 ^[ \t]* 保证只在行首起句的地方命中，
// 避免把代码中间的字样当语句；`[^}]*` 天生跨行，多行 import 也能吃下。
const PATTERNS = [
  {
    kind: 'import-named',
    re: /^[ \t]*import\s*\{([^}]*)\}\s*from\s*(['"])([^'"\n]+)\2/gm,
    spec: m => m[3],
    names: m => parseNameList(m[1]),
    check: true,
  },
  {
    kind: 'export-named-from',
    re: /^[ \t]*export\s*\{([^}]*)\}\s*from\s*(['"])([^'"\n]+)\2/gm,
    spec: m => m[3],
    names: m => parseNameList(m[1]),
    check: true,
  },
  {
    kind: 'import-default-named',
    // import def, { a, b as c } from '…'  —— 单独处理，否则会被下面几条全漏掉
    re: /^[ \t]*import\s+([\w$]+)\s*,\s*\{([^}]*)\}\s*from\s*(['"])([^'"\n]+)\3/gm,
    spec: m => m[4],
    names: m => parseNameList(m[2]),
    check: true,
  },
  {
    kind: 'import-default-ns',
    // import def, * as ns from '…'
    re: /^[ \t]*import\s+([\w$]+)\s*,\s*\*\s*as\s+([\w$]+)\s*from\s*(['"])([^'"\n]+)\3/gm,
    spec: m => m[4],
    names: () => [],
    check: false,
  },
  {
    kind: 'import-ns',
    re: /^[ \t]*import\s*\*\s*as\s+([\w$]+)\s*from\s*(['"])([^'"\n]+)\2/gm,
    spec: m => m[3],
    names: () => [],
    check: false, // 命名空间导入只要求文件存在，名字不查
  },
  {
    kind: 'import-default',
    re: /^[ \t]*import\s+([\w$]+)\s+from\s*(['"])([^'"\n]+)\2/gm,
    spec: m => m[3],
    names: () => [],
    check: false, // 默认导入只要求文件存在
  },
  {
    kind: 'import-bare',
    re: /^[ \t]*import\s*(['"])([^'"\n]+)\1/gm,
    spec: m => m[2],
    names: () => [],
    check: false, // 纯副作用导入
  },
  {
    kind: 'export-star',
    re: /^[ \t]*export\s*\*\s*(?:as\s+([\w$]+)\s*)?from\s*(['"])([^'"\n]+)\2/gm,
    spec: m => m[3],
    names: () => [],
    check: false,
  },
];

// 本文件自己声明的导出（不含 from 再导出）。
// 声明式导出可能一次带好几个名字（export let scene, camera, root …），
// 所以不能只抓第一个标识符——漏抓会让 scene.js 那类文件被误报「缺少导出」。
const DECL_RE = /^[ \t]*export\s+(?:async\s+)?(function\s*\*?|class|const|let|var)\s+([^\n;]*)/gm;
const LOCAL_BRACE_RE = /^[ \t]*export\s*\{([^}]*)\}(?!\s*from)/gm; // 本地再导出：export { a, b as c };

// 在括号 / 方括号 / 花括号之外按逗号切开，取每一段开头的标识符。
// 只在一行内做：跨行对象字面量里的逗号不是声明分隔符。
function declaratorNames(kind, text) {
  if (/^(function|class)/.test(kind)) {
    const m = /^([\w$]+)/.exec(text);
    return m ? [m[1]] : [];
  }
  const parts = [];
  let depth = 0;
  let cur = '';
  for (const ch of text) {
    if (ch === '(' || ch === '[' || ch === '{') depth++;
    else if (ch === ')' || ch === ']' || ch === '}') depth--;
    if (ch === ',' && depth === 0) {
      parts.push(cur);
      cur = '';
    } else {
      cur += ch;
    }
  }
  parts.push(cur);
  const out = [];
  for (const part of parts) {
    const m = /^\s*([\w$]+)\s*(?:=|$)/.exec(part);
    if (m) out.push(m[1]);
  }
  return out;
}

const KIND_LABEL = {
  'import-named': 'import',
  'import-default-named': 'import',
  'import-default-ns': 'import',
  'import-ns': 'import * as',
  'import-default': 'import',
  'import-bare': 'import',
  'export-named-from': 'export … from',
  'export-star': 'export * from',
};

const DEFAULT_RE = /^[ \t]*export\s+default\b/gm;

function lineOf(src, index) {
  let line = 1;
  for (let i = 0; i < index; i++) if (src.charCodeAt(i) === 10) line++;
  return line;
}

function parseModule(file) {
  const cached = modCache.get(file);
  if (cached !== undefined) return cached;
  const src = stripComments(readFileSync(file, 'utf8'));
  const edges = []; // import / export-from 语句
  const localNames = new Set();
  let hasDefault = false;

  for (const p of PATTERNS) {
    p.re.lastIndex = 0;
    let m;
    while ((m = p.re.exec(src)) !== null) {
      edges.push({
        kind: p.kind,
        spec: p.spec(m),
        line: lineOf(src, m.index),
        names: p.names(m),
        check: p.check,
      });
    }
  }

  for (const re of [DECL_RE, LOCAL_BRACE_RE]) {
    re.lastIndex = 0;
    let m;
    while ((m = re.exec(src)) !== null) {
      if (re === LOCAL_BRACE_RE && m[1] !== undefined) {
        for (const nm of parseNameList(m[1])) localNames.add(nm.local);
      } else if (re === DECL_RE && m[2] !== undefined) {
        for (const nm of declaratorNames(m[1], m[2])) localNames.add(nm);
      }
    }
  }

  DEFAULT_RE.lastIndex = 0;
  if (DEFAULT_RE.test(src)) hasDefault = true;

  edges.sort((a, b) => a.line - b.line);
  const result = { file, src, edges, localNames, hasDefault };
  modCache.set(file, result);
  return result;
}

// 一个文件对外可见的导出名。`export { a } from './x.js'` 把 a 算进来；
// `export * from './x.js'` 会把目标的导出递归并进来（这才是 ESM 语义，也能查出
// 透传链上的错名）。只有「目标解析不动」或「出现环形 export *」时才退化成通配，
// 那种情况下具名检查放过，免得误报。
const exportCache = new Map();
const modCache = new Map();

function exportsOf(file, stack = new Set()) {
  if (exportCache.has(file)) return exportCache.get(file);
  if (stack.has(file)) return { names: new Set(), wildcard: true }; // 环，别递归下去
  const mod = parseModule(file);
  const names = new Set(mod.localNames);
  if (mod.hasDefault) names.add('default');
  let wildcard = false;
  stack.add(file);
  for (const e of mod.edges) {
    if (!isRelative(e.spec)) continue;
    if (e.kind === 'export-named-from') {
      for (const nm of e.names) names.add(nm.local);
    } else if (e.kind === 'export-star') {
      const target = resolveSpecifier(file, e.spec);
      if (!target) {
        wildcard = true;
        continue;
      }
      const sub = exportsOf(target, stack);
      for (const nm of sub.names) names.add(nm);
      if (sub.wildcard) wildcard = true;
    }
  }
  stack.delete(file);
  const result = { names, wildcard };
  exportCache.set(file, result);
  return result;
}

function main() {
  let files = [];
  try {
    files = walk(JS_DIR, []).sort();
  } catch {
    files = [];
  }

  const problems = [];
  let edges = 0;

  if (files.length === 0) {
    problems.push({
      where: `${relToRoot(JS_DIR)}:0`,
      msg: 'js 目录下一个 .js 都没扫到（路径改了？这一步正在空转）',
    });
  }

  for (const file of files) {
    const mod = parseModule(file);
    const where = relToRoot(file);
    for (const e of mod.edges) {
      if (!isRelative(e.spec)) continue; // 'three' 之类：本仓只有全局 THREE，跳过
      const target = resolveSpecifier(file, e.spec);
      if (!target) {
        problems.push({
          where: `${where}:${e.line}`,
          msg: `无法解析 ${KIND_LABEL[e.kind] || e.kind} 的目标 '${e.spec}'（文件不存在）`,
        });
        continue;
      }
      edges++;
      if (!e.check) continue;
      const exp = exportsOf(target);
      if (exp.wildcard) continue; // 目标有 export * from，静态无法穷举
      for (const nm of e.names) {
        if (!exp.names.has(nm.imported)) {
          problems.push({
            where: `${where}:${e.line}`,
            msg: `缺少导出 ${nm.imported}（来自 '${e.spec}'）`,
          });
        }
      }
    }
  }

  problems.sort((a, b) => a.where.localeCompare(b.where));

  const lines = [];
  for (const p of problems) lines.push(`  \u2717 ${p.where}  ${p.msg}`);
  lines.push(
    `js-imports: ${files.length} files, ${edges} edges, ${problems.length} problems`,
  );
  process.stdout.write(lines.join('\n') + '\n');
  if (problems.length > 0) process.exitCode = 1;
}

main();
