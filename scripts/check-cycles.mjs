/* 循环依赖检查：报告 wwwroot/js 下模块之间的双向 / 多跳依赖环。
   用法：node scripts/check-cycles.mjs */

import { readFileSync, readdirSync, statSync, existsSync } from 'node:fs';
import { join, dirname, resolve, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = resolve(process.argv[2] || join(here, '..', 'src', 'DD2OutfitEditor', 'wwwroot', 'js'));

const walk = (dir, out = []) => {
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (statSync(p).isDirectory()) walk(p, out);
    else if (name.endsWith('.js')) out.push(p);
  }
  return out;
};

const files = walk(root);
const rel = p => relative(root, p).replace(/\\/g, '/');
const graph = new Map();

for (const f of files) {
  const src = readFileSync(f, 'utf8');
  const deps = new Set();
  for (const m of src.matchAll(/from\s*['"](\.[^'"]+)['"]/g)) {
    const t = resolve(dirname(f), m[1]);
    if (existsSync(t)) deps.add(t);
  }
  graph.set(f, [...deps]);
}

// Tarjan SCC：大小 >1 的强连通分量就是环
let idx = 0;
const stack = [], onStack = new Set(), index = new Map(), low = new Map(), sccs = [];

function strongconnect(v) {
  index.set(v, idx); low.set(v, idx); idx++;
  stack.push(v); onStack.add(v);
  for (const w of graph.get(v) || []) {
    if (!index.has(w)) { strongconnect(w); low.set(v, Math.min(low.get(v), low.get(w))); }
    else if (onStack.has(w)) low.set(v, Math.min(low.get(v), index.get(w)));
  }
  if (low.get(v) === index.get(v)) {
    const comp = [];
    let w;
    do { w = stack.pop(); onStack.delete(w); comp.push(w); } while (w !== v);
    if (comp.length > 1) sccs.push(comp);
  }
}

for (const f of files) if (!index.has(f)) strongconnect(f);

if (!sccs.length) {
  console.log(`✓ 无循环依赖（${files.length} 个文件）`);
} else {
  console.log(`✗ 发现 ${sccs.length} 组循环依赖：`);
  for (const comp of sccs) {
    console.log('  · ' + comp.map(rel).sort().join(' <-> '));
  }
  process.exit(1);
}
