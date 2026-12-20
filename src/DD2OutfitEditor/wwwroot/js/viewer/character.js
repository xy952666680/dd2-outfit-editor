'use strict';
/* 角色级骨树：唯一 Bone 树 + skin 全局重映射（3.4 第 1/2 步）。
   设计见 docs/architecture.md 的 3D 岛章节：

   - 由 island 持有，跨 showMannequin 复用；clearScene 会把它从 root 移除，
     所以每次上台后要 attach(root)，切到单件场景不要 attach。
   - 骨名并集：body 先装配，之后逐网格补名；同名父冲突以先到者（body）为准并记日志。
   - rest 只首次创建时写，后续同名网格只比对；不同就记日志，不覆盖。
   - 新骨追加到 bones 尾部，全局下标永不变；旧装备的骨留作空闲骨，不回收。
   - 每张网格用自己的 boneRest 算 boneInverses（不读当前姿势），共享 Bone 实例，
     但各自 new Skeleton —— 动画播放中换装也不会把动画姿势焊进逆绑定矩阵。

   本文件只碰骨架：不碰材质、可见性、相机、导出数据。 */

const REST_EPS = 1e-4;
const TAG = '[dd2 skeleton]';

const warn = (...args) => { try { console.warn(TAG, ...args); } catch { /* 日志失败不影响渲染 */ } };

function restMatrix(rest, o) {
  const p = new THREE.Vector3(rest[o], rest[o + 1], rest[o + 2]);
  const q = new THREE.Quaternion(rest[o + 3], rest[o + 4], rest[o + 5], rest[o + 6]);
  const s = new THREE.Vector3(rest[o + 7], rest[o + 8], rest[o + 9]);
  return new THREE.Matrix4().compose(p, q, s);
}

function sameRest(a, ao, b, bo) {
  for (let i = 0; i < 10; i++) {
    if (Math.abs(a[ao + i] - b[bo + i]) > REST_EPS) return false;
  }
  return true;
}

/* parentName：本网格骨表里 i 的父骨名；没有父（-1/越界）返回 null */
function parentNameOf(names, parents, i) {
  const p = parents[i];
  if (p == null || p < 0 || p >= names.length) return null;
  return names[p];
}

/**
 * 角色级骨树。同一个实例跨多次 showMannequin 复用。
 * 性别变化时 ensure(gender) 会整树重建（generation++），因为男女骨名/rest 不同。
 */
export function createCharacter() {
  let generation = 0;
  let gender = null;
  let boneRoot = null;
  let bones = [];              // Bone[]，全局下标
  let names = [];              // 骨名，与 bones 等长
  let parentNames = [];        // 父骨名，null = 根
  let rest = [];               // 每根 10 个 float（pos3 + quat4 + scale3）
  let restWorld = [];          // 每根 bone 的 rest 世界矩阵（整树共享一份，用于校验/调试）
  const index = new Map();     // name -> globalIndex
  let owner = [];              // 首次提供该骨的网格名
  const used = new Set();      // 本次装配实际引用到的全局下标（stats 的 idle 用）
  let lastStats = { meshes: [] };

  function resetStore() {
    boneRoot = new THREE.Group();
    boneRoot.name = '__bones';
    bones = [];
    names = [];
    parentNames = [];
    rest = [];
    restWorld = [];
    owner = [];
    index.clear();
    used.clear();
    lastStats = { meshes: [] };
  }

  function ensure(g) {
    const want = g === 'M' ? 'M' : g === 'F' ? 'F' : null;
    if (!boneRoot || (want && want !== gender)) {
      generation++;
      gender = want;
      resetStore();
    }
    return boneRoot;
  }

  /* 新增一根骨：写 rest（只此一次）、挂父。父可能还没入表，由调用方在补名结束后统一挂。 */
  function addBone(name, restValues, offset, meshName) {
    const gi = bones.length;
    const bone = new THREE.Bone();
    bone.name = name;
    bones.push(bone);
    names.push(name);
    parentNames.push(null);
    owner.push(meshName);

    const r = new Array(10);
    for (let i = 0; i < 10; i++) r[i] = restValues ? restValues[offset + i] : (i === 3 || i === 7 || i === 8 || i === 9 ? 1 : 0);
    rest.push(r);
    bone.position.set(r[0], r[1], r[2]);
    bone.quaternion.set(r[3], r[4], r[5], r[6]);
    bone.scale.set(r[7], r[8], r[9]);
    bone.userData.__dd2Rest = { p: r.slice(0, 3), q: r.slice(3, 7), s: r.slice(7, 10) };
    bone.userData.__dd2BoneId = gi;
    index.set(name, gi);
    return gi;
  }

  /* 把本网格的骨表并进角色树，返回 { remap: Int32Array, ... }。
     remap[i] = 本网格第 i 根骨在全局骨数组里的下标（skin.index 用它替换）。 */
  function addMesh(data, meshName) {
    const meshNames = Array.isArray(data?.bones) ? data.bones : null;
    if (!meshNames || !meshNames.length) return null;
    if (!boneRoot) ensure(null);

    const parents = Array.isArray(data.boneParents) ? data.boneParents : [];
    const meshRest = Array.isArray(data.boneRest) && data.boneRest.length === meshNames.length * 10
      ? data.boneRest : null;
    if (!meshRest) warn('mesh without boneRest, falling back to character rest', meshName);

    const remap = new Int32Array(meshNames.length);
    const fresh = [];          // 本次新增的全局下标（补名后统一挂父）
    let reused = 0, added = 0, conflictParent = 0, conflictRest = 0;

    // 第一遍：补名 + 首次写 rest
    for (let i = 0; i < meshNames.length; i++) {
      const name = meshNames[i];
      const hit = index.get(name);
      if (hit != null) {
        remap[i] = hit;
        used.add(hit);
        reused++;
        const wantParent = parentNameOf(meshNames, parents, i);
        if ((parentNames[hit] || null) !== wantParent) {
          conflictParent++;
          warn('parent conflict', name, 'kept', parentNames[hit], 'from', owner[hit], 'got', wantParent, 'from', meshName);
        }
        if (meshRest && !sameRest(meshRest, i * 10, rest[hit], 0)) {
          conflictRest++;
          warn('rest conflict', name, 'kept', owner[hit], 'differs in', meshName);
        }
        continue;
      }
      remap[i] = addBone(name, meshRest, i * 10, meshName);
      used.add(remap[i]);
      fresh.push(i);
      added++;
    }

    // 第二遍：新骨挂父（父可能是本网格后面才出现的骨，此时已全部入表）
    for (const i of fresh) {
      const gi = remap[i];
      const pn = parentNameOf(meshNames, parents, i);
      parentNames[gi] = pn;
      if (!pn) { boneRoot.add(bones[gi]); continue; }
      const pi = index.get(pn);
      if (pi == null) { warn('parent bone missing', names[gi], '<-', pn, 'from', meshName); boneRoot.add(bones[gi]); continue; }
      bones[pi].add(bones[gi]);
    }

    // 旧骨可能因为父骨新补进来而需要重挂（只在本网格父名不同于已记录的 null 根时发生）
    // 仅当父名刚刚变得可解析时才有意义；上面 fresh 已覆盖，已有的骨不再改父。

    // 统计只随 meta 返回，由 island 在整次装配成功后 setStats() 提交：
    // addMesh 会被调两次（并集趟 + 建几何趟），而且中途 stale 的装配不该污染探针。
    // MOD 替换件常见：网格自带的 root 骨带一个旋转（实测 -90°X），而角色 root 是单位阵。
    // 骨名全对上、只有 root 的 rest 不同 → 共享骨树用的是角色的 root，几何就被拧到别处。
    // Δ = 本网格 root 的 rest（相对角色 root）= 该网格作者用的「入口变换」，绑定时补上它。
    const rootDelta = (() => {
      if (!meshRest) return null;
      const ri = meshNames.indexOf('root');
      if (ri < 0) return null;
      const o = ri * 10;
      const m = restMatrix(meshRest, o);
      const body = new THREE.Matrix4();
      if (m.equals(body)) return null;              // 与角色 root 一致 → 不用补
      return m;
    })();

    const stat = { name: meshName, bones: meshNames.length, reused, added, conflictParent, conflictRest,
      rootDelta: !!rootDelta };
    return { remap, names: meshNames, parents, restData: meshRest, rootDelta, stat };
  }

  /* 该网格自己的 rest 世界矩阵 → 逆矩阵，按全局下标填；未引用的位置留单位阵。
     不读 scene 里当前姿势：动画播放中换装、或重建 mesh 都能绑对。 */
  function inversesFor(meta) {
    const total = bones.length;
    const inverses = new Array(total);
    const identity = new THREE.Matrix4();
    for (let i = 0; i < total; i++) inverses[i] = identity;   // 共享同一个单位阵没问题，Skeleton 只读

    const world = new Map();   // localIdx -> Matrix4
    const localM = i => {
      const cached = world.get(i);
      if (cached) return cached;
      const p = meta.parents[i];
      const parentWorld = (p != null && p >= 0 && p < meta.names.length)
        ? localM(p) : identity;
      const r = meta.restData
        ? meta.restData
        : rest[meta.remap[i]];                                  // 本网格没 rest → 用角色树的（并记过日志）
      const off = meta.restData ? i * 10 : 0;
      const m = parentWorld.clone().multiply(restMatrix(r, off));
      world.set(i, m);
      return m;
    };

    for (let i = 0; i < meta.names.length; i++) {
      const gi = meta.remap[i];
      const m = localM(i);
      restWorld[gi] = m;
      inverses[gi] = m.clone().invert();
    }
    return inverses;
  }

  /* 把一张 SkinnedMesh 绑到共享骨实例上：骨数组全局、inverses 用自己的 rest。
     两个约束一起满足：
     1) three 的 bind(skeleton) 在不传 bindMatrix 时会强制 calculateInverses()，
        把这里按 rest 算好的 inverses 整个覆盖（r150+ 行为）→ 必须显式传 bindMatrix；
     2) bindMatrix 仍取该 mesh 自己的 world（方案 §3「保留每件自己的 bindMatrix」），
        这样将来 group 带位移时不会错位；mannequin 的 group 是 identity，等价于单位阵。 */
  function bindMesh(mesh, meta) {
    if (!mesh || !meta) return false;
    const skeleton = new THREE.Skeleton(bones, inversesFor(meta));
    mesh.updateWorldMatrix(true, false);
    // bindMatrix 默认取网格世界矩阵；带 Δ 的网格再左乘它：
    // 世界 = 角色的（root 单位阵），随后的 inverses 仍取该网格自己的 rest，
    // 于是静止时 Δ 两侧抵消，几何回到作者摆放的位置；动画只动骨头，Δ 不受影响。
    const bindMatrix = meta.rootDelta
      ? meta.rootDelta.clone().multiply(mesh.matrixWorld)
      : mesh.matrixWorld.clone();
    mesh.bind(skeleton, bindMatrix);
    return true;
  }

  /* 重映射一个网格的 skin.index（本组下标 → 全局下标）。返回新数组，权重不动。 */
  function remapSkin(remap, skinIndex) {
    const out = new Uint16Array(skinIndex.length);
    for (let i = 0; i < skinIndex.length; i++) {
      const local = skinIndex[i];
      out[i] = local >= 0 && local < remap.length ? remap[local] : 0;
    }
    return out;
  }

  function attach(sceneRoot) {
    if (!boneRoot || !sceneRoot) return false;
    if (boneRoot.parent !== sceneRoot) sceneRoot.add(boneRoot);
    return true;
  }

  function detach() {
    if (boneRoot?.parent) boneRoot.parent.remove(boneRoot);
  }

  function stats() {
    return {
      generation,
      gender,
      bones: bones.length,
      idle: Math.max(0, bones.length - used.size),
      idleBones: Math.max(0, bones.length - used.size),      // 方案 §8.5 的命名
      activeBones: used.size,
      attached: !!boneRoot?.parent,
      meshes: lastStats.meshes.slice(),
    };
  }

  function clearStats() { lastStats = { meshes: [] }; used.clear(); }

  /* 装配成功后提交探针数据（中途 stale 的装配不提交，避免探针被清空/串台） */
  function setStats(list) { lastStats = { meshes: (list || []).slice() }; }

  function reset() { generation++; gender = null; resetStore(); }

  return {
    ensure, addMesh, bindMesh, remapSkin, attach, detach, stats, clearStats, setStats, reset,
    get root() { return boneRoot; },
    get generation() { return generation; },
    get boneCount() { return bones.length; },
  };
}
