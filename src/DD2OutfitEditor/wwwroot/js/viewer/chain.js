// 挂件链条物理：C# /api/chain 只给数据，这里只用 verlet 驱动挂件自己的链骨。
// 约束：不写身体骨、不写导出数据、不改权重/可见性；inspect() 里 bodyBones 必须不变。

let rootRef = null;
let instances = [];
let enabled = true;              // 物理全局开启（原角色面板「物理」开关已删，不再有 UI 关它）
let bodyBones = [];
let bodySnapshots = [];          // 兼容旧依赖（resync 时拍）；探针不再用它
let lastBodyBonesChanged = null; // null = 物理没在跑 / 本帧没测；数字 = 物理窗口内身体骨变化根数
let beforeBody = null;           // 复用缓冲：物理前身体骨 local TRS（每根 10 个数）
const cache = new Map();
const tmpMat = new THREE.Matrix4();
const tmpMat2 = new THREE.Matrix4();
const tmpVecA = new THREE.Vector3();
const tmpVecB = new THREE.Vector3();

function num(v, d = 0) {
  return typeof v === 'number' && Number.isFinite(v) ? v : d;
}

function restOf(bone) {
  return bone && bone.userData && bone.userData.__dd2Rest
    ? bone.userData.__dd2Rest
    : null;
}

function vec3(a) {
  return new THREE.Vector3(num(a?.[0]), num(a?.[1]), num(a?.[2]));
}

export async function load(name) {
  if (!name) return null;
  if (cache.has(name)) return cache.get(name);
  try {
    const r = await fetch('/api/chain?name=' + encodeURIComponent(name));
    const data = r.ok ? await r.json() : null;
    cache.set(name, data);
    return data;
  } catch {
    cache.set(name, null);
    return null;
  }
}

function makeInstance(group, root) {
  const bones = [];
  for (const name of (group.bones || [])) {
    const bone = root.getObjectByName(name);
    if (!bone) return null;
    bones.push(bone);
  }
  if (!bones.length || bones.length !== group.nodeCount) return null;

  root.updateMatrixWorld(true);
  const restLocal = [];
  const restWorld = [];
  const prev = [];
  const pos = [];
  for (let i = 0; i < bones.length; i++) {
    const bone = bones[i];
    const r = restOf(bone);
    if (!r) return null;
    restLocal.push({ p: r.p.slice(), q: r.q.slice(), s: r.s.slice() });
    const node = group.nodes?.[i];
    let p;
    if (node && node.basePos) {
      p = bone.localToWorld(vec3(node.basePos));
    } else {
      p = bone.getWorldPosition(new THREE.Vector3());
    }
    restWorld.push(p.clone());
    pos.push(p.clone());
    prev.push(p.clone());
  }

  const seg = [];
  for (let i = 1; i < restWorld.length; i++) seg.push(restWorld[i].distanceTo(restWorld[i - 1]));

  // 游戏里 helm_009_f 是 -4，兜帽可能是 -40；直接乘 k 会差 10 倍。保留方向，按模长封顶。
  const gm = Math.hypot(num(group.gravity?.[0]), num(group.gravity?.[1]), num(group.gravity?.[2]));
  const gs = gm > 1e-6 ? Math.min(gm, 10) / gm : 0;

  const parent = bones[0].parent;
  const anchorParent = parent ? parent : null;
  const parentRestInv = anchorParent
    ? new THREE.Matrix4().copy(anchorParent.matrixWorld).invert()
    : null;

  return {
    group, bones, restLocal, restWorld, pos, prev, seg,
    parentRestInv, anchorRest: restWorld[0].clone(),
    radius: group.nodes?.map(n => num(n.radius, .02)) || [],
    gravity: (group.gravity || [0, -9.8, 0]).map(v => num(v) * gs),
    damping: num(group.damping, .047),
    spring: Math.max(0, Math.min(.5, num(group.springForce, .03))),
    hardness: Math.max(0, Math.min(1, num(group.hardness, 0))),
    matched: !!group.matched,
    reason: group.reason || null,
  };
}

function clearInstances() {
  for (const inst of instances) resetInstance(inst);
  instances = [];
}

export function attach(root, datasets) {
  rootRef = root;
  clearInstances();
  bodyBones = [];
  bodySnapshots = [];
  if (!root) return;
  const chainNames = new Set();
  for (const set of (datasets || [])) {
    if (!set || !set.data || !Array.isArray(set.data.groups)) continue;
    for (const g of set.data.groups) {
      if (!g.matched) {
        instances.push({ group: g, matched: false, reason: g.reason || 'unmatched' });
        continue;
      }
      const inst = makeInstance(g, root);
      if (inst) {
        instances.push(inst);
        for (const b of inst.bones) chainNames.add(b.name);
      } else {
        instances.push({ group: g, matched: false, reason: 'bone_missing' });
      }
    }
  }
  root.traverse(o => {
    if (!o.isBone || chainNames.has(o.name)) return;
    bodyBones.push(o);
  });
  resync();
  reset();
}

export function setEnabled(on) {
  enabled = !!on;
  if (!enabled) reset();
}

export function isEnabled() {
  return enabled;
}

function resetInstance(inst) {
  if (!inst || !inst.bones) return;
  for (let i = 0; i < inst.bones.length; i++) {
    const bone = inst.bones[i];
    const r = inst.restLocal[i];
    bone.position.fromArray(r.p);
    bone.quaternion.fromArray(r.q);
    bone.scale.fromArray(r.s);
  }
}

export function reset() {
  for (const inst of instances) {
    if (!inst.bones) continue;
    resetInstance(inst);
    for (let i = 0; i < inst.pos.length; i++) {
      inst.pos[i].copy(inst.restWorld[i]);
      inst.prev[i].copy(inst.restWorld[i]);
    }
  }
  if (rootRef) rootRef.updateMatrixWorld(true);
}

function setWorld(bone, world) {
  if (!bone.parent) return;
  tmpMat.copy(bone.parent.matrixWorld).invert();
  const local = tmpVecB.copy(world).applyMatrix4(tmpMat);
  bone.position.copy(local);
  bone.updateMatrixWorld(false);
}

/* 物理窗口探针：只在 update() 前后比身体骨的 local TRS。
   动画在 hook 之前写骨，不进这个窗口，所以动画开着断言依然有效。
   用 local 而不是 matrixWorld：update() 中途不会刷新整棵树的 world 矩阵，
   拿 matrixWorld 比会永远相等（假阴性）。 */
function snapshotBody() {
  const n = bodyBones.length;
  if (!beforeBody || beforeBody.length !== n * 10) beforeBody = new Float64Array(n * 10);
  for (let i = 0; i < n; i++) {
    const b = bodyBones[i], o = i * 10;
    beforeBody[o] = b.position.x; beforeBody[o + 1] = b.position.y; beforeBody[o + 2] = b.position.z;
    beforeBody[o + 3] = b.quaternion.x; beforeBody[o + 4] = b.quaternion.y;
    beforeBody[o + 5] = b.quaternion.z; beforeBody[o + 6] = b.quaternion.w;
    beforeBody[o + 7] = b.scale.x; beforeBody[o + 8] = b.scale.y; beforeBody[o + 9] = b.scale.z;
  }
}

function measureBody() {
  if (!beforeBody) return 0;
  let changed = 0;
  for (let i = 0; i < bodyBones.length; i++) {
    const b = bodyBones[i], o = i * 10;
    if (Math.abs(b.position.x - beforeBody[o]) > 1e-6 ||
        Math.abs(b.position.y - beforeBody[o + 1]) > 1e-6 ||
        Math.abs(b.position.z - beforeBody[o + 2]) > 1e-6 ||
        Math.abs(b.quaternion.x - beforeBody[o + 3]) > 1e-6 ||
        Math.abs(b.quaternion.y - beforeBody[o + 4]) > 1e-6 ||
        Math.abs(b.quaternion.z - beforeBody[o + 5]) > 1e-6 ||
        Math.abs(b.quaternion.w - beforeBody[o + 6]) > 1e-6 ||
        Math.abs(b.scale.x - beforeBody[o + 7]) > 1e-6 ||
        Math.abs(b.scale.y - beforeBody[o + 8]) > 1e-6 ||
        Math.abs(b.scale.z - beforeBody[o + 9]) > 1e-6) changed++;
  }
  return changed;
}

export function update(dt) {
  if (!enabled || !rootRef || !instances.length) { lastBodyBonesChanged = null; return 0; }
  const step = Math.min(Math.max(num(dt, 0), 0), 1 / 30);
  if (step <= 0) return 0;
  rootRef.updateMatrixWorld(true);
  snapshotBody();
  let moved = 0;

  for (const inst of instances) {
    if (!inst.bones) continue;
    const n = inst.bones.length;
    if (n < 2) continue;

    // 第一根锚在父骨上：父骨当前的 world 变化会带动整条链。
    if (inst.parentRestInv) {
      tmpMat2.copy(inst.bones[0].parent.matrixWorld).multiply(inst.parentRestInv);
      inst.pos[0].copy(inst.anchorRest).applyMatrix4(tmpMat2);
    }
    inst.prev[0].copy(inst.pos[0]);

    const g = inst.gravity;
    const k = 0.35;
    const damp = Math.max(0, Math.min(0.95, 1 - inst.damping));
    for (let i = 1; i < n; i++) {
      tmpVecA.copy(inst.pos[i]).sub(inst.prev[i]).multiplyScalar(damp);
      inst.prev[i].copy(inst.pos[i]);
      inst.pos[i].add(tmpVecA);
      inst.pos[i].x += num(g[0]) * k * step * step;
      inst.pos[i].y += num(g[1]) * k * step * step;
      inst.pos[i].z += num(g[2]) * k * step * step;
    }

    // hardness 作为刚性：0.1 时比默认稍硬，仍不把链条焊死。
    const iterations = 3 + Math.round(inst.hardness * 3);
    const stiffness = 0.5 * (1 + inst.hardness);
    for (let iter = 0; iter < iterations; iter++) {
      inst.pos[0].copy(inst.prev[0]);
      for (let i = 1; i < n; i++) {
        const a = inst.pos[i - 1], b = inst.pos[i];
        tmpVecA.copy(b).sub(a);
        const len = tmpVecA.length();
        const want = inst.seg[i - 1] || 0.01;
        if (len < 1e-6) continue;
        const fix = (len - want) / len * stiffness;
        if (i > 1) a.addScaledVector(tmpVecA, fix);
        b.addScaledVector(tmpVecA, -fix);
      }
    }

    // springForce 是链回到静止形状的回位力，放在约束之后、写骨之前。
    for (let i = 1; i < n; i++) {
      inst.pos[i].lerp(inst.restWorld[i], inst.spring);
    }
    inst.pos[0].copy(inst.prev[0]);

    for (let i = 0; i < n; i++) {
      setWorld(inst.bones[i], inst.pos[i]);
      // 黑匣子：链骨被推到离「建链时记的静止位置」超过 5cm 就留一行（每组只记第一次）。
      // 随机绑定错位/attach 时机错时，这一行会随 inspectChains().drift 交给 C# 写进 app.log ——
      // 一次就能分清是「建链时静止位置记错了」还是「verlet 把它推走的」。
      if (!inst.drift && inst.restWorld[i]) {
        const d = inst.pos[i].distanceTo(inst.restWorld[i]);
        if (d > 0.05) {
          const w = inst.restWorld[i];
          inst.drift = `group=${(inst.group && inst.group.name) || '?'} bone=${inst.bones[i].name} ` +
            `dist=${d.toFixed(3)} rest=(${w.x.toFixed(2)},${w.y.toFixed(2)},${w.z.toFixed(2)})`;
        }
      }
      moved++;
    }
  }
  lastBodyBonesChanged = measureBody();
  return moved;
}

export function resync() {
  if (!rootRef) return;
  rootRef.updateMatrixWorld(true);
  bodySnapshots = bodyBones.map(b => b.matrixWorld.clone());
}

export function inspect() {
  const chainBones = [];
  const groups = [];
  for (const inst of instances) {
    if (!inst.group) continue;
    groups.push({
      group: inst.group.name,
      nodeCount: inst.group.nodeCount,
      bones: inst.group.bones || [],
      matched: !!inst.matched,
      reason: inst.reason || null,
    });
    if (inst.bones) for (const b of inst.bones) chainBones.push(b.name);
  }
  return {
    enabled,
    groups,
    chainBones,
    chainBoneCount: chainBones.length,
    bodyBoneCount: bodyBones.length,
    // 黑匣子：偏离建链时静止位置超过 5cm 的链骨（每组只留第一条），没飘就是空数组
    drift: instances.map(i => i.drift).filter(Boolean),
    // null = 物理关闭或本帧没测（不要沿用上一帧结果）；数字 = 物理窗口内身体骨变化根数
    bodyBonesChanged: enabled ? lastBodyBonesChanged : null,
  };
}

export function clear() {
  clearInstances();
  rootRef = null;
  bodyBones = [];
  bodySnapshots = [];
  lastBodyBonesChanged = null;
  beforeBody = null;
}
