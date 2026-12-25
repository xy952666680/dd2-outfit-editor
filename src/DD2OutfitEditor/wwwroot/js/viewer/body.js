// 体型滑块：状态 + 把 body-eval.js 算出的目标量落到 THREE 骨上（local TRS）。
// 数据来自 wwwroot/data/body-sliders.json（v2，pak 的 EditTable 源表重建）；不参与装配、不碰网格清单。
//
// 落法（口径见 docs/architecture.md §5）：
//   位置 local.p = (rest.p × height/180 + 增量 t) / 父级绝对缩放
//   旋转 local.q = rest.q × 旋转增量
//   缩放：表里点名的骨 → 绝对目标（rest.s × s） / 父级绝对缩放；
//         没点名的骨 → 保持 rest local（**不抵消父级缩放**，继承父骨 —— 旧版写 1/parent 把脸部/牙骨架停在 1.0 才爆）

import { evalTargets, sliderOf, ratioOf, scaledQuat } from './body-eval.js';

let catalog = null;
let gender = null;
let values = Object.create(null);
let loading = null;
let lastRoot = null;
let pendingValues = null;
let applyHook = null;
let lastDebug = {};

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
export function getGender() { return gender; }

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
  const hFac = num(target.heightFactor, 1) || 1;
  const worldScale = new Map();     // bone -> 该骨的目标绝对缩放（继承时等于父级）
  let changed = 0;

  root.traverse(bone => {
    if (!bone.isBone) return;
    const rest = ensureRest(bone);
    const parent = bone.parent && bone.parent.isBone ? bone.parent : null;
    const parentWS = parent ? (worldScale.get(parent) || [1, 1, 1]) : [1, 1, 1];
    const ent = target.bones.get(bone.name);

    // 位置：rest.p × height/180 + 位移增量；再除父级绝对缩放（抵消 three.js 把父级缩放乘进子骨偏移）
    bone.position.set(
      (num(rest.p[0]) * hFac + (ent ? ent.t[0] : 0)) / (parentWS[0] || 1),
      (num(rest.p[1]) * hFac + (ent ? ent.t[1] : 0)) / (parentWS[1] || 1),
      (num(rest.p[2]) * hFac + (ent ? ent.t[2] : 0)) / (parentWS[2] || 1));

    // 旋转：rest.q × 旋转增量（端点没有旋转就是 rest）
    const q = ent && ent.q;
    if (q && (q[0] || q[1] || q[2])) {
      const rq = new THREE.Quaternion(num(rest.q[0]), num(rest.q[1]), num(rest.q[2]), num(rest.q[3], 1));
      rq.multiply(new THREE.Quaternion(q[0], q[1], q[2], q[3]));
      bone.quaternion.copy(rq);
    } else {
      bone.quaternion.set(num(rest.q[0]), num(rest.q[1]), num(rest.q[2]), num(rest.q[3], 1));
    }

    // 缩放：点名的骨 = 绝对目标 / 父级绝对；没点名的骨保持 rest local（继承父骨，不抵消）
    if (ent) {
      const tx = num(rest.s[0], 1) * ent.s[0];
      const ty = num(rest.s[1], 1) * ent.s[1];
      const tz = num(rest.s[2], 1) * ent.s[2];
      bone.scale.set(tx / (parentWS[0] || 1), ty / (parentWS[1] || 1), tz / (parentWS[2] || 1));
      worldScale.set(bone, [tx, ty, tz]);
      changed++;
    } else {
      bone.scale.set(num(rest.s[0], 1), num(rest.s[1], 1), num(rest.s[2], 1));
      worldScale.set(bone, parentWS);
    }
  });

  lastDebug = { changed, bones: worldScale.size, listed: target.bones.size, heightFactor: +hFac.toFixed(5) };
  if (applyHook) applyHook(root);
  return changed;
}

export function debugApply() { return lastDebug; }

export function inspectWorld() {
  if (!lastRoot) return null;
  const world = new Map();
  const out = [];
  const v = new THREE.Vector3();
  lastRoot.traverse(o => {
    if (!o.isBone) return;
    const ps = o.parent && o.parent.isBone ? (world.get(o.parent) || 1) : 1;
    const avg = (Math.abs(o.scale.x) + Math.abs(o.scale.y) + Math.abs(o.scale.z)) / 3;
    const w = ps * avg;
    world.set(o, w);
    if (o.userData && o.userData.__dd2Rest) {
      o.getWorldPosition(v);
      out.push({ name: o.name, local: +avg.toFixed(3), world: +w.toFixed(3), y: +v.y.toFixed(3) });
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
    if (out) out.textContent = String(Math.round(v));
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
        s: [bone.scale.x, bone.scale.y, bone.scale.z].map(v => +v.toFixed(4)),
        p: [bone.position.x, bone.position.y, bone.position.z].map(v => +v.toFixed(4)),
      },
    });
  }
  return { gender, sliders: catalog?.sliders?.length || 0, found: found.length, bones, total: bones.length };
}
