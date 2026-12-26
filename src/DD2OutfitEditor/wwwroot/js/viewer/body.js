// 体型滑块：状态 + 把 body-eval.js 算出的目标量落到 THREE 骨上（local TRS）。
// 数据来自 wwwroot/data/body-sliders.json（v2，pak 的 EditTable 源表重建）；不参与装配、不碰网格清单。
//
// 落法（口径见 docs/architecture.md §5，纯函数部分在 body-eval.js: localOf）：
//   骨自己的世界缩放 S 是「绝对值」：当前滑块点名 → rest.s × ent.s；头网格「随父」骨（脸/牙/眼…）→ 父骨 S；
//   其它（表内没点名 / 身体侧 aux：胸、*Offset、挂件点）→ 1.0。**S 不塞进 bone.scale**，
//   而是写进每个 skin 的 boneInverses（diag(S) × restInverse）—— bone.scale 一律 rest，骨链里没有缩放，
//   就不会出现「非均匀父缩放乘进旋转过的子骨」的剪切（锁骨被扯宽 14%、胸被压扁那种）。
//   位置 local.p = S_parent ⊙ (rest.p + t)：three.js 逐级乘父矩阵，父骨 S 顺势把子骨偏移推开
//   → 腰高/身高真的变高变矮。
//   旋转 local.q = rest.q × 旋转增量。

import { evalTargets, sliderOf, ratioOf, scaledQuat, tableBoneNames, inheritBoneNames, localOf } from './body-eval.js';

let catalog = null;
let gender = null;
let values = Object.create(null);
let loading = null;
let lastRoot = null;
let pendingValues = null;
let applyHook = null;
let lastDebug = {};
let tableBones = null;      // 「表内骨」名字集（tableBoneNames，加载目录时算一次）
let inheritBones = null;    // 「随父」头网格骨（inheritBoneNames：脸/牙/眼…跟着头缩放）
let lastA = null;           // 上次 apply 的 bone -> 局部线性映射 A（探针/检查用）

function num(v, d = 0) {
  return typeof v === 'number' && Number.isFinite(v) ? v : d;
}

export async function load() {
  if (catalog) return catalog;
  if (!loading) {
    loading = fetch('/data/body-sliders.json')
      .then(r => r.ok ? r.json() : null)
      .then(d => {
        if (!d || !Array.isArray(d.sliders)) return null;
        catalog = d;
        tableBones = tableBoneNames(d);
        inheritBones = inheritBoneNames(d);
        for (const s of d.sliders) values[s.key] = num(s.neutral, 0);
        if (pendingValues) { const p = pendingValues; pendingValues = null; setValues(p); }
        return catalog;
      })
      .catch(() => null)
      .finally(() => { loading = null; });
  }
  return loading;
}

export function ready() { return catalog != null; }
export function setGender(g) { gender = (g === 'M' || g === 'F') ? g : null; }
export function setApplyHook(fn) { applyHook = typeof fn === 'function' ? fn : null; }

export function setValues(next) {
  if (!next || typeof next !== 'object') return;
  if (!catalog) { pendingValues = next; return; }
  for (const s of (catalog.sliders || [])) {
    if (Object.prototype.hasOwnProperty.call(next, s.key)) values[s.key] = num(next[s.key], s.neutral);
  }
}

export function getValues() {
  const out = {};
  for (const s of (catalog?.sliders || [])) out[s.key] = num(values[s.key], s.neutral);
  return out;
}

export function setValue(key, value) {
  if (!catalog) return;
  const s = sliderOf(catalog, key);
  if (!s) return;
  values[key] = num(value, s.neutral);
}

export function reset() {
  for (const s of (catalog?.sliders || [])) values[s.key] = num(s.neutral, 0);
}

function ensureRest(bone) {
  if (!bone.userData) bone.userData = {};
  if (!bone.userData.__dd2Rest) {
    // 第一次见到就按当前 TRS 立为静止姿态（之后一直用它）
    bone.userData.__dd2Rest = {
      p: [bone.position.x, bone.position.y, bone.position.z],
      q: [bone.quaternion.x, bone.quaternion.y, bone.quaternion.z, bone.quaternion.w],
      s: [bone.scale.x || 1, bone.scale.y || 1, bone.scale.z || 1],
    };
  }
  return bone.userData.__dd2Rest;
}

export function applyTo(root) {
  if (!root) return 0;
  lastRoot = root;
  if (!catalog || (gender !== 'M' && gender !== 'F')) return 0;

  const target = evalTargets(catalog, gender, values);
  const tb = tableBones || (tableBones = tableBoneNames(catalog));
  const ib = inheritBones || (inheritBones = inheritBoneNames(catalog));
  const A = new Map();              // bone -> 该骨自己的局部线性映射 A（3×3；父骨用它推开子骨偏移，也用来写 boneInverses）
  let changed = 0;

  root.traverse(bone => {
    if (!bone.isBone) return;
    const rest = ensureRest(bone);
    const parent = bone.parent && bone.parent.isBone ? bone.parent : null;
    const parentA = parent ? (A.get(parent) || null) : null;
    const ent = target.bones.get(bone.name) || null;
    const loc = localOf(rest, ent, parentA, ib.has(bone.name));

    // 位置：A_parent ⊙ (rest.p + tParent) —— 体型表 t 是父系位移（脸部表先经 R_local 旋到父系）；父骨 A 推开子骨偏移
    bone.position.set(loc.p[0], loc.p[1], loc.p[2]);

    // 旋转：rest.q × 旋转增量（端点没有旋转就是 rest）
    const q = ent && ent.q;
    if (q && (q[0] || q[1] || q[2])) {
      const rq = new THREE.Quaternion(num(rest.q[0]), num(rest.q[1]), num(rest.q[2]), num(rest.q[3], 1));
      rq.multiply(new THREE.Quaternion(q[0], q[1], q[2], q[3]));
      bone.quaternion.copy(rq);
    } else {
      bone.quaternion.set(num(rest.q[0]), num(rest.q[1]), num(rest.q[2]), num(rest.q[3], 1));
    }

    // 缩放一律回 rest（A 走 boneInverses，见 applySkinScale）—— 骨链里没有缩放就不会剪切
    bone.scale.set(loc.s[0], loc.s[1], loc.s[2]);
    A.set(bone, loc.A);
    if (ent) changed++;
  });

  lastA = A;
  applySkinScale(root, A);

  lastDebug = { changed, bones: A.size, listed: target.bones.size, heightFactor: +num(target.heightFactor, 1).toFixed(5) };
  if (applyHook) applyHook(root);
  return changed;
}

/* 「每根骨自己的线性变换 = A（3×3，骨自己的局部系）」：three.js 的蒙皮矩阵 = bone.matrixWorld × boneInverse。
   骨链里不放缩放，把 A 左乘进 boneInverse 的 3×4 块（A·restInv：列主序里 3 行各是 A 的行组合）。
   每张 skin 自己的 rest 逆存一份，每次从它重算（动画中换装/重建也安全）。 */
function applySkinScale(root, A) {
  root.traverse(o => {
    const sk = o.isSkinnedMesh ? o.skeleton : null;
    if (!sk || !sk.boneInverses || !sk.bones) return;
    if (!o.userData) o.userData = {};
    let restInv = sk.userData && sk.userData.__dd2RestInv;
    if (!restInv) {
      restInv = new Array(sk.boneInverses.length);
      for (let i = 0; i < sk.boneInverses.length; i++) {
        const inv = sk.boneInverses[i];
        if (!inv || !inv.elements) { restInv[i] = null; continue; }
        restInv[i] = new Float32Array(inv.elements);
        // character.js 里没被用到的下标共用同一个单位阵实例 —— 写回前各换一份独立的，否则不同 S 互相盖
        sk.boneInverses[i] = new THREE.Matrix4().copy(inv);
      }
      if (!sk.userData) sk.userData = {};
      sk.userData.__dd2RestInv = restInv;
    }
    for (let i = 0; i < sk.boneInverses.length; i++) {
      const inv = sk.boneInverses[i];
      const orig = restInv[i];
      if (!inv || !inv.elements || !orig) continue;
      const e = inv.elements;
      const b = sk.bones[i];
      const a = b ? A.get(b) : null;
      if (!a) { for (let k = 0; k < 16; k++) e[k] = orig[k]; continue; }
      for (let c = 0; c < 4; c++) {
        const o0 = orig[c * 4 + 0], o1 = orig[c * 4 + 1], o2 = orig[c * 4 + 2];
        e[c * 4 + 0] = a[0][0] * o0 + a[0][1] * o1 + a[0][2] * o2;
        e[c * 4 + 1] = a[1][0] * o0 + a[1][1] * o1 + a[1][2] * o2;
        e[c * 4 + 2] = a[2][0] * o0 + a[2][1] * o1 + a[2][2] * o2;
        e[c * 4 + 3] = orig[c * 4 + 3];
      }
    }
  });
}

export function debugApply() { return lastDebug; }

export function inspectWorld() {
  if (!lastRoot) return null;
  const out = [];
  const v = new THREE.Vector3();
  lastRoot.traverse(o => {
    if (!o.isBone) return;
    if (o.userData && o.userData.__dd2Rest) {
      o.getWorldPosition(v);
      const a = lastA && lastA.get(o);
      const w = a ? (a[0][0] + a[1][1] + a[2][2]) / 3 : 1;
      out.push({ name: o.name, local: +w.toFixed(3), world: +w.toFixed(3), y: +v.y.toFixed(3) });
    }
  });
  return out;
}

/* 全量探针：一次性列出每条体型滑块影响哪些骨、幅度多大、正负端是增还是减，
   外加「按当前值实际算出来的偏移」。只读，不改任何骨。 */
function qAngleDeg(q) {
  const w = Math.min(1, Math.abs(num(q && q[3], 1)));
  return 2 * Math.acos(w) * 180 / Math.PI;
}

function epStats(joints, ep) {
  let t = 0, r = 0, smin = 9e9, smax = -9e9;
  for (const j of joints) {
    const e = j[ep] || {};
    const tt = e.t || [0, 0, 0];
    t = Math.max(t, Math.sqrt(num(tt[0]) ** 2 + num(tt[1]) ** 2 + num(tt[2]) ** 2));
    r = Math.max(r, qAngleDeg(e.r));
    const s = e.s || [1, 1, 1];
    smin = Math.min(smin, num(s[0], 1), num(s[1], 1), num(s[2], 1));
    smax = Math.max(smax, num(s[0], 1), num(s[1], 1), num(s[2], 1));
  }
  if (smin > smax) { smin = 1; smax = 1; }
  return { t: +t.toFixed(4), r: +r.toFixed(2), smin: +smin.toFixed(3), smax: +smax.toFixed(3) };
}

function directionOf(plus, minus) {
  const flatPlus = plus.smin >= 0.999 && plus.smax <= 1.001;
  const flatMinus = minus.smin >= 0.999 && minus.smax <= 1.001;
  if (flatPlus && flatMinus) return '不缩放';
  if (plus.smin >= 0.999 && minus.smax <= 1.001) return '正端放大 / 负端缩小';
  if (plus.smax <= 1.001 && minus.smin >= 0.999) return '正端缩小 / 负端放大';
  return '局部（各骨方向不一）';
}

/* 单根骨在当前值下实际被推了多少（跟 applyTo 同一套口径，只是不写回） */
function liveDelta(s, j, value, gk) {
  const R = ratioOf(catalog, gk, s, value);
  if (!R) return null;
  const m = Math.abs(R);
  const ep = (R > 0 ? (j.upper || j.lower) : (j.lower || j.upper)) || {};
  const tt = ep.t || [0, 0, 0];
  const ss = ep.s || [1, 1, 1];
  const t = Math.sqrt((num(tt[0]) * m) ** 2 + (num(tt[1]) * m) ** 2 + (num(tt[2]) * m) ** 2);
  const r = qAngleDeg(scaledQuat(ep.r, m));
  const s0 = num(ss[0], 1), s1 = num(ss[1], 1), s2 = num(ss[2], 1);
  if (t < 1e-6 && r < 0.01 && Math.abs(s0 - 1) + Math.abs(s1 - 1) + Math.abs(s2 - 1) < 1e-6) return null;
  return { bone: j.name, t: +t.toFixed(4), r: +r.toFixed(2), s: [+s0.toFixed(3), +s1.toFixed(3), +s2.toFixed(3)] };
}

export function inspectSliders(onlyActive) {
  const gk = gender || 'M';
  const list = (catalog && catalog.sliders) || [];
  const sliders = [];
  for (const s of list) {
    const joints = ((s.joints || {})[gk]) || ((s.joints || {})[gk === 'M' ? 'F' : 'M']) || [];
    const plus = epStats(joints, 'upper');
    const minus = epStats(joints, 'lower');
    const value = num(values[s.key], s.neutral);
    const live = [];
    for (const j of joints) {
      const d = liveDelta(s, j, value, gk);
      if (d) live.push(d);
    }
    if (onlyActive && !live.length) continue;
    sliders.push({
      key: s.key, label: s.label, category: s.category || '', section: s.section || '', subsection: s.subsection || '',
      range: [s.min, s.max], neutral: s.neutral, hidden: !!s.hidden,
      bones: joints.length, plus, minus,
      direction: directionOf(plus, minus), drives: s.drives || [],
      value, liveCount: live.length, live,
    });
  }
  return { loaded: !!catalog, gender: gk, count: sliders.length, sliders };
}

export function syncDom() {
  if (!catalog) return;
  const els = document.querySelectorAll('[data-body-key]');
  for (const el of els) {
    const key = el.getAttribute('data-body-key');
    const s = sliderOf(catalog, key);
    if (!s) continue;
    const v = num(values[key], s.neutral);
    el.value = String(v);
    const out = document.querySelector('[data-body-out="' + key + '"]');
    if (out) {
      // 数值框（可填）与只读文本两种壳都认：INPUT 写 value，其它写 textContent；步长 0.5 的滑块保留一位小数
      const text = String(Math.round(v * 100) / 100);
      if (out.tagName === 'INPUT') out.value = text;
      else out.textContent = text;
    }
  }
}

export function inspect() {
  const g = gender === 'M' ? 'M' : 'F';
  const names = new Set();
  for (const s of (catalog?.sliders || [])) {
    for (const j of ((s.joints || {})[g] || [])) names.add(j.name);
  }
  const found = [...names];
  const bones = [];
  for (const name of found) {
    const bone = lastRoot?.getObjectByName?.(name);
    const rest = bone?.userData?.__dd2Rest;
    if (!bone || !rest) continue;
    bones.push({
      name,
      rest: { s: rest.s.map(v => +v.toFixed(4)), p: rest.p.map(v => +v.toFixed(4)) },
      now: {
        s: (() => { const a = lastA?.get(bone); return (a ? [a[0][0], a[1][1], a[2][2]] : [bone.scale.x, bone.scale.y, bone.scale.z]).map(v => +v.toFixed(4)); })(),
        p: [bone.position.x, bone.position.y, bone.position.z].map(v => +v.toFixed(4)),
      },
    });
  }
  return { gender, sliders: catalog?.sliders?.length || 0, found: found.length, bones, total: bones.length };
}
