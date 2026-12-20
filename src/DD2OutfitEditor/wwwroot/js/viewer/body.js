// 体型滑块：数据来自 wwwroot/data/body-sliders.json（游戏 BodyEditJointDB 的 TRS 表）。
// 这里只做“把滑块值写进 Bone 的 local TRS”，不参与装配、不碰网格清单。

let catalog = null;
let byBoneM = new Map();
let byBoneF = new Map();
let values = Object.create(null);
let gender = null;
let loading = null;
let lastRoot = null;
let pendingValues = null;
let applyHook = null;
let lastDebug = {};
let pairsM = [], pairsF = [];   // 「滑块×关节」平铺表，用来解析备用骨名

function num(v, d = 0) {
  return typeof v === 'number' && Number.isFinite(v) ? v : d;
}

function normalize(s, v) {
  const neutral = num(s.neutral, 0);
  // 先按滑块自己的范围钳制：越界值不能把倍数放大到离谱（身高 0 会算成 -4.5 倍）
  const lo = num(s.min, -100), hi = num(s.max, 100);
  const vv = Math.min(hi, Math.max(lo, num(v, neutral)));
  if (s.key === 'General_Height_Height') {
    if (vv === neutral) return 0;
    return vv < neutral ? (vv - neutral) / Math.max(1e-6, neutral - lo)
      : (vv - neutral) / Math.max(1e-6, hi - neutral);
  }
  return (vv - neutral) / 100;
}

function collect(map, list, pairs) {
  for (const s of list) {
    markGlobal(s);
    for (const j of (s.joints || [])) {
      let arr = map.get(j.name);
      if (!arr) map.set(j.name, arr = []);
      const entry = { s, j };
      arr.push(entry);
      if (pairs) pairs.push(entry);
    }
  }
}

/* 整体等比滑块（身高这类）：所有骨的缩放都是同一个数、三轴也一样。
   这种不能逐骨乘 local —— three.js 会把非均匀的父级缩放传下去，
   脸/关节就出现剪切变形；游戏里关节缩放不往下继承。
   所以只把它当成「整体放大 k 倍」，加在骨架最顶上那根骨上。 */
function markGlobal(s) {
  if (s.global === true) { s.globalScale = true; return; }
  if (s.global === false) { s.globalScale = false; return; }
  const js = (s.joints || {});
  const all = [...(js.M || []), ...(js.F || [])];
  if (!all.length) { s.globalScale = false; return; }
  let min = Infinity, max = -Infinity;
  for (const j of all) {
    for (const ep of [j.upper, j.lower]) {
      const sc = (ep && ep.s) || [1, 1, 1];
      for (const v of sc) { min = Math.min(min, v); max = Math.max(max, v); }
    }
  }
  s.globalScale = (max - min) < 0.02;
}

export async function load() {
  if (catalog) return catalog;
  if (!loading) {
    loading = fetch('/data/body-sliders.json')
      .then(r => r.ok ? r.json() : null)
      .then(d => {
        if (!d || !Array.isArray(d.sliders)) return null;
        catalog = d;
        const m = [], f = [];
        for (const s of d.sliders) {
          values[s.key] = num(s.neutral, 0);
          if (s.joints?.M?.length) m.push({ ...s, joints: s.joints.M });
          if (s.joints?.F?.length) f.push({ ...s, joints: s.joints.F });
        }
        pairsM = [];
        collect(byBoneM, m, pairsM);
        pairsF = [];
        collect(byBoneF, f, pairsF);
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
  for (const s of (catalog?.sliders || [])) {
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
  const s = catalog.sliders.find(x => x.key === key);
  if (!s) return;
  values[key] = num(value, s.neutral);
}

export function reset() {
  for (const s of (catalog?.sliders || [])) values[s.key] = num(s.neutral, 0);
}

function restOf(bone) {
  return bone.userData && bone.userData.__dd2Rest ? bone.userData.__dd2Rest : null;
}

function restMatrix(rest) {
  return new THREE.Matrix4().compose(
    new THREE.Vector3(rest.p[0], rest.p[1], rest.p[2]),
    new THREE.Quaternion(rest.q[0], rest.q[1], rest.q[2], rest.q[3]),
    new THREE.Vector3(rest.s[0], rest.s[1], rest.s[2]));
}

export function applyTo(root) {
  if (!root) return 0;
  lastRoot = root;
  const map = gender === 'M' ? byBoneM : gender === 'F' ? byBoneF : null;
  if (!map || !map.size) return 0;

  // 数据（游戏 BodyEditJointDB）给的是每根骨的「绝对」scale，不是相对父级的增量：
  //   身高 1.193 时 121 根骨全是 1.193，若直接乘 local 会按骨深度复合爆炸，
  //   若按世界目标反解 local 又把位移一起除掉了。
  // 这里：local.p = rest.p + 位移（让父级缩放自然把子骨推开）
  //       local.s = 目标世界缩放 / 父级目标世界缩放
  //       local.q = rest.q * 旋转
  const worldScale = new Map();      // bone -> 目标世界缩放（含整体身高）
  const shapeScale = new Map();      // bone -> 只含自身形变的缩放（不含整体身高）
  let changed = 0;
  let globalK = 1;                   // 整体等比滑块累乘出来的倍数（每条滑块只算一次）

  // 前置：整体等比滑块先算好倍数 —— 不能放进按骨的循环里，否则同一根滑块
  // 会被每根骨各乘一遍（身高 121 根骨 → 1.193^121）
  const seenGlobal = new Set();
  const globalLog = [];
  for (const arr of map.values()) {
    for (const { s, j } of arr) {
      if (!s.globalScale || seenGlobal.has(s.key)) continue;
      seenGlobal.add(s.key);
      const u0 = normalize(s, num(values[s.key], s.neutral));
      if (!u0) continue;
      const ep0 = u0 >= 0 ? j.upper : j.lower;
      const es0 = (ep0 && ep0.s) || [1, 1, 1];
      const avg = (num(es0[0], 1) + num(es0[1], 1) + num(es0[2], 1)) / 3;
      const mult = 1 + (avg - 1) * Math.abs(u0);
      globalK *= mult;
      globalLog.push(s.key + ' avg=' + avg.toFixed(3) + ' u=' + u0.toFixed(3) + ' x' + mult.toFixed(4));
    }
  }

  // three.js 的蒙皮把「骨骼缩放」按平方根呈现：实测 k=1.193 时画面只高 8.8%（≈1.088），
  // k=1.423 时正好 1.193。所以这里把整体倍数平方再落到骨上，画面才是线性的。
  const renderK = globalK * globalK;

  // 整体倍数给每一根骨（真实角色是「一网格一骨架」，只加在顶层骨上有骨架根本收不到）

  // 备用骨名：脸部关节在引擎里叫 face_position，某些网格骨表里叫别的名字。
  // 只有当主名字在这套骨架里根本不存在时，才挂到备用名上（同一个关节只动一次）。
  const boneNames = new Set();
  const topBones = new Set();
  const parentName = new Map();
  root.traverse(b => {
    if (!b.isBone) return;
    boneNames.add(b.name);
    parentName.set(b.name, b.parent && b.parent.isBone ? b.parent.name : null);
    if (!(b.parent && b.parent.isBone)) topBones.add(b);
  });

  // 每个「缩放链」只把缩放传给子关节一次：链根 = 组内没有祖先在组里的那个/那些
  const groupRoots = new Set();
  for (const g of (catalog.scaleGroups || [])) {
    const inGroup = new Set(g);
    for (const m of g) {
      let up = parentName.get(m), nested = false;
      for (let i = 0; i < 16 && up; i++) {
        if (inGroup.has(up)) { nested = true; break; }
        up = parentName.get(up);
      }
      if (!nested) groupRoots.add(m);
    }
  }
  const aliasMap = new Map();
  for (const { s, j } of (gender === 'M' ? pairsM : gender === 'F' ? pairsF : [])) {
    if (!j.alt || !j.alt.length || boneNames.has(j.name)) continue;
    for (const a of j.alt) {
      if (!boneNames.has(a)) continue;
      let arr = aliasMap.get(a);
      if (!arr) aliasMap.set(a, arr = []);
      arr.push({ s, j });
    }
  }

  root.traverse(bone => {
    if (!bone.isBone) return;
    if (!bone.userData) bone.userData = {};
    if (!bone.userData.__dd2Rest) {
      // 第一次见到就按当前 TRS 立为静止姿态（之后一直用它）
      bone.userData.__dd2Rest = {
        p: [bone.position.x, bone.position.y, bone.position.z],
        q: [bone.quaternion.x, bone.quaternion.y, bone.quaternion.z, bone.quaternion.w],
        s: [bone.scale.x || 1, bone.scale.y || 1, bone.scale.z || 1],
      };
    }
    const rest = bone.userData.__dd2Rest;
    const list = map.get(bone.name) || aliasMap.get(bone.name);
    const parent = bone.parent && bone.parent.isBone ? bone.parent : null;
    const parentWS = parent ? (worldScale.get(parent) || [1, 1, 1]) : [1, 1, 1];

    let dPos = [0, 0, 0], dScale = [0, 0, 0], dRot = null, active = false;

    if (list && list.length) {
      for (const { s, j } of list) {
        const v = num(values[s.key], s.neutral);
        const u = normalize(s, v);
        if (!u) continue;
        const m = Math.abs(u);
        const ep = u >= 0 ? j.upper : j.lower;
        if (!ep) continue;
        active = true;
        if (s.globalScale) continue;   // 倍数已在前置里算过
        const t = ep.t || [0, 0, 0];
        dPos[0] += num(t[0]) * m;
        dPos[1] += num(t[1]) * m;
        dPos[2] += num(t[2]) * m;
        const es = ep.s || [1, 1, 1];
        dScale[0] += (num(es[0], 1) - 1) * m;
        dScale[1] += (num(es[1], 1) - 1) * m;
        dScale[2] += (num(es[2], 1) - 1) * m;
        const er = ep.r || [0, 0, 0, 1];
        const q = new THREE.Quaternion(num(er[0]), num(er[1]), num(er[2]), num(er[3], 1));
        q.slerp(new THREE.Quaternion(0, 0, 0, 1), 1 - m);
        if (!dRot) dRot = q; else dRot.multiply(q);
      }
    }

    // 目标世界缩放：本骨 rest × (1+Δs)；没动过就是 rest（相对父级 1）
    // shape = 这根骨自己的形变（不含整体身高）；target = shape × 整体身高倍数
    const shape = [
      (rest.s[0] || 1) * (1 + dScale[0]),
      (rest.s[1] || 1) * (1 + dScale[1]),
      (rest.s[2] || 1) * (1 + dScale[2]),
    ];
    // 一律按表来：每根骨各自绕自己缩放，local = 目标/父级目标 → 不向子骨传递
    const target = [shape[0], shape[1], shape[2]];
    shapeScale.set(bone, shape);
    worldScale.set(bone, target);

    // 位移：只除掉父级的「形变」缩放 —— 父骨变粗不再把子骨拉开（脖子粗不该顶头、腰细不该收肩），
    // 但整体身高倍数留在父矩阵里照常传下去（人还是会长高）
    // rest.p 会被父矩阵里的 renderK 放大（身高就该这样），但位移是「已解算的模型单位」，
    // 先除回 renderK，否则抬胯会被重复放大
    const pShapeRaw = parent ? (shapeScale.get(parent) || [1, 1, 1]) : [1, 1, 1];
    // 链根这一层不除：它的一次放大就是要传给子关节的位置（BodyScaleFormula 定义的链）
    const pShape = (parent && groupRoots.has(parent.name)) ? [1, 1, 1] : pShapeRaw;
    const invK = renderK > 1e-6 ? 1 / renderK : 1;
    bone.position.set(
      (rest.p[0] + dPos[0] * invK) / (pShape[0] || 1),
      (rest.p[1] + dPos[1] * invK) / (pShape[1] || 1),
      (rest.p[2] + dPos[2] * invK) / (pShape[2] || 1));
    bone.quaternion.set(rest.q[0], rest.q[1], rest.q[2], rest.q[3]);
    if (dRot) bone.quaternion.multiply(dRot);
    bone.scale.set(
      target[0] / parentWS[0],
      target[1] / parentWS[1],
      target[2] / parentWS[2]);

    if (active) changed++;
  });

  lastDebug = { globalLog, root: null, k: +globalK.toFixed(4), renderK: +renderK.toFixed(4), changed, bones: worldScale.size };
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

/* 全量探针：一次性列出每条体型滑块影响哪些骨、幅度多大、正负端是增还是减、跟谁关联，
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

/* 单根骨在当前值下实际被推了多少（跟 applyTo 同一套公式，只是不写回） */
function liveDelta(s, j, value) {
  const u = normalize(s, num(value, s.neutral));
  if (!u) return null;
  const m = Math.abs(u);
  const ep = (u >= 0 ? j.upper : j.lower) || {};
  const tt = ep.t || [0, 0, 0];
  const ss = ep.s || [1, 1, 1];
  const t = Math.sqrt((num(tt[0]) * m) ** 2 + (num(tt[1]) * m) ** 2 + (num(tt[2]) * m) ** 2);
  const er = ep.r || [0, 0, 0, 1];
  const q = new THREE.Quaternion(num(er[0]), num(er[1]), num(er[2]), num(er[3], 1));
  q.slerp(new THREE.Quaternion(0, 0, 0, 1), 1 - m);
  const r = qAngleDeg(q.toArray());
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
      const d = liveDelta(s, j, value);
      if (d) live.push(d);
    }
    if (onlyActive && !live.length) continue;
    sliders.push({
      key: s.key, label: s.label, category: s.category || '', section: s.section || '',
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
    const s = catalog.sliders.find(x => x.key === key);
    if (!s) continue;
    const v = num(values[key], s.neutral);
    el.value = String(v);
    const out = document.querySelector('[data-body-out="' + key + '"]');
    if (out) out.textContent = s.key === 'General_Height_Height' ? String(Math.round(v)) : String(Math.round(v));
  }
}

export function inspect() {
  const map = gender === 'M' ? byBoneM : gender === 'F' ? byBoneF : new Map();
  const found = [...map.keys()];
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
