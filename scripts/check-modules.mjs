/* 模块契约检查：每个 import { a, b } 里列的名字，必须真的在目标文件里 export。
   用法：node scripts/check-modules.mjs [wwwroot 目录] */

import { readFileSync, readdirSync, statSync, existsSync } from 'node:fs';
import { join, dirname, resolve, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = resolve(process.argv[2] || join(here, '..', 'src', 'DD2OutfitEditor', 'wwwroot', 'js'));

function walk(dir, out = []) {
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (statSync(p).isDirectory()) walk(p, out);
    else if (name.endsWith('.js')) out.push(p);
  }
  return out;
}

const files = walk(root);
const exportsOf = new Map();

for (const f of files) {
  const src = readFileSync(f, 'utf8');
  const names = new Set();
  for (const m of src.matchAll(/export\s+(?:async\s+)?function\s+([A-Za-z_$][\w$]*)/g)) names.add(m[1]);
  // export let a, b, c; —— 逗号后续的声明符也要算（旧正则只抓第一个，误报 camera/root 未导出）
  for (const m of src.matchAll(/export\s+(?:const|let|var)\s+([^;\n]+)/g)) {
    for (const part of m[1].split(',')) {
      const nm = part.trim().split(/[=\s]/)[0].replace(/[[\]{}].*$/, '').trim();
      if (/^[A-Za-z_$][\w$]*$/.test(nm)) names.add(nm);
    }
  }
  for (const m of src.matchAll(/export\s*\{([^}]+)\}/g)) {
    for (const part of m[1].split(',')) {
      const nm = part.trim().split(/\s+as\s+/).pop().trim();
      if (nm) names.add(nm);
    }
  }
  exportsOf.set(f, names);
}

let problems = 0;
const missingFiles = new Set();

for (const f of files) {
  const src = readFileSync(f, 'utf8');
  for (const m of src.matchAll(/import\s+(?:([\w$]+)\s*,\s*)?(?:\{([^}]*)\})?\s*from\s*['"]([^'"]+)['"]/g)) {
    const [, def, named, spec] = m;
    if (!spec.startsWith('.')) continue;
    const target = resolve(dirname(f), spec);
    if (!existsSync(target)) {
      problems++;
      missingFiles.add(relative(root, target));
      console.log(`✗ ${relative(root, f)} → 目标不存在: ${relative(root, target)}`);
      continue;
    }
    const have = exportsOf.get(target) || new Set();
    if (named) {
      for (const part of named.split(',')) {
        const nm = part.trim().split(/\s+as\s+/)[0].trim();
        if (!nm) continue;
        if (!have.has(nm)) {
          problems++;
          console.log(`✗ ${relative(root, f)} → ${relative(root, target)} 没有导出 ${nm}`);
        }
      }
    }
    if (def && !have.has('default')) {
      problems++;
      console.log(`✗ ${relative(root, f)} → ${relative(root, target)} 没有 default 导出`);
    }
  }
}

// 额外规则：只有 viewer/scene.js 能碰 root.add / root.remove / clearScene 之外的场景根
for (const f of files) {
  const rel = relative(root, f).replace(/\\/g, '/');
  if (rel === 'viewer/scene.js') continue;
  const src = readFileSync(f, 'utf8');
  if (/\broot\s*\.\s*add\b|\broot\s*\.\s*remove\b/.test(src)) {
    problems++;
    console.log(`✗ ${rel} 直接调用了 root.add/root.remove —— 只能通过 scene.show()`);
  }
}


// 额外规则：viewer 以外的模块不许直接碰 THREE / viewer 内部实现，只能走网关 viewer/preview.js
for (const f of files) {
  const rel = relative(root, f).replace(/\\/g, '/');
  if (rel.startsWith('viewer/')) continue;
  if (!rel.startsWith('batch/')) continue;   // 目前只约束批量这类「消费者」模块
  const src = readFileSync(f, 'utf8');
  if (/from\s+['"]three['"]/.test(src)) {
    problems++;
    console.log(`✗ ${rel} 直接 import three —— 3D 只能通过 viewer/preview.js 网关`);
  }
  for (const m of src.matchAll(/from\s+['"]([^'"]*viewer\/[^'"]+)['"]/g)) {
    const spec = m[1];
    const ok = spec.endsWith('preview.js') || spec.endsWith('scene.js');
    if (!ok) {
      problems++;
      console.log(`✗ ${rel} 依赖了 viewer 内部实现 ${spec} —— 只能 import viewer/preview.js（或 scene.js 的 highlightGid）`);
    }
  }
}

console.log(problems ? `\n共 ${problems} 处问题` : `\n全部通过（${files.length} 个文件）`);
process.exit(problems ? 1 : 0);
