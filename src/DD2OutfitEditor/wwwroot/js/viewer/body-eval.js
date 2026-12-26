// 体型滑块求值器（纯函数）：源表端点 → 每根骨的「目标量」。
// 不 import THREE、不读 DOM、不 fetch —— viewer/body.js 与离线自检 / 回放共用这一份。
//
// 数据：wwwroot/data/body-sliders.json（v2，由 tools/build-body-sliders-from-edittable.py 从 pak 的
//       EditTable/BodyEditTable_{Female,Male}.user.3 等源表重建）。
// 规则（口径见 docs/architecture.md §5 / 技能 references/body-sliders.md §10）：
//   1. UI 值 → 钳到该性别的工具范围 slider.range{F,M} → ui2f（腰高 / 胸部聚拢 / 脸部位置取反）→ × gain[性别]
//      （gain = UI ±100 实际走完量程的几成，来自用户手拖每条滑块最大最小那次的录制 body_trace_measured；
//      内部值再钳到 source_range）。量程 = source_range；不再用源表 EditValueClamp 表（其数值超内部硬顶 ±100）
//   2. 分段 _Ratio：v<def → (v−def)/(def−min)；v>def → (v−def)/(max−def)（两段分母不同，如身高 140/180/215）
//   3. 缩放：绝对目标比 = 1 + Σ (端点 s − 1)·|R|（加性）；落 local 由调用方除以父级绝对比
//   4. 位移：Σ 端点 t·|R|（加性）；旋转：端点四元数按 |R| 缩放后相乘
//   5. heightFactor = 身高内部值 / default（180）只作参考信息；位置靠父骨缩放自然推开，不再乘它

export const HEIGHT_KEY = 'General_Height_Height';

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

/** 该性别的工具滑块范围 [lo, hi]（slider.range{F,M}，缺省 = min/max）。 */
export function rangeOf(slider, gender) {
  const g = gender === 'M' ? 'M' : 'F';
  const r = slider && slider.range && slider.range[g];
  if (Array.isArray(r) && r.length === 2) return [num(r[0], -100), num(r[1], 100)];
  return [num(slider && slider.min, -100), num(slider && slider.max, 100)];
}

/** UI 值 → 内部值：钳到该性别工具范围 → ui2f → × gain[性别] → 钳到 source_range（量程）。
 *  gain = UI ±100 实际走完量程的几成（body_trace_measured 实测中位数）；女胸围 F 0.209 → UI 100 ↔ 内部 21、UI 479 ↔ 内部 100。 */
export function internalOf(catalog, gender, slider, uiValue) {
  const g = gender === 'M' ? 'M' : 'F';
  const [lo, hi] = rangeOf(slider, g);
  const u = Math.min(hi, Math.max(lo, num(uiValue, num(slider.neutral, 0))));
  const [a, b] = ui2fOf(catalog, slider.key);
  const gain = num(slider.gain && slider.gain[g], 1);
  let v = gain * (a * u + b);
  if (Array.isArray(slider.source_range) && slider.source_range.length === 3) {
    v = Math.min(num(slider.source_range[2], Infinity), Math.max(num(slider.source_range[0], -Infinity), v));
  }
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

/** 「表内骨」：任一（非脸部）滑块关节表里出现过的骨名。 */
export function tableBoneNames(catalog) {
  const names = new Set();
  for (const s of (catalog && catalog.sliders) || []) {
    if (typeof s.key === 'string' && s.key.startsWith('Face_')) continue;   // 脸部位置只平移 FacialJnt_Face，不算骨表对象
    for (const g of ['M', 'F']) {
      for (const j of ((s.joints || {})[g] || [])) names.add(j.name);
    }
  }
  return names;
}

/** 「随父」骨：头网格专属的脸/牙/眼/唇/舌/眉/鼻/颊 等 202 个（数据里 inheritBones）。
 *  它们不是体型表的对象，但要跟着头骨缩放（否则身高一拖牙爆）；身体侧的表外骨（胸、*Offset 助手、挂件点）
 *  不随父 —— 世界缩放固定 1.0（否则腰高的脊柱缩放会串到胸上）。 */
export function inheritBoneNames(catalog) {
  return new Set((catalog && catalog.inheritBones) || []);
}

/** 四元数 [x,y,z,w] → 3×3 旋转矩阵（行主序 [[r00,r01,r02],[...]]）。 */
export function quatMat(q) {
  const x = num(q && q[0]), y = num(q && q[1]), z = num(q && q[2]), w = num(q && q[3], 1);
  const len = Math.hypot(x, y, z, w) || 1;
  const X = x / len, Y = y / len, Z = z / len, W = w / len;
  const xx = X * X, yy = Y * Y, zz = Z * Z, xy = X * Y, xz = X * Z, yz = Y * Z;
  const wx = W * X, wy = W * Y, wz = W * Z;
  return [
    [1 - 2 * (yy + zz), 2 * (xy - wz), 2 * (xz + wy)],
    [2 * (xy + wz), 1 - 2 * (xx + zz), 2 * (yz - wx)],
    [2 * (xz - wy), 2 * (yz + wx), 1 - 2 * (xx + yy)],
  ];
}

export function matMul(a, b) {
  const out = [[0, 0, 0], [0, 0, 0], [0, 0, 0]];
  for (let r = 0; r < 3; r++) for (let c = 0; c < 3; c++)
    out[r][c] = a[r][0] * b[0][c] + a[r][1] * b[1][c] + a[r][2] * b[2][c];
  return out;
}

export function matT(a) {
  return [[a[0][0], a[1][0], a[2][0]], [a[0][1], a[1][1], a[2][1]], [a[0][2], a[1][2], a[2][2]]];
}

export function matVec(a, v) {
  return [
    a[0][0] * v[0] + a[0][1] * v[1] + a[0][2] * v[2],
    a[1][0] * v[0] + a[1][1] * v[1] + a[1][2] * v[2],
    a[2][0] * v[0] + a[2][1] * v[1] + a[2][2] * v[2],
  ];
}

/** 3×3 对角阵。 */
export function diag3(v) {
  return [[v[0], 0, 0], [0, v[1], 0], [0, 0, v[2]]];
}

/**
 * 落 local 的纯函数部分（body.js 逐骨调它）。模型对齐游戏实测：
 *   「表里点名的骨自己变缩放；其它骨的世界缩放不变；关节位置随父骨缩放走」。
 *   **表里每一格的 T/R/S 都在「该骨自己的 rest 局部坐标系」里**（RE 关节惯例；实测 FacialJnt_Face 的
 *   rest 轴是世界对齐的 X=左右/Y=上下，而它父骨 Head_0 的轴是 X=上下/Y=左右 —— 位移/缩放若按父系解释
 *   就变成左右移动 / 宽窄变）。所以：
 *   A（该骨自己的局部线性映射，3×3）：当前滑块点名 → diag(rest.s × ent.s)；「随父」→
 *       R_local^T · A_parent · R_local（把父骨在父系里的缩放换到自己的轴里 —— 头按长度拉高时脸跟着
 *       拉高而不是变宽）；其它 → diag(rest.s)（= 单位阵，不变）。
 *   **位移 t 的坐标系分两种**（实测 body_trace_measured 的 local dp == 表上 t 直接加）：
 *   体型表（BodyEditTable）的 t 就是**父系**里的局部位移（Hip 的 y=世界上下、脖子/胸/腰 的水平
 *   dp 逐值对得上表 t）；所以直接加到 rest.p 上。脸部表（FaceEditTable，key 以 Face_ 开头）的 t 在
 *   **骨自己的 rest 局部系**里（FacialJnt_Face 的 rest 轴世界对齐 Y=上下，父骨 Head_0 是 Y=左右 ——
 *   直接加父系会变成左右移），要先经 R_local 旋到父系。
 *   local.p = A_parent ⊙ (rest.p + tParent)。
 *   local.s = rest.s（**不把缩放塞进 bone.scale** —— 骨链里有缩放会剪切：锁骨被扯宽 14%）。
 *   A 由调用方写进 skin 的 boneInverses（A 左乘 restInverse 的 3×4 块 = 「该骨自己的线性变换」）。
 * 返回 { p:[3], s:[3], A:3×3 }。
 */
export function localOf(rest, ent, parentA, inherit) {
  const ps = parentA && parentA.length === 3 ? parentA : diag3([1, 1, 1]);
  const rs = [num(rest.s[0], 1) || 1, num(rest.s[1], 1) || 1, num(rest.s[2], 1) || 1];
  const R = quatMat(rest.q);
  const tRaw = ent ? [num(ent.t[0]), num(ent.t[1]), num(ent.t[2])] : [0, 0, 0];
  const tParent = ent && ent.faceFrame ? matVec(R, tRaw) : tRaw;
  const base = [num(rest.p[0]) + tParent[0], num(rest.p[1]) + tParent[1], num(rest.p[2]) + tParent[2]];
  const p = matVec(ps, base);
  let A;
  if (ent) {
    const es = ent.s || [1, 1, 1];
    const D = diag3([rs[0] * num(es[0], 1), rs[1] * num(es[1], 1), rs[2] * num(es[2], 1)]);
    // 头网格「随父」骨自己也被滑块点名（目前只有脸部表的 FacialJnt_Face，位移 t 无缩放）：
    // 父骨（头）的缩放要照旧继承（换到自己轴里），**再乘上自己这格的点名缩放** ——
    // 若直接当表内骨取绝对值，拖身高时脸骨掉回 1.0：140 脸凸出来、215 牙爆出来。
    A = inherit ? matMul(D, matMul(matT(R), matMul(ps, R))) : D;
  } else if (inherit) {
    A = matMul(matT(R), matMul(ps, R));
  } else {
    A = diag3(rs);
  }
  return { p, s: rs, A };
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
    const faceFrame = typeof s.key === 'string' && s.key.startsWith('Face_');   // 脸部表（FaceEditTable）的位移在骨自己的局部系里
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
      if (!b) bones.set(j.name, b = { s: [0, 0, 0], t: [0, 0, 0], q: null, faceFrame: false });
      if (faceFrame) b.faceFrame = true;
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
      faceFrame: !!b.faceFrame,
    });
  }
  return { gender: g, heightFactor, bones: out };
}
