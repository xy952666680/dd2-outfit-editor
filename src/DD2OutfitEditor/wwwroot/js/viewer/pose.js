'use strict';
/* 3.6 姿势层：mixer 之后的 additive 偏移。
   数据 wwwroot/data/pose-sliders.json（游戏 Pretender 字段的实测骨偏移）；
   每字段每性别保留 ±0.5 / ±1 四个采样点，0 视作单位变换，值小时在 0 与 0.5 之间插值。

   每帧顺序由 island 统一调度：
     body.applyTo（事件驱动）→ pose.restoreBase → anim.update → pose.applyAdditive → chain.update

   边界：
   - 只写目标骨的 local TRS（一般几十根），不碰材质/权重/可见性；
   - base 由 captureBase 在 body.applyTo 之后记录；每帧先恢复 base 再叠加，
     否则动画不覆盖的骨会无限累积；
   - 姿势值只进 prefs.pose，不进 edits.json / 导出 / MOD 包。 */

let catalog = null;
let loading = null;
let gender = null;
let values = Object.create(null);
let dirty = true;
let records = [];        // { name, bone, baseQ/baseP/baseS, offQ/offP/offS }
let active = [];         // 当前有非单位偏移的 records
let activeLast = [];     // 上一帧真正写过的 records（用于恢复）
let rootRef = null;
let missing = 0;
let lastError = null;

const _q = new THREE.Quaternion();
const _qa = new THREE.Quaternion();
const _qb = new THREE.Quaternion();
const _v = new THREE.Vector3();
const _va = new THREE.Vector3();
const _vb = new THREE.Vector3();

const IDENTITY_Q = [0, 0, 0, 1];

function num(v, d = 0) {
  return typeof v === 'number' && Number.isFinite(v) ? v : d;
}

function clamp(v, lo, hi) {
  return v < lo ? lo : v > hi ? hi : v;
}

/* 采样点按 (值) 建索引：knots 是 [{value, drives:[{bone,q,p,s}]}] */
function knotMap(knots) {
  const m = new Map();
  if (!Array.isArray(knots)) return m;
  for (const k of knots) {
    const inner = new Map();
    for (const d of (k.drives || [])) inner.set(d.bone, d);
    m.set(Math.round(num(k.value) * 1000) / 1000, inner);
  }
  return m;
}

let knotCache = null;    // Map<fieldKey, Map<value, Map<bone, drive>>>

function buildKnotCache() {
  knotCache = new Map();
  if (!catalog) return;
  for (const f of (catalog.fields || [])) {
    const byGender = f.gender?.[gender];
    knotCache.set(f.key, byGender ? knotMap(byGender) : new Map());
  }
}

export async function load() {
  if (catalog) return catalog;
  if (!loading) {
    loading = fetch('/data/pose-sliders.json')
      .then(r => (r.ok ? r.json() : null))
      .then(d => {
        if (!d || !Array.isArray(d.fields) || d.fields.length === 0) return null;
        catalog = d;
        for (const f of d.fields) values[f.key] = num(f.neutral, 0);
        buildKnotCache();
        dirty = true;
        return catalog;
      })
      .catch(e => { lastError = String(e && e.message || e); return null; })
      .finally(() => { loading = null; });
  }
  return loading;
}

export function ready() { return catalog != null; }
export function getGender() { return gender; }

export function setGender(g) {
  const next = (g === 'M' || g === 'F') ? g : null;
  if (next === gender) return;
  gender = next;
  buildKnotCache();
  dirty = true;
}

export function getValues() {
  const out = {};
  for (const f of (catalog?.fields || [])) out[f.key] = num(values[f.key], f.neutral);
  return out;
}

export function setValues(next) {
  if (!next || typeof next !== 'object' || !catalog) return;
  for (const f of catalog.fields) {
    if (!Object.prototype.hasOwnProperty.call(next, f.key)) continue;
    values[f.key] = clamp(num(next[f.key], f.neutral), num(f.min, -1), num(f.max, 1));
  }
  dirty = true;
}

export function setValue(key, value) {
  if (!catalog) return false;
  const f = catalog.fields.find(x => x.key === key);
  if (!f) return false;
  values[key] = clamp(num(value, f.neutral), num(f.min, -1), num(f.max, 1));
  dirty = true;
  return true;
}

export function reset() {
  for (const f of (catalog?.fields || [])) values[f.key] = num(f.neutral, 0);
  dirty = true;
  return getValues();
}

/* 记录 base：必须在 body.applyTo 之后调用（体型形状已经写进 local TRS）。 */
export function captureBase(rootArg) {
  if (rootArg) rootRef = rootArg;
  records = [];
  active = [];
  activeLast = [];
  missing = 0;
  if (!rootRef || !catalog || !gender || !knotCache) return 0;

  const names = new Set();
  for (const field of catalog.fields) {
    for (const drives of (knotCache.get(field.key)?.values() ?? [])) {
      for (const name of drives.keys()) names.add(name);
    }
  }
  for (const name of names) {
    const bone = rootRef.getObjectByName(name);
    if (!bone || !bone.isBone) { missing++; continue; }
    records.push({
      name, bone,
      baseQ: new THREE.Quaternion().copy(bone.quaternion),
      baseP: new THREE.Vector3().copy(bone.position),
      baseS: new THREE.Vector3().copy(bone.scale),
      offQ: new THREE.Quaternion(),
      offP: new THREE.Vector3(),
      offS: new THREE.Vector3(),
      hasOff: false,
    });
  }
  dirty = true;
  rebuild();
  return records.length;
}

/* 按当前值重算每个目标骨的偏移（预分配对象，不每帧 new）。 */
function rebuild() {
  dirty = false;
  active = [];
  if (!catalog || !gender || records.length === 0) return;

  const acc = new Map();   // name -> { q, p, s }

  for (const field of catalog.fields) {
    const v = clamp(num(values[field.key], field.neutral), num(field.min, -1), num(field.max, 1));
    if (!v) continue;
    const knots = knotCache?.get(field.key);
    if (!knots || knots.size === 0) continue;

    const side = v > 0 ? 1 : -1;
    const mag = Math.min(Math.abs(v), 1);
    const key = x => Math.round(x * 1000) / 1000;
    const half = knots.get(key(side * 0.5)) || null;
    const full = knots.get(key(side * 1)) || null;
    const fromHalf = mag > 0.5;
    const a = fromHalf ? half : null;
    const b = fromHalf ? full : half;
    const t = fromHalf ? (mag - 0.5) / 0.5 : mag / 0.5;
    if (!b) continue;

    const names = new Set([...(a?.keys() ?? []), ...b.keys()]);
    for (const name of names) {
      const da = a?.get(name) || null;
      const db = b.get(name) || null;
      if (!db && !da) continue;

      let entry = acc.get(name);
      if (!entry) { entry = { q: new THREE.Quaternion(), p: new THREE.Vector3(), s: new THREE.Vector3(1, 1, 1) }; acc.set(name, entry); }

      // 旋转：identity/半程 → 半程/满程 之间 slerp（实测角度对 |v| 线性）
      _qa.fromArray(da?.q && da.q.length === 4 ? da.q : IDENTITY_Q);
      _qb.fromArray(db?.q && db.q.length === 4 ? db.q : IDENTITY_Q);
      _q.copy(_qa).slerp(_qb, t);
      entry.q.multiply(_q);

      // 位移：0 → 端点线性（相对 base 的增量，可累加）
      _va.set(da?.p?.[0] || 0, da?.p?.[1] || 0, da?.p?.[2] || 0);
      _vb.set(db?.p?.[0] || 0, db?.p?.[1] || 0, db?.p?.[2] || 0);
      _v.copy(_va).lerp(_vb, t);
      entry.p.add(_v);

      // 缩放：1 → 端点线性（比值，可连乘）
      _va.set(da?.s?.[0] ?? 1, da?.s?.[1] ?? 1, da?.s?.[2] ?? 1);
      _vb.set(db?.s?.[0] ?? 1, db?.s?.[1] ?? 1, db?.s?.[2] ?? 1);
      _v.copy(_va).lerp(_vb, t);
      entry.s.multiply(_v);
    }
  }

  for (const r of records) {
    const e = acc.get(r.name);
    if (!e) { r.hasOff = false; continue; }
    r.offQ.copy(e.q);
    r.offP.copy(e.p);
    r.offS.copy(e.s);
    r.hasOff = Math.abs(r.offQ.w - 1) > 1e-6 || r.offQ.x !== 0 || r.offQ.y !== 0 || r.offQ.z !== 0
      || r.offP.lengthSq() > 1e-12
      || Math.abs(r.offS.x - 1) > 1e-6 || Math.abs(r.offS.y - 1) > 1e-6 || Math.abs(r.offS.z - 1) > 1e-6;
    if (r.hasOff) active.push(r);
  }
}

/* mixer 之前：把上一帧写过偏移的骨恢复成 base，让 clip 从干净状态开始写。 */
export function restoreBase() {
  for (let i = 0; i < activeLast.length; i++) {
    const r = activeLast[i];
    r.bone.quaternion.copy(r.baseQ);
    r.bone.position.copy(r.baseP);
    r.bone.scale.copy(r.baseS);
  }
  activeLast = [];
  return 0;
}

/* mixer 之后：在当前 local（= clip 结果；无轨道的骨 = base）上叠加偏移。
   注意乘的是 bone 当前值而不是 baseQ——乘 baseQ 会把 clip 的结果整个盖掉，
   表现就是“一拖姿势动画就停了”。防累积靠 applyAdditive 之前的 restoreBase：
   每帧骨都会先回到 base，mixer 再写 clip，所以这里不会跨帧累乘。 */
export function applyAdditive() {
  if (dirty) rebuild();
  if (active.length === 0) return 0;
  for (let i = 0; i < active.length; i++) {
    const r = active[i];
    r.bone.quaternion.multiply(r.offQ);
    r.bone.position.add(r.offP);
    r.bone.scale.multiply(r.offS);
  }
  activeLast = active;
  return active.length;
}

export function neutral() {
  for (const f of (catalog?.fields || [])) {
    if (values[f.key] !== num(f.neutral, 0)) return false;
  }
  return true;
}

export function inspect() {
  return {
    loaded: !!catalog,
    gender,
    fields: (catalog?.fields || []).map(f => ({ key: f.key, label: f.label, min: f.min, max: f.max, neutral: f.neutral })),
    values: getValues(),
    bones: records.length,
    active: active.length,
    missing,
    error: lastError,
  };
}

/* 场景清空时调用：丢掉旧骨引用，别往已经不在图里的骨写 TRS。 */
/* 全量探针：每个姿势滑块在 ±0.5 / ±1 各动了多少骨、转多少度、移多少 */
export function auditFields() {
  const ang = q => { const w = Math.min(1, Math.abs(q[3] === undefined ? 1 : q[3])); return 2 * Math.acos(w) * 180 / Math.PI; };
  const vals = getValues();
  return (catalog?.fields || []).map(f => {
    const knots = {};
    for (const g of Object.keys(f.gender || {})) {
      knots[g] = (f.gender[g] || []).map(k => {
        const ds = k.drives || [];
        let r = 0, t = 0, sc = 0;
        for (const d of ds) {
          if (d.q) r = Math.max(r, ang(d.q));
          if (d.p) t = Math.max(t, Math.sqrt(d.p[0] ** 2 + d.p[1] ** 2 + d.p[2] ** 2));
          if (d.s) sc = Math.max(sc, Math.abs(d.s[0] - 1), Math.abs(d.s[1] - 1), Math.abs(d.s[2] - 1));
        }
        return { value: k.value, bones: ds.length, r: +r.toFixed(2), t: +t.toFixed(4), ds: +sc.toFixed(3) };
      }).sort((a, b) => a.value - b.value);
    }
    return { key: f.key, label: f.label, range: [f.min, f.max], neutral: f.neutral,
             value: vals[f.key], knots };
  });
}

export function detach() {
  records = [];
  active = [];
  activeLast = [];
  dirty = true;
}
