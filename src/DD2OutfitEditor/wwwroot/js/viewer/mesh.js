'use strict';
/* 单件网格：造 THREE.Group（几何 / 材质 / 贴图 / 掩码），再交 scene.show('edit', [group])。
   本文件不碰 root —— 场景（root / clearScene / 取景 / 统计）唯一归属地是 viewer/scene.js。 */

import { S, CAT_PFX } from '../core/state.js';
import { $, T, isNullTexPath } from '../core/util.js';
import { apiMesh, apiMdf, apiTex } from '../core/api.js';
import { hooks } from '../core/hooks.js';
import { show, fitDistance, updateCamera, frameAll, setFitBox, setFitPoints } from '../viewer/scene.js';

/* 分类 → 网格名前缀（ui/list.js 里的 filterOf 用的是同一张表，这里网格候选名要用到） */

/* ---------------- 部位件行 ---------------- */
/* 假人模式下中栏要显示分组，但预览不归这里管。
   注意：renderPart() 在假人模式下会 setTimeout 调本函数，所以本函数
   只有在「状态真的变了」时才允许 hooks.renderEditor()，否则会
   renderEditor → renderPart → ensurePartMeshForEditor → renderEditor 无限循环，
   主线程被占死，表现就是「开假人后点不动 tab」。 */
let ensuringPart = false;
export async function ensurePartMeshForEditor() {
  if (ensuringPart) return;
  ensuringPart = true;
  try {
    const v = S.cur?.p?.[S.part];
    if (!v) return;
    const name = S.id2name.get(Number(v[0]) >>> 0);
    if (!name) {                                  // 没设网格 → 中栏显示「无」
      if (S.mesh || S.meshName || S.meshMissing !== 'none') {
        S.mesh = null; S.meshName = null; S.meshMissing = 'none';
        hooks.renderEditor();
      }
      return;
    }
    const myPart = S.part, myCur = S.cur;
    let changed = false;
    if (!(S.mesh && S.meshName === name)) {          // 已经是这个网格就不重复拉
      const d = await fetchMeshData(name);
      if (!d) return;
      if (S.part !== myPart || S.cur !== myCur) return;   // 期间切走了，丢弃
      S.mesh = d; S.meshName = name; S.meshMissing = null;
      changed = true;
    }
    // 子件同时预览（不再有主/子模式、也没有显示子网格开关）
    const subName = S.id2name.get(Number(v[2]) >>> 0);
    if (subName) {
      if (!S.subMesh || S.subMeshName !== subName) {
        const sd = await fetchMeshData(subName);
        if (sd && S.part === myPart && S.cur === myCur) {
          S.subMesh = sd; S.subMeshName = subName; changed = true;
        }
      }
    } else if (S.subMesh) { S.subMesh = null; S.subMeshName = null; changed = true; }
    if (changed) hooks.renderEditor();
  } finally { ensuringPart = false; }
}


export async function ensureMatCandidates(meshName, rerender = true) {
  if (S.matCand.has(meshName)) return S.matCand.get(meshName);
  try {
    const r = await fetch('/api/materials?mesh=' + encodeURIComponent(meshName)).then(x => x.json());
    if (r && !r.error) {
      S.matCand.set(meshName, r.candidates || []);
      if (r.companions) S.meshComp.set(meshName, r.companions);
      if (rerender && S.cur) hooks.renderEditor();     // 候选到位后刷新下拉
      return S.matCand.get(meshName);
    }
  } catch { /* 忽略 */ }
  return [];
}

/// 换网格后挑材质表：**顺序完全照服务端**（样式表配对次数 + 覆盖度，见 `MeshMaterials.Resolve`）。
/// 这里不按名字打分、也不再自己筛「全命中」——3D 只负责显示，用户选哪份就套哪份；
/// 服务端首位就是数据里配得最多的那份，再叠一层覆盖度判断等于对数据做第二遍裁决。
export function pickMaterial(meshName, cand) {
  if (!cand || !cand.length) return null;
  return cand.find(c => c.hit > 0) || null;
}

/* 用哪份 mdf 套贴图：先信调用方给的提示名，覆盖不全再按材质名反查。
   女性网格很常见 mdf 不叫网格名（pants_003_lg_f 的 mdf 是 pants_003_lg_m，材质名相同），
   只按名字取就是「mdf_not_found → 整组没贴图 → 白模/金属紫」，看起来像丢材质。 */
export async function resolveMdfFor(meshData, hints = []) {
  const key = meshData?.name;
  const mats = meshData?.materials || [];
  const covers = by => !!by && mats.some(name => by.has(name));
  const full = by => !!by && mats.length > 0 && mats.every(name => by.has(name));

  let partial = null;
  for (const hint of hints) {
    if (!hint) continue;
    const by = await getMdf(hint);
    if (full(by)) return by;
    if (!partial && covers(by)) partial = by;
  }
  if (partial) return partial;      // 提示名有效就用它：用户在批量里换材质改的正是这个

  // 提示名全都覆盖不到（女性网格的 mdf 常是别的名字）才反查一次，并把结果记住
  if (key && S.mdfByMesh.has(key)) {
    const decided = S.mdfByMesh.get(key);
    return decided ? await getMdf(decided) : null;
  }

  const name = meshData?.name;
  if (!name) return null;
  const best = pickMaterial(name, await ensureMatCandidates(name, false));
  const by = best ? await getMdf(best.mdf2) : null;
  const ok = covers(by) ? by : null;
  S.mdfByMesh.set(name, ok ? best.mdf2 : '');
  return ok;
}

/* 骨骼：同一个 Group 内按名字复用 Bone；根挂到 Group（与 SkinnedMesh 同父），
   这样 frameAll/frameEdit 移动容器时，bindMatrixInverse 与 boneMatrix 的位移互相抵消。
   data.bones 缺失 = 该网格没有骨骼，保持现有静态 Mesh 路径。 */
function ensureBoneStore(group, data) {
  if (!data || !Array.isArray(data.bones) || !data.bones.length) return null;
  let store = group.userData.__dd2Skeleton;
  if (!store) {
    store = { boneRoot: new THREE.Group(), bones: new Map() };
    store.boneRoot.name = '__bones';
    group.userData.__dd2Skeleton = store;
    group.add(store.boneRoot);
  }

  const names = data.bones;
  const parents = Array.isArray(data.boneParents) ? data.boneParents : [];
  const rest = Array.isArray(data.boneRest) && data.boneRest.length === names.length * 10 ? data.boneRest : null;
  const list = new Array(names.length);
  for (let i = 0; i < names.length; i++) {
    const key = names[i];
    let bone = store.bones.get(key);
    if (!bone) {
      bone = new THREE.Bone();
      bone.name = key;
      store.bones.set(key, bone);
    }
    if (rest) {
      const o = i * 10;
      bone.position.set(rest[o], rest[o + 1], rest[o + 2]);
      bone.quaternion.set(rest[o + 3], rest[o + 4], rest[o + 5], rest[o + 6]);
      bone.scale.set(rest[o + 7], rest[o + 8], rest[o + 9]);
      bone.userData.__dd2Rest = {
        p: rest.slice(o, o + 3),
        q: rest.slice(o + 3, o + 7),
        s: rest.slice(o + 7, o + 10),
      };
    }
    list[i] = bone;
  }

  for (let i = 0; i < list.length; i++) {
    const bone = list[i];
    if (bone.parent) continue;          // 同一骨在多张表里父可能不同，以第一次挂载为准
    const p = parents[i];
    if (p >= 0 && p < list.length) list[p].add(bone);
    else store.boneRoot.add(bone);
  }
  return { list };
}

/* 只认形状完整的 skin：长度必须 = 顶点数 * 4，索引必须落在骨骼表内 */
function skinAttributeOf(group, bones, vertexCount) {
  const skin = group && group.skin;
  if (!skin || !Array.isArray(skin.index) || !Array.isArray(skin.weight)) return null;
  if (skin.index.length !== vertexCount * 4 || skin.weight.length !== vertexCount * 4) return null;
  if (!bones || !bones.length) return null;
  for (let i = 0; i < skin.index.length; i++) {
    const bone = skin.index[i];
    if (bone < 0 || bone >= bones.length) return null;
  }
  return skin;
}

/* 造 Group：几何 + 材质。不碰 root，也不写 S.groups（show 里的 clearScene 会清表，登记放在 show 之后）
   character 传入角色级骨树（viewer/character.js）时走「全局骨架」路径：
   - skin.index 重映射成全局骨下标，geometry 不进 S.geoCache（缓存里存的是 per-group 下标，会串）；
   - 共享 Bone 实例，每张网格用自己的 rest 建自己的 Skeleton（character.bindMesh）。
   不传 character 时保持单件路径：本组一套 Bone/Skeleton，几何按 meshName 缓存。 */
export function buildGeometry(data, append = false, host = null, name = null, character = null) {
  // 高亮要按「这件 + 这个部位」过滤，所以网格上得记下建造时的部位与样式
  const buildPart = S.part;
  const buildCur = S.cur;
  const group = host || new THREE.Group();
  // 几何按 meshName 缓存：同一网格再次上台时复用 BufferGeometry，由 geoCache 负责引用保护与 dispose
  const entry = name && !character ? S.geoCache.entry(name) : null;
  const cached = entry ? (entry.geometries || (entry.geometries = [])) : null;
  const meta = character ? character.addMesh(data, name) : null;
  const skeleton = character ? null : ensureBoneStore(group, data);
  const skinned = [];
  data.groups.forEach((g, index) => {
    let geo = cached ? cached[index] : null;
    const verts = g.v.length / 3;
    const skin = (skeleton || meta) ? skinAttributeOf(g, data.bones, verts) : null;
    if (!geo) {
      geo = new THREE.BufferGeometry();
      geo.setAttribute('position', new THREE.Float32BufferAttribute(g.v, 3));
      geo.setIndex(g.i);
      if (g.n && g.n.length === g.v.length) geo.setAttribute('normal', new THREE.Float32BufferAttribute(g.n, 3));
      else geo.computeVertexNormals();
      if (g.t && g.t.length === (g.v.length / 3) * 2) geo.setAttribute('uv', new THREE.Float32BufferAttribute(g.t, 2));
      // 第二套 UV（TEXCOORD1）：DetailMap_UseSecondaryUV=1 的材质用它（Character_Detail 的 DetailMap）
      if (g.t2 && g.t2.length === (g.v.length / 3) * 2) geo.setAttribute('uv1', new THREE.Float32BufferAttribute(g.t2, 2));
      if (cached) {
        geo.userData.__dd2Cached = true;   // clearScene 不直接 dispose，交给 geoCache
        cached[index] = geo;
      }
    }
    if (skin && !geo.getAttribute('skinIndex')) {
      // 全局骨架路径：本组下标 → 全局下标（权重不变，3.1 已归一）
      const indices = meta ? character.remapSkin(meta.remap, skin.index) : skin.index;
      geo.setAttribute('skinIndex', new THREE.Uint16BufferAttribute(indices, 4));
      geo.setAttribute('skinWeight', new THREE.Float32BufferAttribute(skin.weight, 4));
    }
    const color = S.palette[g.gid % S.palette.length];
    const mat = new THREE.MeshStandardMaterial({
      color, metalness: .12, roughness: .62, side: THREE.DoubleSide, flatShading: false,
      emissive: new THREE.Color(0x000000),
    });
    const mesh = skin
      ? new THREE.SkinnedMesh(geo, mat)
      : new THREE.Mesh(geo, mat);
    if (skin) {
      // 骨骼一动就被视锥裁掉是 SkinnedMesh 的默认坑；绑定等整组摆好再统一做
      mesh.frustumCulled = false;
      if (character && meta) character.bindMesh(mesh, meta);
      else skinned.push({ mesh, bones: skeleton.list });
    }
    mesh.userData.gid = g.gid;
    mesh.userData.meshName = name || null;   // 3D 高亮按网格名找（批量里 gid 会跨样式重复）
    mesh.userData.matIdx = g.mat;
    mesh.userData.submeshIndex = index;   // 「文件修改」页的连通块隐藏按这个下标对 /api/mesh 的 groups
    mesh.userData.sub = append;      // 子件网格：不参与鼠标拾取
    mesh.userData.__dd2BaseVisible = true;   // 装配层基线：掩码没表态时回落到它
    mesh.userData.part = buildPart;  // 同一个 gid 在 AM/BD 都有，高亮只点亮当前部位
    mesh.userData.style = buildCur;
    group.add(mesh);
  });

  if (skinned.length) {
    // 先把 Group 与世界矩阵摆好，再建 Skeleton / bind（默认 AttachedBindMode，不传单位矩阵）
    group.updateMatrixWorld(true);
    for (const item of skinned) {
      const bones = new THREE.Skeleton(item.bones);
      item.mesh.bind(bones);
    }
  }
  return group;
}

/* show() 里先 clearScene（清空 S.groups 与 root），所以网格只能在 show 之后登记进高亮表 */
export function registerGroups(groups) {
  for (const group of [].concat(groups || [])) {
    if (!group) continue;
    for (const mesh of group.children) {
      // 子件网格也登记（带 sub 标记）：高亮按作用域里的主/子区分（highlight.js），两边都登记
      const gid = mesh.userData.gid;
      if (gid == null) continue;
      if (!S.groups.has(gid)) S.groups.set(gid, []);
      S.groups.get(gid).push(mesh);
    }
  }
}

/* 取景必须在 show 之后：clearScene 会复位 pan / S.userZoom / 取景盒 */
function frameEdit(group, data) {
  // 居中 + 相机适配：用分位数 bbox，避免个别离群顶点把整个模型缩成一点
  const box = robustBox(data.groups);
  const c = box.getCenter(new THREE.Vector3());
  group.position.copy(c).negate();   // 绝对赋值：多次载入不会累积偏移
  const size = box.getSize(new THREE.Vector3());
  // 取景采样：robustBox 里的真实顶点（相对居中点），不用盒子空角
  const pts = [];
  for (const g of data.groups || []) {
    const v = g.v;
    if (!v || !v.length) continue;
    const step = Math.max(1, Math.floor((v.length / 3) / 800));
    for (let i = 0; i < v.length; i += step * 3) {
      const x = v[i], y = v[i + 1], z = v[i + 2];
      if (x < box.min.x || x > box.max.x || y < box.min.y || y > box.max.y || z < box.min.z || z > box.max.z) continue;
      pts.push(new THREE.Vector3(x - c.x, y - c.y, z - c.z));
    }
  }
  if (pts.length) setFitPoints(pts);
  else setFitBox(size.x / 2, size.y / 2, size.z / 2);
  fitDistance();
  updateCamera();
}

/* 当前单件预览的容器：applyMaterials 要在里面找网格（原来是遍历 root.children） */
let editGroup = null;

/* ---------------- 装配一件（唯一实现） ----------------
   编辑器 loadMesh、批量替换网关都走这里，保证「同样的入参 → 同样的画面」。
   只做：建几何 → 上台（scene.show）→ 登记 → 套贴图（主/子分段）→ 隐藏 → 聚焦。
   opt = { name, material, subName, subMaterial, mask, hidden:Set, focus:gid, fit } */
export async function assemblePreview(opt = {}) {
  const { name, material = null, subName = null, subMaterial = null,
          mask = false, hidden = null, focus = null, fit = true } = opt;
  if (!name) return null;

  const data = await fetchMeshData(name);
  if (!data) return null;

  const group = buildGeometry(data, false, null, name);
  const mainCount = group.children.length;

  let subData = null;
  if (subName && subName !== name) {
    const sd = await fetchMeshData(subName);
    if (sd) { subData = sd; buildGeometry(sd, true, group, subName); }   // append：子件网格排在后面
  }

  // 先套贴图再上台：否则就会看到“先出现没贴图的模型、再刷出贴图”的闪一帧
  if (material) {
    try { await applyMaterials(group.children.slice(0, mainCount), data, material, { mask }); }
    catch (e) { /* 贴图缺失就保留分组色 */ }
  }
  if (subData && subMaterial) {
    try { await applyMaterials(group.children.slice(mainCount), subData, subMaterial, { mask }); }
    catch (e) { /* 同上 */ }
  }
  if (hidden && hidden.size) {
    for (const m of group.children) if (hidden.has(m.userData.gid)) m.visible = false;
  }

  // 贴图/隐藏都就绪后再上台，旧模型一直留到这一刻
  show('edit', [group]);
  registerGroups(group);
  if (fit) frameEdit(group, data);


  // 贴图已经套到当前 group 上，此时做一次 LRU 淘汰，引用保护能看到本场景的贴图
  S.texCache.trim();
  S.geoCache.trim();
  return { data, subData, group, mainCount };
}



export async function loadMesh() {
  // 假人模式下换部位/换样式，只更新中栏用的网格，绝不重建整个假人
  if (hooks.mannequinActive()) { $('#vmsg').textContent = ''; await ensurePartMeshForEditor(); return; }
  const seq = (S.editSeq = (S.editSeq || 0) + 1);   // 过期请求作废（快速切部位/切样式时）
  const myPart = S.part, myCur = S.cur;
  const v = S.cur?.p?.[S.part];
  if (!v || S.part === 'other') {
    show('edit', []);
    $('#vmsg').textContent = S.caps ? ('BC7:' + (S.caps.bptc ? 'Y' : 'N') + '  BC5:' + (S.caps.rgtc ? 'Y' : 'N')
      + '  BC1:' + (S.caps.s3tc ? 'Y' : 'N') + '  WebGL2:' + (S.caps.webgl2 ? 'Y' : 'N')) : '';
    return;
  }
  const name = S.id2name.get(Number(v[0]) >>> 0);
  S.meshFallback = false;
  S.meshMissing = null;
  if (!name) {                      // 主件没设网格 → 预览清空
    show('edit', []);
    S.mesh = null;
    S.meshMissing = 'none';
    $('#vmsg').textContent = T('viewer.none');
    hooks.renderEditor();
    return;
  }
  $('#vmsg').textContent = T('viewer.loading');

  // 子件网格同时上台（有槽位就有，不再看开关）
  const subName = S.id2name.get(Number(v[2]) >>> 0) || null;
  const subMaterial = subName ? (S.id2name.get(Number(v[3]) >>> 0) || null) : null;

  const res = await assemblePreview({
    name,
    material: S.id2name.get(Number(v[1]) >>> 0) || null,
    subName, subMaterial,
    fit: false,                     // 编辑器用自己的稳健取景
  });
  if (seq !== S.editSeq || S.part !== myPart || S.cur !== myCur) return;   // 期间切走了，丢弃
  if (!res) { show('edit', []); $('#vmsg').textContent = T('err.mesh_not_found', { name }); return; }

  S.mesh = res.data;
  S.meshName = name;
  S.subMesh = res.subData;
  S.subMeshName = subName;
  S.meshMissing = null;
  editGroup = res.group;

  ensureMatCandidates(name);
  frameEdit(res.group, res.data);
  $('#vmsg').textContent = S.meshFallback ? T('viewer.fallback') : '';
  hooks.renderEditor();
}

/* 2%~98% 分位数的包围盒（离群点不参与取景） */
function robustBox(groups) {
  const xs = [], ys = [], zs = [];
  for (const g of groups) {
    for (let i = 0; i < g.v.length; i += 3) {
      xs.push(g.v[i]); ys.push(g.v[i + 1]); zs.push(g.v[i + 2]);
    }
  }
  if (!xs.length) return new THREE.Box3(new THREE.Vector3(-1, -1, -1), new THREE.Vector3(1, 1, 1));
  const q = (arr, p) => {
    arr.sort((a, b) => a - b);
    return arr[Math.min(arr.length - 1, Math.max(0, Math.floor(arr.length * p)))];
  };
  const lo = new THREE.Vector3(q(xs, .02), q(ys, .02), q(zs, .02));
  const hi = new THREE.Vector3(q(xs, .98), q(ys, .98), q(zs, .98));
  if (hi.x <= lo.x) hi.x = lo.x + 1e-3;
  if (hi.y <= lo.y) hi.y = lo.y + 1e-3;
  if (hi.z <= lo.z) hi.z = lo.z + 1e-3;
  return new THREE.Box3(lo, hi);
}



/* ================= 贴图：DDS（BC1/BC5/BC7）直接用 WebGL 压缩格式上传 ================= */

const DXGI = {
  71: ['DXT1', 8], 72: ['DXT1', 8],
  74: ['DXT3', 16], 75: ['DXT3', 16],
  77: ['DXT5', 16], 78: ['DXT5', 16],
  80: ['RGTC1', 8],
  83: ['RGTC2', 16],
  98: ['BPTC', 16], 99: ['BPTC', 16],
};

function parseDDS(buffer) {
  const dv = new DataView(buffer);
  if (dv.getUint32(0, true) !== 0x20534444) throw new Error('not a DDS');
  const height = dv.getUint32(12, true);
  const width = dv.getUint32(16, true);
  const mipCount = Math.max(1, dv.getUint32(28, true));
  const fourCC = String.fromCharCode(dv.getUint8(84), dv.getUint8(85), dv.getUint8(86), dv.getUint8(87));
  let dxgi = 0, offset = 128;
  if (fourCC === 'DX10') { dxgi = dv.getUint32(128, true); offset = 148; }

  const fmt = DXGI[dxgi];
  if (!fmt) throw new Error('unsupported DXGI ' + dxgi);
  const [kind, blockBytes] = fmt;

  const mips = [];
  let w = width, h = height, off = offset;
  for (let i = 0; i < mipCount; i++) {
    const bw = Math.max(1, Math.ceil(w / 4));
    const bh = Math.max(1, Math.ceil(h / 4));
    const size = bw * bh * blockBytes;
    if (off + size > buffer.byteLength) break;
    mips.push({ data: new Uint8Array(buffer, off, size), width: w, height: h });
    off += size;
    w = Math.max(1, w >> 1);
    h = Math.max(1, h >> 1);
  }
  return { width, height, mips, kind };
}

const THREE_FMT = {
  DXT1: () => THREE.RGB_S3TC_DXT1_Format,
  DXT3: () => THREE.RGBA_S3TC_DXT3_Format,
  DXT5: () => THREE.RGBA_S3TC_DXT5_Format,
  RGTC1: () => THREE.RED_RGTC1_Format,
  RGTC2: () => THREE.RED_GREEN_RGTC2_Format,
  BPTC: () => THREE.RGBA_BPTC_Format,
};

export async function loadTex(texPath, isColor) {
  const name = texPath.split('/').pop().replace(/\.tex\..*$/, '').replace(/\.tex$/i, '').toLowerCase();
  const key = name + (isColor ? '|c' : '|n');
  const hit = S.texCache.get(key);
  if (hit) return hit;

  const p = (async () => {
    try {
      const buf = await apiTex(texPath);
      if (!buf) return null;
      const dds = parseDDS(buf);
      const fmt = THREE_FMT[dds.kind]();
      if (fmt == null) return null;
      const tex = new THREE.CompressedTexture(dds.mips, dds.width, dds.height, fmt, THREE.UnsignedByteType);
      tex.minFilter = THREE.LinearMipmapLinearFilter;
      tex.magFilter = THREE.LinearFilter;
      tex.generateMipmaps = false;
      tex.flipY = false;
      tex.anisotropy = 8;      // 游戏 AutomaticWrap 是 Aniso16x；预览给 8 够用（默认 1 会让斜看糊）
      // 网格 UV 经常超出 [0,1]：pants_516_wl_f 两腿占 u 0..1 / 1..2（贴图 512×1024 一列），
      // pants_007_lg_f v 到 -6.7，helm_001_f v -3.3..4.4……默认 ClampToEdge 会把越界部分
      // 拉成贴图边缘一列（袜子看着像被横向拉伸、一整条渐变带）。游戏是重复采样 → Repeat。
      tex.wrapS = THREE.RepeatWrapping;
      tex.wrapT = THREE.RepeatWrapping;
      if (isColor) tex.colorSpace = THREE.SRGBColorSpace;
      tex.needsUpdate = true;
      // 记账用压缩体积（DDS 原始字节），不估算解码后的显存
      tex.userData = tex.userData || {};
      tex.userData.bytes = buf.byteLength;
      tex.userData.cacheKey = key;
      return tex;
    } catch (e) {
      return null;
    }
  })();
  // 装配期间不淘汰：此时新网格可能还没进 root，不能把同批刚加载的贴图误判成无引用
  S.texCache.set(key, p, { pending: true, deferTrim: true });
  p.then(tex => {
    if (!tex) { S.texCache.delete(key); return; }
    const kept = S.texCache.update(key, p, {
      bytes: tex.userData?.bytes || 0,
      resource: tex,
      pending: false,
      deferTrim: true,          // 等贴图挂到材质后再淘汰，避免把刚落地的贴图踢掉
    });
    if (!kept) {
      // 条目在加载期间已被淘汰：拿到的新贴图没人持有，直接释放
      try { tex.dispose(); } catch { /* 忽略 */ }
    }
  }, () => { S.texCache.delete(key); });
  return p;
}

export async function getMdf(mdfName) {
  const hit = S.mdfCache.get(mdfName);
  if (hit) return hit;
  const p = (async () => {
    try {
      const r = await apiMdf(mdfName);
      if (r.error) return null;
      const byName = new Map((r.materials || []).map(m => [m.name, m]));
      return byName;
    } catch { return null; }
  })();
  S.mdfCache.set(mdfName, p, { pending: true });
  p.then(byName => {
    if (!byName) S.mdfCache.delete(mdfName);
    else S.mdfCache.update(mdfName, p, { pending: false });
  }, () => { S.mdfCache.delete(mdfName); });
  return p;
}

/* 材质表/贴图那一刻没就绪时的重试策略只能有一份（就放在这里，调用方不要自己数次数）。
   解析失败 → 让这份材质表的缓存失效（含反查记忆）→ 隔一拍再试一次 → 仍失败就如实返回。 */
function forgetMdf(meshData, names) {
  for (const n of [meshData?.name, ...(names || [])]) {
    if (!n) continue;
    S.mdfCache?.delete?.(n);
    S.mdfByMesh?.delete?.(n);
  }
}

/* 假人 mdf 的 albedo 是 NullWhite 占位，真实肤色贴图在 body_200_* / head_200_*。
   例：body_000_f_mannequin → body_200_f。 */
function skinMdfOf(mdfName) {
  const m = /^(body|head)_000_(f|m)(?:_mannequin)?$/i.exec(mdfName || '');
  return m ? `${m[1]}_200_${m[2].toLowerCase()}` : null;
}

/* 改色材质（Character_Recolor）只有调色掩码、没有底色：底在**同一材质名**的 Detail 表里。
   按服务端候选顺序（样式表配对次数）逐份找，取第一份带 BaseDielectricMap 的——不按文件名猜。 */
async function albedoFromDetailTables(meshName, matName, excludeMdf) {
  const cands = await ensureMatCandidates(meshName, false);
  for (const c of cands) {
    if (!c?.mdf2 || c.mdf2 === excludeMdf) continue;
    const by = await getMdf(c.mdf2);
    const entry = by?.get(matName);
    const t = (entry?.textures || []).find(x => x.type === 'BaseDielectricMap' || x.type === 'AlbedoMap');
    if (t && !isNullTexPath(t.path)) return t;
  }
  return null;
}

/* 缝线覆盖层：Character_Stitch 的材质没有底色槽，只有 `Stitch_NAM`（A 通道 = 缝线，实测非零 12.3%）。
   走服务端 `/api/tex?as=png&channel=a`（DDS 在浏览器里是 CompressedTexture，拿不到像素）→ 一张灰度 PNG
   当 alphaMap，按路径缓存。 */
const StitchAlphaCache = new Map();
function loadStitchAlpha(texPath) {
  if (StitchAlphaCache.has(texPath)) return StitchAlphaCache.get(texPath);
  const url = '/api/tex?name=' + encodeURIComponent(texPath) + '&as=png&channel=a';
  const p = new Promise(resolve => {
    new THREE.TextureLoader().load(url,
      t => { t.colorSpace = THREE.NoColorSpace; t.wrapS = t.wrapT = THREE.RepeatWrapping; t.needsUpdate = true; resolve(t); },
      undefined,
      () => resolve(null));
  });
  StitchAlphaCache.set(texPath, p);
  return p;
}

/* 花纹（Character_Pattern）渔网遮罩：**用游戏真实贴图 + 抓帧实测的 UV 变换**（Nsight 抓帧 event 12597/15952，
   PS 724/722）。
   · 遮罩 = Pattern_NormalRoughnessMaskMap（NRRA 256×512）的 **B 通道**（二值 0 / 224+）→ 服务端 channel=b 摊灰度；
     不是 ALBD 的 alpha（59..190 软覆盖，阈值切必碎——之前回退就是这个原因）。
   · UV：u' = (u·cosθ − v·sinθ)·Tiling.x + Offset.x，v' = (u·sinθ + v·cosθ)·Tiling.y + Offset.y，
     θ = Pattern_Rotation × 2π（0.03 → 10.8°）。three.js 的 texture.repeat/rotation/offset 矩阵与它等价，
     alphaMap 走独立的 alphaMapTransform（three 支持）。
   · 材质：硬镂空（alphaTest .5，不透明、写深度、FrontSide——游戏是 ZPrePass discard 的硬边，不是透明混合）。 */
const PatternMaskCache = new Map();
function loadPatternMask(texPath, pat) {
  const key = texPath + '|' + JSON.stringify(pat || null);
  if (PatternMaskCache.has(key)) return PatternMaskCache.get(key);
  const url = '/api/tex?name=' + encodeURIComponent(texPath) + '&as=png&channel=b';
  const p = new Promise(resolve => {
    new THREE.TextureLoader().load(url, t => {
      const tiling = pat?.tiling || [55, 16, 0, 0];
      t.colorSpace = THREE.NoColorSpace;
      t.wrapS = t.wrapT = THREE.RepeatWrapping;
      t.magFilter = THREE.LinearFilter;
      t.minFilter = THREE.LinearMipmapLinearFilter;
      t.generateMipmaps = true;
      t.anisotropy = 8;
      t.repeat.set(tiling[0], tiling[1]);          // 乘数，不是倒数
      t.offset.set(tiling[2] || 0, tiling[3] || 0);
      t.center.set(0, 0);
      // three 的 uvTransform 矩阵是 (cos u + sin v)，shader 是 (cos u − sin v) → 取负角才一致
      t.rotation = -(pat?.rotation ?? 0.03) * Math.PI * 2;   // 单位是「圈」
      t.needsUpdate = true;
      resolve(t);
    }, undefined, () => resolve(null));
  });
  PatternMaskCache.set(key, p);
  return p;
}

/* ================= 材质注入唯一出口 =================
   屏幕上画网格的两条路都走这里：网格编辑器单件预览（assemblePreview）与假人（island.scheduleTextures）。
   规则只允许存在这一份：
     · 材质表解析 → resolveMdfFor（提示名优先，反查兜底）
     · albedo / normal / MaskMap 套贴图
     · 改色材质 mdf2.BaseColor
     · 假人 body/head 的皮肤贴图（body_200_* / head_200_*）
     · 没有 albedo 的装备件统一金属外观（applyBareMetal）
     · 全局贴图开关 S.texOn
   opts = { alts: string[], mask: boolean }
     alts —— 材质表名的其它候选（批量预览常把网格名当 mdf 传进来）
     mask —— false 表示这次不套 MaskMap（子件预览用） */
async function applyMaterialsOnce(meshes, meshData, mdfName, opts = {}) {
  if (!meshData?.materials || !meshes?.length) return { ok: false, reason: 'noInput' };
  const byName = await resolveMdfFor(meshData, [mdfName, ...(opts.alts || [])]);
  if (!byName) return { ok: false, reason: 'noMdf' };

  const skinBy = skinMdfOf(mdfName) ? await getMdf(skinMdfOf(mdfName)) : null;
  const pending = [];

  for (const mesh of meshes) {
    if (!mesh?.isMesh || !mesh.material) continue;
    const mat = mesh.material;
    const matName = meshData.materials[mesh.userData.matIdx];
    if (matName && !mat.name) mat.name = matName;   // 诊断读数用（materialReport 的 mat 字段）
    const m = byName.get(matName);
    const tag = mesh.userData.tag || null;

    // 材质名查不到（缝线/绳索这类附属件）→ 金属兜底，别留成调色板灰白（白模）
    if (!m) {
      if (tag !== 'body' && tag !== 'head') applyBareMetal(mat);
      continue;
    }

    // 改色材质：贴图一样，颜色来自 mdf2 的 BaseColor 参数（不套就等于所有配色长一模一样）
    if (m.baseColor) {
      mat.color.setRGB(m.baseColor.r, m.baseColor.g, m.baseColor.b);
      mesh.userData.baseColorSet = true;      // 兜底灰别再覆盖它
    }

    const tex = (type) => (m.textures || []).find(t => t.type === type);

    // 缝线：只有 Stitch_NAM（A 通道 = 缝线覆盖），按覆盖层渲，别兜底成金属块
    if (/stitch/i.test(m.mmtr || '')) {
      const nam = tex('Stitch_NAM');
      if (nam && !isNullTexPath(nam.path)) {
        const alpha = await loadStitchAlpha(nam.path);
        if (alpha) {
          mat.alphaMap = alpha;
          mat.transparent = true;
          mat.alphaTest = 0.05;
          mat.depthWrite = false;
          mat.color.setHex(0x2f2a26);      // 线色：布料上的压线
          mat.roughness = .9;
          mat.metalness = 0;
          mat.userData.stitch = true;
          mat.needsUpdate = true;
        }
        continue;
      }
    }

    // albedo 槽跟着色器走（数据里就是这个）：
    //   Character_Detail  → BaseDielectricMap / AlbedoMap（网格自己的表就有底）
    //   Character_Recolor → 表里**没有**底色，只有 ColorMaskDieletricMap_1（实测 R 恒 255、G/B 变化 = 调色掩码，
    //                       当底用会渲成一身纯色）。底色在同一材质名的 Detail 表里，按服务端候选顺序找第一份有底的。
    const recolored = /recolor/i.test(m.mmtr || '');
    // 头发（`Character_Hair.mmtr`）的 `HairMap` **不是底色**：实测整头渲成亮品红（它是调色/图案遮罩，
    // 跟 `Character_Recolor` 的 `ColorMaskDieletricMap_1` 一个性质）。别把它加进 albedo 候选。
    let albd = recolored ? null : tex('BaseDielectricMap') || tex('AlbedoMap');
    if (recolored && !albd && meshData?.name) {
      albd = await albedoFromDetailTables(meshData.name, matName, mdfName);
    }
    // 花纹材质（`Character_Pattern.mmtr`，如 pants_925 的 Cloth_mat）：`BaseDielectricMap` 是 `NullWhite.tex` 占位，
    // 真正的图案在 `Pattern_BaseDielectricMap`（渔网 64x128）；这类材质**不走 albedo map**，下面花纹分支用
    // alphaMap 平滑混合画黑网线（见 loadPatternMask 注释）。游戏里 pants_925 是纯黑渔网丝袜透肉。
    const pattern = tex('Pattern_BaseDielectricMap');
    const hasPattern = !!pattern && !isNullTexPath(pattern.path);
    // Character_Pattern 模板不只渔网：canvas_mat、fakefur_mat 等也是它 + Pattern_BaseDielectricMap。
    // 只有贴图名带 Fishnet 的才走渔网遮罩（否则会把本来不是网的部分也画成网——用户实测反馈）；
    const isFishnet = hasPattern && /fishnet/i.test(String(pattern.path || ''));
    if (isFishnet) albd = null;
    // Character_Pattern 的另一种用法（tops_9004 的 wb_012_0_0_Chainmail_mat 等）：BaseDielectricMap 是**真实底图**
    // （深色布/皮），Pattern_BaseDielectricMap（如 Detail_Chainmail_1_ALBC）只是**叠加层**（RGB=链甲色、A=覆盖度、
    // NRRM.b=抠孔遮罩），还有自己的 Pattern_Tiling_Offset（6,18）。没有真实底图（NullWhite）时才是"花纹即底图"。
    else if (hasPattern && isNullTexPath(albd?.path)) albd = pattern;
    const nrmr = tex('NormalRoughnessMap') || tex('NormalMap_Low');
    const mskm = tex('MaskMap') || tex('OcclusionCavityNormalMaskMap');
    const hasAlbedo = !!albd && !isNullTexPath(albd.path);
    const isPatternOverlay = hasPattern && !isFishnet && albd !== pattern && hasAlbedo;

    // 皮肤：假人 mdf 没 albedo 时，真实贴图在 body_200_* / head_200_*。
    // 不只 head_mat 一路：眼睛在假人表里 BaseMap 是 NullWhite，而 head_200_* 的同名材质有
    // `BaseMap = eye_000_ALB`（嘴唇牙齿同理走 AlbedoMap），按材质名逐条回退才对得上。
    const skinTex = !hasAlbedo && skinBy
      ? ((skinBy.get(matName)?.textures || []).find(t =>
          t.type === 'BaseDielectricMap' || t.type === 'AlbedoMap' || t.type === 'BaseMap'))
      : null;
    const hasSkin = !!skinTex && !isNullTexPath(skinTex.path);

    const setMap = (path, tune) => pending.push(loadTex(path, true).then(t => {
      if (!t || !mesh.material) return;
      if (S.texOn === false) {          // 全局贴图关：贴图收进 hiddenMap，随时能开回来
        mesh.material.userData = mesh.material.userData || {};
        mesh.material.userData.hiddenMap = t;
      } else {
        mesh.material.map = t;
      }
      if (!m.baseColor) mesh.material.color.set(0xffffff);
      if (tune) tune(mesh.material);
      mesh.material.needsUpdate = true;
    }));

    // 睫毛：表里只有 `EyelashMask`（条状掩码）+ NRMR，没有 albedo。
    // 不套掩码就是盖在眼睛上的一块白布（实测男/女都把眼珠糊掉）。
    const lashMask = /eyelash/i.test(matName || '')
      ? (tex('EyelashMask') || (skinBy?.get(matName)?.textures || []).find(t => t.type === 'EyelashMask'))
      : null;

    if (lashMask && !isNullTexPath(lashMask.path) && !hasAlbedo) {
      const t = await loadTex(lashMask.path, false);
      if (t && mesh.material) {
        mat.alphaMap = t;               // MSKM 的条状掩码：alphaMap 读 G 通道
        mat.transparent = true;
        mat.alphaTest = .35;            // 掩码边缘是软的，留一点阈值别糊成雾
        mat.side = THREE.DoubleSide;
        mat.depthWrite = true;
        mat.color.setHex(0x241a16);     // 睫毛颜色：近黑棕
        mat.roughness = .6; mat.metalness = 0;
        mat.emissive.setHex(0x000000); mat.emissiveIntensity = 0;
        mat.userData.lash = true;
        mat.needsUpdate = true;
      }
    } else if (hasSkin) {
      const isEye = /_eye_?mat$/i.test(matName || '');
      setMap(skinTex.path, (mm) => {
        mm.roughness = isEye ? .25 : .55; mm.metalness = 0;
        mm.emissive.setHex(0x000000); mm.emissiveIntensity = 0;
      });
    } else if (hasAlbedo) {
      setMap(albd.path, (mm) => { mm.metalness = 0.0; mm.roughness = 0.85; });
    } else if (tag === 'hair') {
      mat.color.set(0x4a3a30);          // 发色由捏脸决定，这里给自然深棕
      mat.roughness = .78; mat.metalness = 0;
      mat.needsUpdate = true;
    } else if (tag === 'body' || tag === 'head') {
      // 皮肤没有 albedo（由捏脸系统给）：浅肤色 + 一点血色自发光
      mat.color.set(0xfff6f1);
      mat.roughness = .5; mat.metalness = 0;
      mat.emissive.setHex(0x8f6a66);
      mat.emissiveIntensity = 1.0;
      mat.needsUpdate = true;
    }

    // 花纹材质（渔网）：**硬镂空**（game: ZPrePass discard，Blend 关/Depth Equal 不写 → 硬边、不是混合）。
    // 遮罩 = Pattern_NormalRoughnessMaskMap 的 B 通道（NRRA.b；ALBD.a 是软覆盖，阈值切会碎——别再试），
    // UV 变换用 mdf 的 Pattern_Tiling_Offset（乘数）/Pattern_Rotation（圈×2π）——语义由 Nsight 抓帧钉死。
    if (isFishnet) {
      mat.color.setHex(0x17110d);       // 网线颜色：近黑（游戏里是黑渔网）
      mat.metalness = 0;
      mat.roughness = 0.9;
      mat.transparent = false;          // 硬镂空（alphaTest 丢弃、写深度）
      mat.depthWrite = true;
      mat.side = THREE.FrontSide;       // 抓帧 Raster: Cull Back
      mat.alphaTest = 0.5;              // NRRA.b 二值 0/224+ 的等效阈值（游戏 term≥0.5 保留）
      mat.userData.pattern = true;
      mat.needsUpdate = true;
      const nrra = tex('Pattern_NormalRoughnessMaskMap');
      if (nrra && !isNullTexPath(nrra.path)) {
        pending.push(loadPatternMask(nrra.path, m.pattern).then(mask => {
          if (!mask || !mesh.material) return;
          mesh.material.alphaMap = mask;
          mesh.material.needsUpdate = true;
        }));
      }
    }

    // 花纹叠加层（非渔网，如链甲）：底图照常（BaseDielectricMap + MaskMap），花纹 ALBC + NRRM 走 shader 叠加：
    // diffuse = mix(底图, ALBC.rgb*BaseColor, ALBC.a)，NRRM.b < 0.5 时 discard（等效 ZPrePass 的 alpha test），
    // 纹样 UV 用 mdf 的 Pattern_Tiling_Offset / Pattern_Rotation（同渔网公式）。
    if (isPatternOverlay) {
      const patMask = tex('Pattern_NormalRoughnessMaskMap');
      const atoc = tex('AlphaTranslucentOcclusionCavityMap');
      if (patMask && !isNullTexPath(patMask.path)) {
        pending.push((async () => {
          const [albcT, maskT, atocT] = await Promise.all([
            loadTex(pattern.path, true), loadTex(patMask.path, false),
            atoc && !isNullTexPath(atoc.path) ? loadTex(atoc.path, false) : Promise.resolve(null),
          ]);
          if (!albcT || !maskT || !mesh.material) return;
          applyPatternOverlay(mesh.material, albcT, maskT, m.pattern, atocT);
        })());
      }
    }

    // Character_Pattern 的「花纹即底图」用法（BaseDielectricMap=NullWhite，如 hl_412/416_Chain、bd_007_Chainmail、
    // bd_808_LeatherChain、wb_528_KnittedLeather、wb_905_ScaleMail）：albedo 直接取花纹贴图（按 Pattern_Tiling/Rotation 取样），
    // 照样套 724 alpha test + NRRM 八面体法线 + 722 粗糙度/金属度公式；不是渔网的不能用渔网那套「纯黑常量网线」。
    if (hasPattern && !isFishnet && albd === pattern) {
      const patMask = tex('Pattern_NormalRoughnessMaskMap');
      const atoc = tex('AlphaTranslucentOcclusionCavityMap');
      if (patMask && !isNullTexPath(patMask.path)) {
        pending.push((async () => {
          const [albcT, maskT, atocT] = await Promise.all([
            loadTex(pattern.path, true), loadTex(patMask.path, false),
            atoc && !isNullTexPath(atoc.path) ? loadTex(atoc.path, false) : Promise.resolve(null),
          ]);
          if (!albcT || !maskT || !mesh.material) return;
          applyPatternOverlay(mesh.material, albcT, maskT, m.pattern, atocT, true);
        })());
      }
    }

    if (nrmr && !isNullTexPath(nrmr.path)) pending.push(loadTex(nrmr.path, false).then(t => {
      if (!t || !mesh.material) return;
      mesh.material.normalMap = t;
      // RE Engine 的 NRMR：RG=法线XY，B 是法线 Z 不是粗糙度，A 才是粗糙度（PS 722）；
      // three 的 roughnessMap 读 G 跟这个布局对不上 —— 粗糙度走 installSurfacePatch 里的 NRMR.a，
      // 这里只当法线用。
      mesh.material.normalScale = new THREE.Vector2(1, 1);
      mesh.material.needsUpdate = true;
    }));

    // 没有 albedo 的装备件：统一金属外观，反射环境蓝紫渐变（以前停在白模）
    if (!hasAlbedo && !hasSkin && tag && tag !== 'body' && tag !== 'head' && tag !== 'hair' &&
        !mesh.userData.baseColorSet) {
      applyBareMetal(mat);
    }
    // MaskMap 只调制真正有 albedo 的件：没 albedo 的走金属外观，再套一次会被顶成粗糙金属
    if (opts.mask !== false && hasAlbedo && !hasSkin && mskm && !isNullTexPath(mskm.path)) {
      pending.push((async () => {
        const mt = await loadTex(mskm.path, false);
        const rt = nrmr ? await loadTex(nrmr.path, false) : null;
        const atoc = tex('AlphaTranslucentOcclusionCavityMap');
        const at = atoc && !isNullTexPath(atoc.path) ? await loadTex(atoc.path, false) : null;
        // Character_Detail 的 DetailMap（PS 571：细节切线法线 r/g、细节粗糙度 a、颜色/金属权重 b）
        const detEntry = m.detail ? tex('DetailMap') : null;
        const dt = detEntry && !isNullTexPath(detEntry.path) ? await loadTex(detEntry.path, false) : null;
        if (!mt || !mesh.material) return;
        const hasUv1 = !!(mesh.geometry && mesh.geometry.attributes && mesh.geometry.attributes.uv1);
        // 采样 UV 开关在 mdf 参数里（Occlusion/Cavity/MaskMap_UseSecondaryUV）：与游戏 lerp(uv0, uv1, 开关) 一致
        const sw = m.uvSwitches || {};
        applyMaskMap(mesh.material, mt, rt, at, {
          occlUv1: (sw.occlUseSecondaryUV || 0) > 0.5 && hasUv1,
          cavUv1: (sw.cavityUseSecondaryUV || 0) > 0.5 && hasUv1,
          maskUv1: (sw.maskUseSecondaryUV || 0) > 0.5 && hasUv1,
          specRefl: m.specularReflectance === undefined || m.specularReflectance === null ? 1 : m.specularReflectance,
        });
        if (dt) applyDetail(mesh.material, dt, m.detail, hasUv1);
      })());
    }
  }

  await Promise.all(pending);

  // 兜底：贴图最终没落到任何通道的装备件（mdf 缺项 / 加载失败）统一金属外观，不留调色板色块
  for (const mesh of meshes) {
    const mat = mesh?.material;
    if (!mesh?.isMesh || !mat || mat.map) continue;
    const tag = mesh.userData.tag || null;
    if (tag === 'body' || tag === 'head' || tag === 'hair') continue;
    if (mesh.userData.baseColorSet || mesh.userData.bareMetal) continue;
    if (mat.userData?.stitch) continue;     // 缝线是按 A 通道透明的覆盖层，不是缺贴图
    if (mat.userData?.lash) continue;       // 睫毛同理：掩码当 alpha，本来就没有 albedo
    if (mat.userData?.pattern) continue;    // 花纹（渔网）：pattern 贴图只进 alphaMap，没有 albedo map 是正常的
    applyBareMetal(mat);
  }
  return { ok: true };
}

/// 材质注入唯一入口：一次实现 + 唯一的就绪重试。调用方只管传参，不用自己记「试了几次」。
export async function applyMaterials(meshes, meshData, mdfName, opts = {}) {
  S.texCalls = (S.texCalls || 0) + 1;
  const first = await applyMaterialsOnce(meshes, meshData, mdfName, opts);
  if (first.ok || opts.retry === false) return first;

  S.texUnresolved = (S.texUnresolved || 0) + 1;
  forgetMdf(meshData, [mdfName, ...(opts.alts || [])]);
  S.texRetries = (S.texRetries || 0) + 1;
  await new Promise(r => setTimeout(r, 120));       // 让服务端索引/缓存有一次喘息
  const second = await applyMaterialsOnce(meshes, meshData, mdfName, opts);
  if (second.ok) S.texRetryOk = (S.texRetryOk || 0) + 1;
  return second;
}

/* 无贴图件（缝线、绳索、扣件这类）：做成高反射金属，反射环境里的蓝紫渐变。
   以前这类件要么停在调色板灰白（白模），要么整体发黑，都没有渐变色。 */
export function applyBareMetal(mat) {
  if (!mat) return;
  // 中性钢灰基色；反射交给金属专用蓝紫环境（S.metalEnv），只有这些件会被染色
  mat.color.set(0xc9ced6);
  mat.metalness = 1.0;
  mat.roughness = .24;
  if (S.metalEnv) mat.envMap = S.metalEnv;
  mat.envMapIntensity = 1.2;
  if (mat.userData) mat.userData.bareMetal = true;
  mat.needsUpdate = true;
}

/* ================= MaskMap -> 金属度/粗糙度 =================
   DD2 的 MSKM 四通道含义没有官方文档，这里按 RE Engine 常见布局：
     R = 金属度(metal)   G = 粗糙度(rough)   B = 细节/其它   A = AO
   three 的 metalnessMap 读 B、roughnessMap 读 G，跟这个布局对不上，
   所以用 onBeforeCompile 自己采样，通道可以在下面换。 */
// GLSL 需要真实换行，这里用 join 拼，避免转义踩坑
const NL = String.fromCharCode(10);

/* ================= DD2 材质 shader 补丁（唯一一份） =================
   applyMaskMap / applyPatternOverlay 只是往 material.userData.__dd2Surface 填配置，真正的片段着色器改写只有这一份
   （编译时读配置 → 注册顺序无关；customProgramCacheKey 按启用的特性拼 key，防止 program 复用丢补丁）。
   公式来自 Nsight 抓帧（PS 722 GBuffer / PS 724 ZPrePass，Character_Pattern 置换 1650293e828edad3）：
   · 反照率：底图 ALBD×BaseColor；花纹层 mix(底图, ALBC.rgb×BaseColor, ALBC.a)（近似）
   · 法线：底图 NRMR.rgb（three normalMap 即 2c−1）；花纹 NRRM.g/.a 八面体解码→转花纹角→与底图切线法线相加 normalize→Base_NormalBlend 混
   · Alpha test（PS 724）：s=ATOC.r（Ignore_AlphaMap=1 取 1）、w=(NRRM.b−0.5)·UseAlphaTest、
     term=clamp(2s−1)(0.5−w)+clamp(2s)(w+0.5)、cov=((AlphaTestRef·D−AlphaTestRef)+term)/max(|D|,1e-5)，cov<0.5 丢（游戏再与蓝噪比）
   · 粗糙度（PS 722 %1428/%1518）：q=NRRM.r、t=sat(NRMR.a)（NRMR.a 才是粗糙度，b 是法线 Z）、
     term=clamp(2t−1)(1−q)+clamp(2t)q → mix(q, term, Base_RoughnessBlend) × Roughness 参数
   · 金属度（PS 722 %1388–%1424）：UseALBC ? Pattern_Metallic : Pattern_Metallic×(1−ALBC.a)，× Metallic 参数
   · 无花纹的普通件：粗糙度 = NRMR.a；金属度仍走 MSKM.r（通道映射未验证，暂照旧） */
function surfaceCfg(mat) {
  mat.userData = mat.userData || {};
  return mat.userData.__dd2Surface || (mat.userData.__dd2Surface = {});
}

function installSurfacePatch(mat) {
  mat.customProgramCacheKey = () => {
    const c = surfaceCfg(mat);
    return 'dd2:' + (c.maskTex ? 'M' : '') + (c.roTex ? 'R' : '') + (c.patMask ? 'P' : '')
      + (c.atocTex ? 'A' : '') + (c.patCfg && c.patCfg.useAlphaTest ? 'T' : '') + (c.detailTex ? 'D' : '') + (c.detailTex && c.detUseUv1 ? '1' : '') + (c.patMask && c.patBase ? 'B' : '')
      + (c.atocUv1 ? 'o' : '') + (c.cavUv1 ? 'c' : '') + (c.maskUv1 ? 'm' : '');
  };
  mat.onBeforeCompile = (shader) => {
    const c = surfaceCfg(mat);
    const decl = ['#include <common>'];
    if (c.maskTex) decl.push('uniform sampler2D maskMap;', 'varying vec2 vDd2MaskUv;');
    if (c.roTex) decl.push('uniform sampler2D roMap;');
    if (c.atocTex) decl.push('uniform sampler2D dd2Atoc;', 'uniform float dd2SpecRefl;', 'varying vec2 vDd2AOuv;', 'varying vec2 vDd2CavUv;');
    if (c.detailTex) decl.push('uniform sampler2D dd2DetTex;', 'uniform vec4 dd2DetP;', 'uniform vec4 dd2DetP2;', 'varying vec2 vDd2DetUv;');
    if (c.patMask) {
      decl.push('uniform sampler2D dd2PatAlbc;', 'uniform sampler2D dd2PatMask;', 'uniform mat3 dd2PatXf;',
        'uniform vec4 dd2PatP1;', 'uniform vec3 dd2PatP2;', 'uniform vec4 dd2PatP3;', 'uniform vec2 dd2PatP4;');
    }
    shader.uniforms.maskMap = { value: c.maskTex || null };
    shader.uniforms.roMap = { value: c.roTex || null };
    if (c.atocTex) {
      shader.uniforms.dd2Atoc = { value: c.atocTex };
      shader.uniforms.dd2SpecRefl = { value: c.specRefl === undefined ? 1 : c.specRefl };
    }
    const vsDecl = [];
    const vsBegin = [];
    // ATOC 的采样 UV：按 mdf 的 Occlusion/CavityMap_UseSecondaryUV 在 uv0/uv1 之间插值
    // （2026-12-22 抓帧 PS_GBuffer 反汇编实证：ATOC 采两次，B 通道按 slot 56c0 lerp、G 通道按 slot 56c1 lerp）
    if (c.atocTex) {
      shader.uniforms.dd2AOuv1 = { value: c.atocUv1 ? 1 : 0 };
      shader.uniforms.dd2CavUv1 = { value: c.cavUv1 ? 1 : 0 };
      vsDecl.push('uniform float dd2AOuv1;', 'uniform float dd2CavUv1;', 'varying vec2 vDd2AOuv;', 'varying vec2 vDd2CavUv;');
      vsBegin.push('#ifdef USE_UV1',
        'vDd2AOuv = mix( uv, uv1, step( 0.5, dd2AOuv1 ) );',
        'vDd2CavUv = mix( uv, uv1, step( 0.5, dd2CavUv1 ) );',
        '#else',
        'vDd2AOuv = uv;',
        'vDd2CavUv = uv;',
        '#endif');
    }
    // MSKM（掩码）的采样 UV：按 MaskMap_UseSecondaryUV 在 uv0/uv1 间插值
    if (c.maskTex) {
      shader.uniforms.dd2MaskUv1 = { value: c.maskUv1 ? 1 : 0 };
      vsDecl.push('uniform float dd2MaskUv1;', 'varying vec2 vDd2MaskUv;');
      vsBegin.push('#ifdef USE_UV1',
        'vDd2MaskUv = mix( uv, uv1, step( 0.5, dd2MaskUv1 ) );',
        '#else',
        'vDd2MaskUv = uv;',
        '#endif');
    }
    if (c.detailTex) {
      shader.uniforms.dd2DetTex = { value: c.detailTex };
      shader.uniforms.dd2DetXf = { value: c.detXf };
      shader.uniforms.dd2DetUseUv1 = { value: c.detUseUv1 || 0 };
      shader.uniforms.dd2DetP = { value: c.detP };    // x=Detail_NormalBlend y=Detail_RoughnessBlend z=cosθ w=sinθ
      shader.uniforms.dd2DetP2 = { value: c.detP2 };  // x=DetailColorIntensity y=DetailColorMode z=DetailColorInvert w=Detail_Cavity
      // 注意：three 在 define USE_UV1 时自己会声明 attribute vec2 uv1（重复声明会 'uv1' : redefinition 编译失败）
      vsDecl.push('uniform mat3 dd2DetXf;', 'uniform float dd2DetUseUv1;', 'varying vec2 vDd2DetUv;');
      vsBegin.push('#ifdef USE_UV1',
        'vDd2DetUv = ( dd2DetXf * vec3( mix( uv, uv1, step( 0.5, dd2DetUseUv1 ) ), 1.0 ) ).xy;',
        '#else',
        'vDd2DetUv = ( dd2DetXf * vec3( uv, 1.0 ) ).xy;',
        '#endif');
    }
    if (vsDecl.length) {
      shader.vertexShader = shader.vertexShader
        .replace('#include <common>', ['#include <common>', ...vsDecl].join(NL))
        .replace('#include <begin_vertex>', ['#include <begin_vertex>', ...vsBegin].join(NL));
    }
    if (c.patMask) {
      shader.uniforms.dd2PatAlbc = { value: c.patAlbc };
      shader.uniforms.dd2PatMask = { value: c.patMask };
      shader.uniforms.dd2PatXf = { value: c.patXf };
      shader.uniforms.dd2PatP1 = { value: c.patP1 };   // UseAlphaTest, AlphaTestRef, DissolveRate, Ignore_AlphaMap
      shader.uniforms.dd2PatP2 = { value: c.patP2 };   // Base_NormalBlend, cosθ, sinθ
      shader.uniforms.dd2PatP3 = { value: c.patP3 };   // Base_RoughnessBlend, RoughnessParam, UseALBC, Pattern_Metallic
      shader.uniforms.dd2PatP4 = { value: c.patP4 };   // MetallicParam, 保留
    }
    let fs = shader.fragmentShader.replace('#include <common>', decl.join(NL));

    // DetailMap（PS 571）：r/g = 细节切线法线（2c−0.996），按 DetailMap_Rotation 旋转后加到基法线上归一，
    // 再按 Detail_NormalBlend 往基法线回混（%1382→%1399）
    if (c.detailTex) {
      // 细节反照率（PS 571 %1403–%1437）：w=(1−2b)·DetailColorInvert + b；
      // F = w + DetailColorMode·((1−w) + (1/max(albedo)−1)·w)；albedo' = albedo + (albedo·F − albedo)·DetailColorIntensity
      fs = fs.replace('#include <map_fragment>', ['#include <map_fragment>', '{',
        '  vec4 dd2DA = texture2D( dd2DetTex, vDd2DetUv );',
        '  float dd2MaxA = min( max( max( diffuseColor.r, diffuseColor.g ), diffuseColor.b ), 1.0 );',
        '  float dd2W = ( 1.0 - 2.0 * dd2DA.b ) * dd2DetP2.z + dd2DA.b;',
        '  float dd2Inv = dd2MaxA > 0.0 ? ( 1.0 / dd2MaxA - 1.0 ) : 0.0;',
        '  float dd2F = dd2W + dd2DetP2.y * ( ( 1.0 - dd2W ) + dd2Inv * dd2W );',
        '  diffuseColor.rgb = clamp( diffuseColor.rgb + ( diffuseColor.rgb * dd2F - diffuseColor.rgb ) * clamp( dd2DetP2.x, 0.0, 1.0 ), 0.0, 1.0 );',
        '}'].join(NL));
      fs = fs.replace('#include <normal_fragment_maps>', ['#include <normal_fragment_maps>',
        '#if defined( USE_NORMALMAP_TANGENTSPACE )', '{',
        '  vec4 dd2DT = texture2D( dd2DetTex, vDd2DetUv );',
        '  vec2 dd2DN = vec2( dd2DT.r * 2.0 - 0.996, dd2DT.g * 2.0 - 0.996 );',
        '  vec2 dd2DNr = vec2( dd2DN.x * dd2DetP.z - dd2DN.y * dd2DetP.w, dd2DN.x * dd2DetP.w + dd2DN.y * dd2DetP.z );',
        '  vec3 dd2BaseT = transpose( tbn ) * normal;',
        '  vec3 dd2CombT = normalize( dd2BaseT + vec3( dd2DNr, 0.0 ) );',
        '  normal = normalize( tbn * mix( dd2BaseT, dd2CombT, clamp( dd2DetP.x, 0.0, 1.0 ) ) );',
        '}', '#endif'].join(NL));
    }

    if (c.patMask) {
      fs = fs.replace('#include <map_fragment>', ['#include <map_fragment>', '{',
        '  vec2 dd2PatUv = ( dd2PatXf * vec3( vUv, 1.0 ) ).xy;',
        '  vec4 dd2PatC = texture2D( dd2PatAlbc, dd2PatUv );',
        '  vec4 dd2PatM = texture2D( dd2PatMask, dd2PatUv );',
        c.patBase ? '  diffuseColor.rgb = dd2PatC.rgb * diffuse;' : '  diffuseColor.rgb = mix( diffuseColor.rgb, dd2PatC.rgb * diffuse, clamp( dd2PatC.a, 0.0, 1.0 ) );',
        '  float dd2S = ' + (c.atocTex ? 'mix( texture2D( dd2Atoc, vUv ).r, 1.0, clamp( dd2PatP1.w, 0.0, 1.0 ) )' : '1.0') + ';',
        '  float dd2W = ( dd2PatM.b - 0.5 ) * dd2PatP1.x;',
        '  float dd2Term = clamp( 2.0 * dd2S - 1.0, 0.0, 1.0 ) * ( 0.5 - dd2W ) + clamp( 2.0 * dd2S, 0.0, 1.0 ) * ( dd2W + 0.5 );',
        '  float dd2D = dd2PatP1.z;',
        '  float dd2Cov = clamp( ( ( dd2PatP1.y * dd2D - dd2PatP1.y ) + dd2Term ) / max( abs( dd2D ), 1e-5 ), 0.0, 1.0 );',
        '  if ( dd2PatP1.x > 0.5 && dd2Cov < 0.5 ) discard;',
        '}'].join(NL));

      fs = fs.replace('#include <normal_fragment_maps>', ['#include <normal_fragment_maps>',
        '#if defined( USE_NORMALMAP_TANGENTSPACE )', '{',
        '  vec2 dd2PatUvN = ( dd2PatXf * vec3( vUv, 1.0 ) ).xy;',
        '  vec4 dd2PatNT = texture2D( dd2PatMask, dd2PatUvN );',
        '  vec2 dd2Ga = vec2( dd2PatNT.g * 2.0 - 1.0, dd2PatNT.a * 2.0 - 1.0 );',
        '  vec2 dd2Osq = vec2( sign( dd2Ga.x ) * dd2Ga.x * dd2Ga.x, sign( dd2Ga.y ) * dd2Ga.y * dd2Ga.y );',
        '  vec2 dd2Oct = vec2( ( dd2Osq.x + dd2Osq.y ) * 0.5, ( dd2Osq.x - dd2Osq.y ) * 0.5 );',
        '  vec3 dd2PatN = normalize( vec3( dd2Oct, 1.0 - abs( dd2Oct.x ) - abs( dd2Oct.y ) ) );',
        '  vec3 dd2PatR = vec3( dd2PatN.x * dd2PatP2.y - dd2PatN.y * dd2PatP2.z, dd2PatN.x * dd2PatP2.z + dd2PatN.y * dd2PatP2.y, dd2PatN.z );',
        '  vec3 dd2BaseN = transpose( tbn ) * normal;',
        '  vec3 dd2Comb = normalize( dd2BaseN + dd2PatR );',
        '  vec3 dd2Fin = normalize( mix( dd2PatR, dd2Comb, clamp( dd2PatP2.x, 0.0, 1.0 ) ) );',
        '  normal = normalize( tbn * dd2Fin );',
        '}', '#endif'].join(NL));
    }

    const rough = ['float roughnessFactor = roughness;'];
    if (c.maskTex) rough.push('vec4 maskTexel = texture2D( maskMap, vDd2MaskUv );');
    if (c.detailTex && c.roTex && !c.patMask) {
      // 571：q = DetailMap.a（0.5 中心，0..1），t=sat(NRMR.a)，rough = mix(q, term(t,q), Detail_RoughnessBlend) × Roughness
      rough.push(
        'vec4 dd2DR = texture2D( dd2DetTex, vDd2DetUv );',
        'float dd2Q = clamp( dd2DR.a, 0.0, 1.0 );',
        'float dd2T = clamp( texture2D( roMap, vUv ).a, 0.0, 1.0 );',
        'float dd2R = clamp( 2.0 * dd2T - 1.0, 0.0, 1.0 ) * ( 1.0 - dd2Q ) + clamp( 2.0 * dd2T, 0.0, 1.0 ) * dd2Q;',
        'roughnessFactor *= mix( dd2Q, dd2R, clamp( dd2DetP.y, 0.0, 1.0 ) );');
    } else if (c.roTex && c.patMask) {
      rough.push(
        'vec4 dd2RoT = texture2D( roMap, vUv );',
        'float dd2Q = texture2D( dd2PatMask, ( dd2PatXf * vec3( vUv, 1.0 ) ).xy ).r;',
        'float dd2T = clamp( dd2RoT.a, 0.0, 1.0 );',
        'float dd2R = clamp( 2.0 * dd2T - 1.0, 0.0, 1.0 ) * ( 1.0 - dd2Q ) + clamp( 2.0 * dd2T, 0.0, 1.0 ) * dd2Q;',
        'roughnessFactor *= mix( dd2Q, dd2R, clamp( dd2PatP3.x, 0.0, 1.0 ) ) * dd2PatP3.y;');
    } else if (c.roTex) {
      rough.push('roughnessFactor *= texture2D( roMap, vUv ).a;');
    }
    fs = fs.replace('#include <roughnessmap_fragment>', rough.join(NL));

    const metal = ['float metalnessFactor = metalness;'];
    if (c.patMask) {
      metal.push(
        'vec4 dd2MA = texture2D( dd2PatAlbc, ( dd2PatXf * vec3( vUv, 1.0 ) ).xy );',
        'float dd2PM = dd2PatP3.w * mix( 1.0 - dd2MA.a, 1.0, step( 0.5, dd2PatP3.z ) );',
        'metalnessFactor *= clamp( dd2PM * dd2PatP4.x, 0.0, 1.0 );');
    } else if (c.maskTex) {
      // Character_Detail（PS 571，如 lg_805 Leather）×：金属度 = (1 − 底图 ALBD 的 alpha) × Metallic 参数（%1206 = (1−%1189)×%740），
      // 不是 MSKM.r（那是乘 Dirt_Enable 的脏污通道）。没有底图时退回旧 MSKM.r。
      metal.push('#ifdef USE_MAP',
        '  metalnessFactor = metalness * ( 1.0 - texture2D( map, vUv ).a );',
        '#else',
        '  metalnessFactor *= maskTexel.r;',
        '#endif');
    }
    fs = fs.replace('#include <metalnessmap_fragment>', metal.join(NL));
    // AO/遮蔽：ATOC.b → GBuffer Color3.z（PS 722/571 抓帧）；采样 UV 按 OcclusionMap_UseSecondaryUV 在 uv0/uv1 间 lerp
    // （2026-12-22 PS_GBuffer 反汇编：ATOC 采两次，B 通道按 slot 56c0 插值）。乘到间接光上是近似做法。
    if (c.atocTex) {
      fs = fs.replace('#include <aomap_fragment>', ['#include <aomap_fragment>',
        '{',
        '  float dd2AO = texture2D( dd2Atoc, vDd2AOuv ).b;',
        '  reflectedLight.indirectDiffuse *= dd2AO;',
        '  reflectedLight.indirectSpecular *= dd2AO;',
        '}'].join(NL));
    }
    // ATOC.g = specular reflectance 通道（× SpecularReflectance 参数 slot58c0），按 CavityMap_UseSecondaryUV（56c1）做 uv0/uv1 插值，
    // 进介电 F0（MeshStandardMaterial 里 specularColor = mix(vec3(0.04), albedo, metalness)）
    if (c.atocTex) {
      fs = fs.replace('#include <lights_physical_fragment>', ['#include <lights_physical_fragment>', '{',
        '  float dd2Cav = clamp( texture2D( dd2Atoc, vDd2CavUv ).g, 0.0, 1.0 ) * clamp( dd2SpecRefl, 0.0, 1.0 );',
        '#ifndef USE_SPECULAR',
        '  material.specularColor = mix( vec3( 0.04 ) * dd2Cav, diffuseColor.rgb, metalnessFactor );',
        '#endif',
        '}'].join(NL));
    }
    shader.fragmentShader = fs;
  };
  mat.needsUpdate = true;
}

/* Character_Detail 的 DetailMap（PS 571）：
   uv = R(DetailMap_Rotation·2π)·uv(uv0/uv1 按 DetailMap_UseSecondaryUV) × (DetailMap_Tiling_Offset.xy × BaseDetail_TilingScale) + offset.zw
   通道：r,g = 细节切线法线；a = 细节粗糙度 q；b = 细节颜色/金属权重（1 中心，暂未接颜色/金属混合） */
export function applyDetail(material, detTex, det, hasUv1) {
  material.userData = material.userData || {};
  material.userData.__dd2DetTex = detTex || null;
  const useUv1 = (det?.useSecondaryUV || 0) > 0.5 && !!hasUv1;
  material.defines = Object.assign({}, material.defines, { USE_UV: '' });
  if (useUv1) material.defines.USE_UV1 = '';   // 让 three 声明 attribute vec2 uv1（别自己声明，会重定义）
  const t = (Array.isArray(det?.tiling) && det.tiling.length >= 2) ? det.tiling : [1, 1, 0, 0];
  const scale = det?.baseScale === undefined ? 1 : +det.baseScale;
  const rot = (det?.rotation || 0) * Math.PI * 2;
  const xf = new THREE.Matrix3();
  xf.setUvTransform(t[2] || 0, t[3] || 0, (t[0] || 0) * scale, (t[1] || 0) * scale, -rot, 0, 0);
  const cfg = surfaceCfg(material);
  cfg.detailTex = detTex || null;
  cfg.detXf = xf;
  cfg.detUseUv1 = useUv1 ? 1 : 0;
  cfg.detP = new THREE.Vector4(det?.normalBlend ?? 1, det?.roughnessBlend ?? 1, Math.cos(rot), Math.sin(rot));
  cfg.detP2 = new THREE.Vector4(det?.colorIntensity ?? 0, det?.colorMode ?? 0, det?.colorInvert ?? 0, det?.cavity ?? 0);
  installSurfacePatch(material);
}

export function applyMaskMap(material, maskTex, roTex, atocTex, uvSw = {}) {
  // MaskMap/法线粗糙图只在 shader uniform 里使用，记到 userData 供缓存引用保护收集
  material.userData = material.userData || {};
  material.userData.__dd2MaskTex = maskTex || null;
  material.userData.__dd2RoTex = roTex || null;
  material.metalness = 1.0;   // 普通件由 MSKM.r 调制（花纹件由 applyPatternOverlay 的公式覆盖）
  material.roughness = 1.0;   // 由 NRMR.a（原误用 .b）调制
  const defs = { USE_UV: '' };
  // 任何一张图走 uv1（Occlusion/Cavity/MaskMap_UseSecondaryUV）都要在顶点着色器里读 uv1
  if (uvSw.occlUv1 || uvSw.cavUv1 || uvSw.maskUv1) defs.USE_UV1 = '';
  material.defines = Object.assign({}, material.defines, defs);
  const cfg = surfaceCfg(material);
  cfg.maskTex = maskTex || null;
  cfg.roTex = roTex || null;
  cfg.atocTex = atocTex || null;
  cfg.atocUv1 = uvSw.occlUv1 ? 1 : 0;
  cfg.cavUv1 = uvSw.cavUv1 ? 1 : 0;
  cfg.maskUv1 = uvSw.maskUv1 ? 1 : 0;
  cfg.specRefl = uvSw.specRefl === undefined ? 1 : uvSw.specRefl;
  installSurfacePatch(material);
}

export function applyPatternOverlay(material, albcTex, maskTex, pat, atocTex, albcIsBase) {
  material.userData = material.userData || {};
  material.userData.__dd2PatAlbc = albcTex || null;
  material.userData.__dd2PatMask = maskTex || null;
  material.userData.__dd2Atoc = atocTex || null;
  material.defines = Object.assign({}, material.defines, { USE_UV: '' });
  material.metalness = 1.0;   // 实际值由 shader 里的 Pattern 公式算出（PS 722），这里只作为乘法基数
  material.roughness = 1.0;
  const t = (Array.isArray(pat?.tiling) && pat.tiling.length >= 2) ? pat.tiling : [1, 1, 0, 0];
  const rot = (pat?.rotation || 0) * Math.PI * 2;
  const xf = new THREE.Matrix3();
  // shader: u'=(u cosθ − v sinθ)·tx + offU, v'=(u sinθ + v cosθ)·ty + offV; three 的矩阵 sin 项符号相反 → 负角
  xf.setUvTransform(t[2] || 0, t[3] || 0, t[0], t[1], -rot, 0, 0);
  const cfg = surfaceCfg(material);
  cfg.patAlbc = albcTex || null;
  cfg.patMask = maskTex || null;
  cfg.patBase = albcIsBase ? 1 : 0;   // 1 = 底图是 NullWhite，花纹贴图本身就是底图（不再和底图 mix）
  cfg.atocTex = atocTex || null;
  cfg.patXf = xf;
  cfg.patCfg = { useAlphaTest: pat?.useAlphaTest === undefined ? 1 : +pat.useAlphaTest };
  cfg.patP1 = new THREE.Vector4(cfg.patCfg.useAlphaTest, pat?.alphaTestRef === undefined ? 0.5 : +pat.alphaTestRef,
    +pat?.dissolveRate || 0, +pat?.ignoreAlphaMap || 0);
  cfg.patP2 = new THREE.Vector3(pat?.normalBlend === undefined ? 1 : +pat.normalBlend, Math.cos(rot), Math.sin(rot));
  cfg.patP3 = new THREE.Vector4(+pat?.baseRoughnessBlend || 0, pat?.roughnessParam === undefined ? 1 : +pat.roughnessParam,
    +pat?.useALBC || 0, pat?.patternMetallic === undefined ? 1 : +pat.patternMetallic);
  cfg.patP4 = new THREE.Vector2(pat?.metallicParam === undefined ? 1 : +pat.metallicParam, 0);
  installSurfacePatch(material);
}



/* 假人那边也用这个缓存拉网格几何 */
export async function fetchMeshData(name) {
  const hit = S.geoCache.get(name);
  if (hit) return hit;
  const p = apiMesh(name).then(d => d || { error: 'generic' });
  // 同上：等 show()/assemblePreview 把网格放进 root 后再统一按引用关系淘汰
  S.geoCache.set(name, p, { pending: true, deferTrim: true });
  const d = await p;
  if (!d || d.error) { S.geoCache.delete(name); return null; }
  S.geoCache.update(name, p, { pending: false, deferTrim: true });
  return d;
}

/* 幽灵件（关假人 + 样式编辑里的非当前部位）：单色平涂剪影 —— 共享材质、不贴图、不透明混合。
   颜色 = 原先「单层白膜」在白底前的观感（0.15 白叠黑 ≈ #262626）：不透明 + FrontSide + 不写不测深度，
   重叠多少层 / 毛发壳 / 正反面都是同一个颜色，不再叠亮；renderOrder -1 先画，当前部位正常材质后画盖在上面。
   材质替换只在这里做（applyMaterials 之外唯一的「改材质」出口，仍在本文件内）。 */
const GHOST_COLOR = 0x262626;
let ghostMaterial = null;
function ghostMat() {
  if (ghostMaterial) return ghostMaterial;
  ghostMaterial = new THREE.MeshBasicMaterial({
    color: GHOST_COLOR,
    transparent: false,
    depthTest: false,
    depthWrite: false,
    side: THREE.FrontSide,
  });
  return ghostMaterial;
}

export function setGhost(mesh, on) {
  if (!mesh || !mesh.isMesh) return;
  const flag = !!on;
  if (flag) {
    if (mesh.userData.__ghost) return;
    mesh.userData.__ghostOrigMat = mesh.material;
    mesh.userData.__ghostOrigRaycast = mesh.raycast;
    mesh.userData.__ghost = true;
    mesh.material = ghostMat();
    mesh.raycast = () => { };
    mesh.renderOrder = -1;
  } else if (mesh.userData.__ghost) {
    mesh.material = mesh.userData.__ghostOrigMat;
    if (mesh.userData.__ghostOrigRaycast) mesh.raycast = mesh.userData.__ghostOrigRaycast;
    mesh.userData.__ghost = false;
    mesh.userData.__ghostOrigMat = null;
    mesh.renderOrder = 0;
  }
}
