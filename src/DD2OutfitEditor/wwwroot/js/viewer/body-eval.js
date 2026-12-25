// 体型滑块求值器（纯函数）：源表端点 → 每根骨的「目标量」。
// 不 import THREE、不读 DOM、不 fetch —— viewer/body.js 与离线自检 / 回放共用这一份。
//
// 数据：wwwroot/data/body-sliders.json（v2，由 tools/build-body-sliders-from-edittable.py 从 pak 的
//       EditTable/BodyEditTable_{Female,Male}.user.3 等源表重建）。
// 规则（口径见 docs/architecture.md §5 / 技能 references/body-sliders.md §10）：
//   1. UI 值 → 按 slider.min/max 钳 → ui2f（只有腰高 / 胸部聚拢 / 脸部位置不是恒等）→ clamp（源表 EditValueClamp）
//   2. 分段 _Ratio：v<def → (v−def)/(def−min)；v>def → (v−def)/(max−def)（两段分母不同，如身高 140/180/215）
//   3. 缩放：绝对目标比 = 1 + Σ (端点 s − 1)·|R|（加性）；落 local 由调用方除以父级绝对比
//   4. 位移：Σ 端点 t·|R|（加性）；旋转：端点四元数按 |R| 缩放后相乘
//   5. 身高因子 heightFactor = 内部值 / default（180）——位置那层要乘它

export const HEIGHT_KEY = 'General_Height_Height';
export const IDENTITY_Q = [0, 0, 0, 1];

function num(v, d = 0) {
  return typeof v === 'number' && Number.isFinite(v) ? v : d;
}

export function sliderOf(catalog, key) {
  const list = (catalog && catalog.sliders) || [];
  for (const s of list) if (s.key === key) return s;
  return null;
}

/** UI 值 → 内部值的线性映射（catalog.ui2f）；缺省恒等。 */
export function ui2fOf(catalog, key) {
  const m = catalog && catalog.ui2f && catalog.ui2f[key];
  return Array.isArray(m) && m.length === 2 ? m : [1, 0];
}

/** UI 值 → 内部值：按 slider.min/max 钳 → ui2f → clamp（源表 EditValueClamp，缺就不钳）。 */
export function internalOf(catalog, gender, slider, uiValue) {
  const lo = num(slider.min, -100), hi = num(slider.max, 100);
  const clamped = Math.min(hi, Math.max(lo, num(uiValue, num(slider.neutral, 0))));
  const [a, b] = ui2fOf(catalog, slider.key);
  let v = a * clamped + b;
  const cl = slider.clamp && slider.clamp[gender];
  if (Array.isArray(cl) && cl.length === 2) v = Math.min(num(cl[1], Infinity), Math.max(num(cl[0], -Infinity), v));
  return v;
}

/** 分段 _Ratio：默认值把量程切成两半、两半分母不同。 */
export function ratioOfValue(slider, internal) {
  let lo, def, hi;
  if (Array.isArray(slider.source_range) && slider.source_range.length === 3) {
    lo = num(slider.source_range[0]); def = num(slider.source_range[1]); hi = num(slider.source_range[2]);
  } else {
    def = num(slider.neutral, 0); lo = num(slider.min, def - 100); hi = num(slider.max, def + 100);
  }
  if (internal < def) return def > lo ? (internal - def) / (def - lo) : 0;
  if (internal > def) return hi > def ? (internal - def) / (hi - def) : 0;
  return 0;
}

/** UI 值 → 分段 _Ratio。 */
export function ratioOf(catalog, gender, slider, uiValue) {
  const g = gender === 'M' ? 'M' : 'F';
  return ratioOfValue(slider, internalOf(catalog, g, slider, uiValue));
}

/** 反转：内部值 → 等效 UI 值（回放时把游戏 fusion 值换算成 UI 值用）。ui2f 的 a 为 0 时回 null。 */
export function uiOfInternal(catalog, key, internal) {
  const [a, b] = ui2fOf(catalog, key);
  return a === 0 ? null : (internal - b) / a;
}

/** 四元数按 |R| 缩放（等价 slerp(q, identity, 1−m)）。 */
export function scaledQuat(r, m) {
  const q = [num(r && r[0]), num(r && r[1]), num(r && r[2]), num(r && r[3], 1)];
  const len = Math.hypot(q[0], q[1], q[2], q[3]) || 1;
  let x = q[0] / len, y = q[1] / len, z = q[2] / len, w = q[3] / len;
  if (w < 0) { x = -x; y = -y; z = -z; w = -w; }     // 最短弧
  const sinHalf = Math.hypot(x, y, z);
  if (sinHalf < 1e-8 || m === 0) return [0, 0, 0, 1];
  const theta = 2 * Math.atan2(sinHalf, w);
  const ang = theta * m;
  const s = Math.sin(ang / 2) / sinHalf;
  return [x * s, y * s, z * s, Math.cos(ang / 2)];
}

export function quatMul(a, b) {
  return [
    a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1],
    a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0],
    a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3],
    a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2],
  ];
}

/**
 * 求值：返回 { gender, heightFactor, bones: Map<名字, { s:[3], t:[3], q:[4] }> }
 *   s = 绝对缩放倍率（乘在 rest.s 上；rest.s 一般是 1）
 *   t = 位移增量（未乘 heightFactor，落 local 时由调用方连同 rest.p 一起处理）
 *   q = 旋转增量（单位阵 [0,0,0,1]）
 * 只有表里被点名的骨才会出现在 bones 里；没点名的骨由调用方保持 rest（不抵消父级缩放 → 继承）。
 */
export function evalTargets(catalog, gender, values) {
  const g = gender === 'M' ? 'M' : 'F';
  const bones = new Map();
  let heightFactor = 1;
  for (const s of (catalog && catalog.sliders) || []) {
    const ui = values && Object.prototype.hasOwnProperty.call(values, s.key) ? values[s.key] : s.neutral;
    const internal = internalOf(catalog, g, s, ui);
    const R = ratioOfValue(s, internal);
    if (s.key === HEIGHT_KEY) {
      const def = Array.isArray(s.source_range) ? num(s.source_range[1], 180) : num(s.neutral, 180);
      heightFactor = def > 0 && internal > 0 ? internal / def : 1;
    }
    if (!R) continue;
    const list = (s.joints && s.joints[g]) || [];
    const m = Math.abs(R);
    for (const j of list) {
      const ep = R > 0 ? (j.upper || j.lower) : (j.lower || j.upper);
      if (!ep) continue;
      let b = bones.get(j.name);
      if (!b) bones.set(j.name, b = { s: [0, 0, 0], t: [0, 0, 0], q: null });
      const es = ep.s || [1, 1, 1];
      for (let k = 0; k < 3; k++) b.s[k] += (num(es[k], 1) - 1) * m;
      const et = ep.t || [0, 0, 0];
      for (let k = 0; k < 3; k++) b.t[k] += num(et[k], 0) * m;
      if (Array.isArray(ep.r)) {
        const qs = scaledQuat(ep.r, m);
        b.q = b.q ? quatMul(b.q, qs) : qs;
      }
    }
  }
  const out = new Map();
  for (const [name, b] of bones) {
    out.set(name, {
      s: [1 + b.s[0], 1 + b.s[1], 1 + b.s[2]],
      t: b.t,
      q: b.q || [0, 0, 0, 1],
    });
  }
  return { gender: g, heightFactor, bones: out };
}
