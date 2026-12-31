import { buildGeometry, fetchMeshData, registerGroups } from '../viewer/mesh.js';
import { clearPreview } from '../viewer/preview.js';
import {
  initViewer, scene, camera, root, show as showScene, reconcile as reconcileScene, frameAll, frameVisible, highlightGid, clearHl, setKeyLight, setTextures, setFrameHook, resetOrbit, cameraState } from '../viewer/scene.js';
import { applyMaterials, setGhost } from '../viewer/mesh.js';
import { highlightTris, setHighlightScope as setHLScope, hlScope } from '../viewer/highlight.js';
import * as body from '../viewer/body.js';
import * as chain from '../viewer/chain.js';
import * as anim from '../viewer/animation.js';
import { createCharacter } from '../viewer/character.js';
import { S } from '../core/state.js';

// 体型值的唯一真值在 C#（MannequinPanel 的内存，关闭丢弃）；JS 只执行，不读不写 prefs 的 body。
// 拖动期间每个 input 事件都会调 setBodyValue：只标脏，rAF 里一帧最多 apply 一次（否则每格都全量重算骨 + syncDom → 掉帧）
let bodyApplyQueued = false;
function queueBodyApply() {
  if (bodyApplyQueued) return;
  bodyApplyQueued = true;
  const run = () => {
    bodyApplyQueued = false;
    if (!root) return;
    body.applyTo(root);
    body.syncDom();
  };
  if (typeof requestAnimationFrame === 'function') requestAnimationFrame(run);
  else Promise.resolve().then(run);
}

let initialized = false;
let renderer = null;
let pending = null;
let lastShown = null;      // 'component' | 'equipment'：上一帧实际画的是哪一份（探针断言用）
let lastPayload = null;    // 上一帧的部位表（探针读 9 条 ×/√ 用）
let lastError = null;
let currentGroup = null;
let currentGroups = [];
let mannequinSeq = 0;

/* 角色级骨树：跨 showMannequin 复用，换装不销毁；性别变化才整树重建（方案 §7/§8）。
   由 island 持有，不挂在任何单个 mesh group 上。 */
let character = createCharacter();
function ensureCharacter(gender) { character.ensure(gender); return character; }
/* body 先装配：父索引 / rest 冲突以 body 为准（方案 §1） */
function bodyRank(item) { return /^body_/.test(item?.name || '') ? 0 : 1; }

/* 增量换装：key = 网格 + 材质/样式，值 = 场景里现役的 group。
   约束：character.addMesh 只允许把新骨**追加到骨树尾部**，不能重排/删除已有骨——
   旧 geometry 的 skinIndex 已经烘焙成全局下标，一重排就全错。 */
const mannequinGroups = new Map();

function itemKeyOf(item) {
  return [item?.name || '', item?.mdf || '', item?.style || '', (item?.alts || []).join(','), item?.sub ? 1 : 0].join('|');
}

/* 套贴图调度：只记「这一组上过没有」。重试策略在 mesh.js:applyMaterials 里（唯一一份），
   这里不再自己数次数——以前 island 数 tries、mesh.js 记 mdf 记忆化，两套补丁互相不知道对方。 */
function scheduleTextures(group, data, item) {
  const st = (group.userData.texState = group.userData.texState || { done: false });
  if (st.done) return null;                      // 复用命中：已经上过贴图，不重做
  return applyMaterials(group.children, data, item.mdf, { alts: item.alts || [] })
    .then((r) => { if (r?.ok) st.done = true; })
    .catch(() => { });
}

/* ===== 可见性唯一出口 =====
   三条路（装配 decorateGroup / 假人掩码 applyMannequinMask / 单件掩码 applyVisibility）都调它：
   掩码里**明确给了** gid → 按掩码；**没给** → 回落到该 mesh 的装配层基线 __dd2BaseVisible。
   基线由装配层写（decorateGroup 按 visibleByGid，buildGeometry 默认 true），不在渲染层猜默认值。 */
function setVisibleFromMask(mesh, map) {
  const gid = mesh.userData?.gid;
  const has = map instanceof Map
    ? map.has(gid)
    : (map && Object.prototype.hasOwnProperty.call(map, gid));
  mesh.visible = has
    ? !!(map instanceof Map ? map.get(gid) : map[gid])
    : mesh.userData.__dd2BaseVisible !== false;
}

/* ===== 「文件修改」页：按连通块隐藏（眼睛，仅预览、不落盘） =====
   只改索引缓冲：顶点缓冲不动，把被隐藏连通块的三角形滤掉；恢复时把原始索引写回。
   连通块号必须与 C# `MeshGroupSurgery.ComponentLabels` 一致：按三角形共用顶点 union-find，
   号从 0 起、按最小顶点号排序（两边同一套算法，实测编号逐块对得上）。
   编号只对**原始索引**（__dd2FullIndex）算一次并钉住 —— 过滤后的索引会让剩下的块重新编号，
   绝不能拿它重算（否则「藏第二组把第一组打开」）。 */
function compFullIndex(mesh) {
  if (mesh.userData.__dd2FullIndex) return mesh.userData.__dd2FullIndex;
  const geo = mesh.geometry;
  const idx = geo && geo.index ? geo.index.array : null;
  if (!idx) return null;
  mesh.userData.__dd2FullIndex = Array.from(idx);
  return mesh.userData.__dd2FullIndex;
}

function compLabelsOf(mesh) {
  if (mesh.userData.__dd2CompLabels) return mesh.userData.__dd2CompLabels;
  const full = compFullIndex(mesh);
  const pos = mesh.geometry && mesh.geometry.attributes ? mesh.geometry.attributes.position : null;
  if (!full || !pos) return null;
  const n = pos.count;
  const parent = new Int32Array(n);
  for (let i = 0; i < n; i++) parent[i] = i;
  const used = new Uint8Array(n);
  const find = a => { while (parent[a] !== a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; };
  const union = (a, b) => { a = find(a); b = find(b); if (a !== b) parent[b] = a; };
  for (let t = 0; t + 2 < full.length; t += 3) {
    const a = full[t], b = full[t + 1], c = full[t + 2];
    used[a] = used[b] = used[c] = 1;
    union(a, b); union(a, c);
  }
  const labels = new Int32Array(n).fill(-1);
  const rootId = new Map();
  let count = 0;
  for (let v = 0; v < n; v++) {
    if (!used[v]) continue;
    const r = find(v);
    let id = rootId.get(r);
    if (id === undefined) { id = count++; rootId.set(r, id); }
    labels[v] = id;
  }
  mesh.userData.__dd2CompLabels = labels;
  return labels;
}

/* 指定连通块的三角形索引（从原始索引 + 钉住的编号里挑）。高亮叠加用。 */
function compTriangles(mesh, compIds) {
  const full = compFullIndex(mesh);
  const labels = compLabelsOf(mesh);
  if (!full || !labels) return null;
  const want = new Set((compIds || []).map(Number));
  const out = [];
  for (let t = 0; t + 2 < full.length; t += 3) {
    if (want.has(labels[full[t]])) out.push(full[t], full[t + 1], full[t + 2]);
  }
  return out;
}

function applyHiddenComponents(mesh, map, subIndex) {
  const geo = mesh.geometry;
  if (!geo || !geo.index) return;
  const full = compFullIndex(mesh);
  if (!full) return;
  const hidden = map && Object.prototype.hasOwnProperty.call(map, subIndex) ? map[subIndex] : null;
  if (!hidden || !hidden.length) {
    if (mesh.userData.__dd2IndexFiltered) { geo.setIndex(full.slice()); mesh.userData.__dd2IndexFiltered = false; }
    return;
  }
  const labels = compLabelsOf(mesh);
  if (!labels) return;
  const drop = new Set(hidden.map(Number));
  const out = [];
  for (let t = 0; t + 2 < full.length; t += 3) {
    if (drop.has(labels[full[t]])) continue;
    out.push(full[t], full[t + 1], full[t + 2]);
  }
  geo.setIndex(out);
  mesh.userData.__dd2IndexFiltered = true;
}

/* 套 userData + 按 visibleByGid 记基线；返回网格数（不含骨根 Group） */
function decorateGroup(group, item) {
  const style = item.style ? { s: item.style } : null;
  let count = 0;
  for (const mesh of group.children) {
    if (!mesh.isMesh) continue;
    mesh.userData.style = style;
    mesh.userData.part = item.part ?? null;
    mesh.userData.tag = item.tag ?? null;
    mesh.userData.sub = !!item.sub;
    // 这条网格属于哪条路径：mannequin = 槽件（跟着开关走）/ current = 当前装备（恒显示）
    mesh.userData.source = item.source || 'mannequin';
    const gid = mesh.userData.gid;
    const has = item.visibleByGid && Object.prototype.hasOwnProperty.call(item.visibleByGid, gid);
    // 掩码缺失 gid 时要回落到这个值（不是 true）；复用的 group 也会在这里刷新
    mesh.userData.__dd2BaseVisible = has ? !!item.visibleByGid[gid] : item.visible !== false;
    mesh.visible = mesh.userData.__dd2BaseVisible;
    if (mesh.userData.submeshIndex != null)
      applyHiddenComponents(mesh, item.hiddenComponents || null, mesh.userData.submeshIndex);
    count++;
  }
  return count;
}

function applyVisibility(gidsVisible) {
  const map = gidsVisible && typeof gidsVisible === 'object' ? gidsVisible : null;
  // 单件 = 一组；整件装备 = 多组（每部位一组），两组都按同一份掩码套
  for (const group of (currentGroups.length ? currentGroups : (currentGroup ? [currentGroup] : []))) {
    for (const mesh of group.children) setVisibleFromMask(mesh, map);
  }
}

/* 3.5 掩码状态：gid -> 是否显示。null = 还没推过掩码（用 payload 的 visibleByGid 为准）。
   只记录「推过来的掩码」，增量应用时靠它算 touched gid。

   语义（写死，避免 UI 传部分映射时行为漂移）：
   - 掩码里**明确给了** gid → 以掩码为准（true/false 覆盖该件的当前值）；
   - 掩码里**没有** gid → 「不表态」，回落到该 mesh 自己的 **payload 基线**
     （`__dd2BaseVisible`，由 decorateGroup 按 visibleByGid 记录），不是默认全开；
     这样 SceneAssembler 本来隐藏的 alt/sub 件不会因为掩码不完整被放出来；
   - `maskByGid === null`（还没推过掩码）→ 完全用 payload 基线，不做任何覆盖。 */

let maskByGid = null;
// 上一次 show 上场的网格名集合（排序后拼音串）：变了就要重建骨树，见 showMannequin 里那段注释
let lastMeshKey = '';
// 体型数据版本：C# BodyShapeState.Revision（拖动滑块直连 setBodyValue 也带它）；
// 推送里的体型快照版本比本地旧就跳过，别把用户正在拖的滑块/更新值回退。
let bodyRevision = 0;

/* 取景分三类，别混在一起（用户口径）：
     ① **编辑数据**（显示态下换装备 / 换性别 / 勾部件组 / 换材质）：镜头**一点不动**——「位置属于显示」，
        跟数据没有因果。
     ② **显示开关**（关 / 开假人本体）与**隐藏态下的内容变化**（隐藏时换装备 / 换焦点件）：**回中 + 重新取景**
        ——`frameAll(true)` 按还画着的那几件重新框（角度保持、距离和 pan 按 FILL 重算）。
     ③ **复位按钮**：角度 + 取景一起回默认（`resetOrbit()` + `frameAll(true)`）。
   ④ 另外还有一次：这一类场景**第一次真的画出东西**（首次装配 / 清屏后又有内容 / 换场景类型）。
   以前的坑：增量换装那条路无条件 `frameAll()`，而它 `pan=0`、`userZoom=false` 时还按新包围盒
   重算 `dist`，于是「勾一个组」和「换一件装备」都会把视角拽回去（用户连报两次）；
   整场重建时 `scene.show('mannequin')` 在 `applyBodyVisibility` 之前就框了一次（按整只假人算包围盒），
   隐藏态下之后又没有状态变化触发重框 → 单件停在假人位置（用户报「隐藏要复位一次、换装备还在假人位置」）。 */
let framedKind = null;    // 这份内容已经按哪个 sceneKind 装过框；null = 还没装（或场景刚清空）
let framedBody = null;    // 上次取景时的「假人本体开关」（null = 还没装过）
let framedContent = null; // 隐藏态下上次取景时的可见单件签名（显示态为 null）

/* 隐藏态「屏上画的是哪几件」：focus + 可见的 current 网格（名字 / 部位 / 主子）。
   掩码、材质不在这份签名里 → 隐藏态下勾部件组 / 换材质不会动镜头。 */
function hiddenContentKey(payload) {
  const focus = payload?.focus || '';
  const names = (payload?.meshes || [])
    .filter(m => m.source === 'current' && m.visible !== false)
    .map(m => `${m.name}:${m.part || ''}:${m.sub ? 1 : 0}`)
    .sort()
    .join('|');
  return focus + '#' + names;
}

function frameIfDisplayChanged(payload) {
  const body = !(payload && payload.visible === false);
  const newScene = framedKind !== S.sceneKind;
  const bodyToggled = framedBody !== null && framedBody !== body;
  const contentKey = body ? null : hiddenContentKey(payload);
  const hiddenContentChanged = !body && framedContent !== contentKey;
  if (!newScene && !bodyToggled && !hiddenContentChanged) return false;
  // 框成了才记账：空场景 / 全隐藏时 frameAll 返回 false，这时记上「已框过」，
  // 之后真实内容进来就不再触发 → 首次启动（数据没就绪先空推一次）假人停在未取景的默认机位。
  if (!frameAll(true)) return false;
  framedKind = S.sceneKind;
  framedBody = body;
  framedContent = contentKey;
  return true;
}

/* 掩码覆盖：只遍历本次变化的 gid（O(变化数)），不动骨架/几何/相机/mixer。 */
function applyMannequinMask(gidsVisible) {
  const map = gidsVisible && typeof gidsVisible === 'object' ? gidsVisible : {};
  const next = new Map();
  for (const [key, value] of Object.entries(map)) {
    const gid = Number(key);
    if (Number.isFinite(gid)) next.set(gid, !!value);
  }

  const touched = new Set();
  if (!maskByGid) {
    for (const gid of next.keys()) touched.add(gid);
  } else {
    for (const [gid, on] of next) if (maskByGid.get(gid) !== on) touched.add(gid);
    for (const gid of maskByGid.keys()) if (!next.has(gid)) touched.add(gid);
  }

  for (const gid of touched) {
    const list = S.groups.get(gid) || [];
    // 掩码没给该 gid：回落到装配层基线（SceneAssembler 的隐藏规则），不是默认全开
    for (const mesh of list) setVisibleFromMask(mesh, next);
  }
  maskByGid = next;
  return touched.size;
}

/* setMask 后立刻可读的可见统计（不遍历变化之外的 gid） */
function mannequinMaskStats() {
  let triangles = 0, meshes = 0, vertices = 0;
  for (const list of S.groups.values()) {
    for (const mesh of list) {
      if (!mesh.isMesh || mesh.visible !== true) continue;
      meshes++;
      const geometry = mesh.geometry;
      if (!geometry) continue;
      if (geometry.attributes?.position) vertices += geometry.attributes.position.count;
      if (geometry.index) triangles += geometry.index.count / 3;
      else if (geometry.attributes?.position) triangles += geometry.attributes.position.count / 3;
    }
  }
  return { triangles: Math.round(triangles), meshes, vertices };
}

function syncError() {
  window.__dd2Island.lastError = lastError;
}

function countVertices() {
  let n = 0;
  root?.traverse(o => { if (o.isMesh && o.visible !== false) n += o.geometry?.attributes?.position?.count || 0; });
  return n;
}

/* 画出来的网格数（隐藏的一条不算）：读数用「件」时别把 × 掉的部位算进去。 */
function visibleMeshCount() {
  let n = 0;
  for (const { group } of mannequinGroups.values()) {
    for (const mesh of group.children) if (mesh.isMesh && mesh.visible !== false) n++;
  }
  return n;
}

function currentStats() {
  if (renderer?.info?.render) {
    return {
      triangles: renderer.info.render.triangles || 0,
      meshes: renderer.info.render.calls || 0,
      vertices: countVertices(),
      renderer: true,
      source: 'renderer',
      error: lastError,
    };
  }

  let triangles = 0;
  let meshes = 0;
  if (root) {
    root.traverse(o => {
      if (!o.isMesh) return;
      meshes++;
      const geometry = o.geometry;
      if (!geometry) return;
      if (geometry.index) triangles += geometry.index.count / 3;
      else if (geometry.attributes?.position) triangles += geometry.attributes.position.count / 3;
    });
  }

  return {
    triangles: Math.round(triangles),
    meshes,
    renderer: false,
    source: 'scene',
    error: lastError,
  };
}

/* setMask 后同步返回可见网格统计，避免等 renderer 下一帧。 */
function visibleStats() {
  let triangles = 0;
  let meshes = 0;
  let vertices = 0;
  if (currentGroup) {
    for (const mesh of currentGroup.children) {
      if (!mesh.isMesh || mesh.visible !== true) continue;
      meshes++;
      const geometry = mesh.geometry;
      if (!geometry) continue;
      if (geometry.attributes?.position) vertices += geometry.attributes.position.count;
      if (geometry.index) triangles += geometry.index.count / 3;
      else if (geometry.attributes?.position) triangles += geometry.attributes.position.count / 3;
    }
  }
  return { triangles: Math.round(triangles), meshes, vertices };
}

/* 仅供开发/验收：看贴图与几何缓存占用。 */
function cacheStats() {
  const tex = S.texCache;
  const geo = S.geoCache;
  const texBytes = tex?.bytes || 0;
  return {
    texCount: tex?.size || 0,
    texMB: Math.round((texBytes / (1024 * 1024)) * 100) / 100,
    geoCount: geo?.size || 0,
  };
}

function init(canvasId) {
  if (initialized) return;

  const canvas = document.getElementById(canvasId);
  if (!canvas || canvas.id !== 'cv') throw new Error('canvas_missing');
  canvas.style.display = 'block';
  canvas.style.width = '100%';
  canvas.style.height = '100%';

  // S.geoCache / S.texCache 由 core/state.js 创建为带预算的 LRU，这里不能换成普通 Map。

  const Orig = THREE.WebGLRenderer;
  const W = function (...args) {
    const instance = new Orig(...args);
    if (!renderer) renderer = instance;
    return instance;
  };
  W.prototype = Orig.prototype;
  THREE.WebGLRenderer = W;
  try {
    initViewer();
  } finally {
    THREE.WebGLRenderer = Orig;
  }

  initialized = true;
  void body.load();
  // 体型重放之后链组要重算。
  body.setApplyHook(() => { chain.resync(); });
  // 每帧顺序：动画写骨 → 链物理 → 渲染。
  // body.applyTo 是事件驱动（拖拽/重建），排在这两者之前。
  setFrameHook(dt => {
    anim.update(dt);
    chain.update(dt);
  });
  const wrap = document.getElementById('cvWrap');
  if (!wrap || !wrap.clientWidth || !wrap.clientHeight) {
    requestAnimationFrame(() => window.dispatchEvent(new Event('resize')));
  }

  if (pending) {
    const opt = pending;
    pending = null;
    // show 自己按 spec / mannequin payload 决定走哪条路，这里不再判断
    void show(opt);
  }
}

async function show(opt) {
  const spec = opt?.spec || null;
  const payload = opt?.mannequin?.payload || null;
  if (!payload) {
    clear();
    return { ok: false, error: 'mesh_not_found', triangles: 0, meshes: 0, vertices: 0 };
  }

  // 只有「画的是组件还是整装备」这一个事实（探针读它）；有没有假人不再是一条分支
  lastShown = spec?.focus || (spec?.parts?.length || 0) <= 1 ? 'component' : 'equipment';
  lastPayload = payload;
  return showMannequin(payload, opt?.body || null, opt?.bodyVersion ?? null);
}

/* 假人 = 一张部位表（9 条，键是「分类|部位」）：每条有 source（mannequin / current）和 visible。
   岛只照表画：source=current 恒显示（它盖掉的那个槽算空位），其余条按表的 visible；
   头身发不在表里，跟着 payload.visible 走。骨树/蒙皮/坐标一律不动。 */
function applyBodyVisibility(payload) {
  const bodyVisible = payload?.visible !== false;
  const table = Array.isArray(payload?.parts) ? payload.parts : [];
  const byCategory = new Map();
  for (const row of table) {
    if (!row) continue;
    byCategory.set(row.category || '', row.visible !== false);
  }

  for (const { group } of mannequinGroups.values()) {
    for (const mesh of group.children) {
      if (!mesh.isMesh) continue;
      const base = mesh.userData.__dd2BaseVisible !== false;
      const category = mesh.userData.tag || '';
      const rowOn = byCategory.has(category) ? byCategory.get(category) : bodyVisible;
      // 关掉假人：只画「当前接管」的那部分。编辑页带了 focus（当前网格优先于当前装备）→
      // 只留这一条部位；批量页没有 focus（组件不带装备上下文）→ 焦点给几条就画几条。
      const focus = payload?.focus || null;
      const isCurrent = mesh.userData.source === 'current';
      // 关假人 + 样式编辑：非当前部位的 current 件做幽灵白膜（半透明、无贴图、不可拾取）
      const ghost = isCurrent && !bodyVisible && focus && mesh.userData.part !== focus;
      const on = ghost
        ? base
        : isCurrent
          ? (bodyVisible || !focus || mesh.userData.part === focus) && base
          : rowOn && base;
      setGhost(mesh, ghost && on);
      mesh.visible = on;
    }
  }
}

async function showMannequin(payload, bodyValues = null, bodyVersion = null) {
  if (!initialized) {
    pending = { spec: null, mannequin: { payload }, body: bodyValues, bodyVersion };
    return { ok: true, triangles: 0, meshes: 0 };
  }

  const seq = ++mannequinSeq;
  currentGroup = null;          // 假人没有「单件 currentGroup」；不清掉会让 setMask 走错分支
  try {
    lastError = null;
    syncError();
    await body.load();
    body.setGender(payload?.gender);
    // 体型随装备一起换（下面 showScene / reconcile 之后统一 body.applyTo(root)，同一个 JS task 里 → 同一帧画面）。
    // 版本比本地旧的快照不应用（用户在推送途中拖了滑块：local bodyRevision 更大）。
    if (bodyValues && (bodyVersion == null || bodyVersion >= bodyRevision)) {
      body.setValues(bodyValues);
      if (bodyVersion != null) bodyRevision = Math.max(bodyRevision, bodyVersion);
      body.syncDom();                       // 推送把体型还原后，面板滑块/数值框也写回当前值
    }

    const items = payload?.meshes || [];
    const chainData = await Promise.all(items.map(async item => ({
      name: item.name,
      data: await chain.load(item.name).catch(() => null),
    })));

    // 两趟构建：并集骨树要先看到全部网格的骨表，不能再「取一个建一个」。
    // 第一趟只取数据（fetchMeshData 走 geoCache 的数据项，不建几何）。
    // 取失败要记下来、并且当场重试一次：全选装备一次要取几十份 /api/mesh，个别请求会失败。
    // 静默丢掉就是「日志 ok=True 但少一件」——用户只能靠点开下拉框触发下一次推送才把它补回来。
    // fetchMeshData 失败时会从 geoCache 删掉条目，所以第二次是真重取，不是读缓存。
    const fetched = [];
    const missing = [];
    // 并行取（保持 items 顺序）：70~90 份 /api/mesh 串行 await 时首次换装要 400ms+；失败仍当场重试一次
    const got = await Promise.all(items.map(async item => {
      let data = await fetchMeshData(item.name);
      if (!data) data = await fetchMeshData(item.name);
      return { item, data };
    }));
    if (seq !== mannequinSeq) return { ok: false, error: 'stale', triangles: 0, meshes: 0 };
    for (const { item, data } of got) {
      if (data) fetched.push({ item, data });
      else missing.push(item.name);
    }
    if (!fetched.length) {
      anim.stop();                    // 空场景：停动画并清掉续播状态
      framedKind = null;              // 场景空了：下次真的有内容时要重新装框
      framedBody = null;
      framedContent = null;
      showScene('mannequin', []);
      // 一件都没取到 = 真正的失败，不能报 ok：否则 C# 会记住 key，同一条 payload 永远被当成「没变化」。
      return { ok: missing.length === 0, error: missing.length ? 'mesh_missing' : null,
               triangles: 0, meshes: 0, vertices: 0, missing };
    }

    // body 排第一：父索引 / rest 冲突以 body 为准（方案 §1）。
    // 稳定排序：只把 body_ 开头的提到最前，其余保持 C# 给的顺序。
    fetched.sort((a, b) => bodyRank(a.item) - bodyRank(b.item));

    // 角色级骨树：跨 showMannequin 复用，性别变化才重建（方案 §7/§8）。
    // **网格集合变了也必须重建**：旧件的同名骨（`Hair_A_0` 之类，rest 与新件不同）留在树里，
    // 新件的同名骨就会被「复用」成旧件的休息姿势 → 顶点跟错骨，头发糊脸/辫子朝上，
    // 而且结果随切换顺序变化（实测连着换发型：骨树 394→433、conflictRest 8→37）。
    const meshNamesKey = fetched.map(f => f.item.name).sort().join('|');
    if (meshNamesKey !== lastMeshKey)
    {
      lastMeshKey = meshNamesKey;
      character.reset();                    // gender 置空 → 下面的 ensure() 会重建 boneRoot
    }
    const animState = anim.captureState();
    const rootBefore = character.root;
    const characterNow = ensureCharacter(payload?.gender);
    const skeletonRebuilt = rootBefore !== characterNow.root;

    const skelStats = [];
    for (const { item, data } of fetched) {
      const meta = characterNow.addMesh(data, item.name);
      if (meta?.stat) skelStats.push(meta.stat);
    }

    /* 增量换装：同骨树 + 场景里已有 group 时，只 diff mesh group，不 clearScene。
       - 复用：key 相同就只更新 userData / 可见性，不重建几何、不重载贴图
       - 新增：buildGeometry 绑到现有 Bone（新骨由 addMesh 追加到树尾）
       - 移除：group 交给 scene.reconcile 回收，旧 Bone 留作 idle
       相机、骨树、mixer 都不动。 */
    if (!skeletonRebuilt && mannequinGroups.size > 0) {
      const wanted = new Map(fetched.map(f => [itemKeyOf(f.item), f]));
      const add = [];
      const textureJobs = [];

      for (const [key, { item, data }] of wanted) {
        const hit = mannequinGroups.get(key);
        if (hit) {
          decorateGroup(hit.group, item);
          const retry = scheduleTextures(hit.group, data, item);
          if (retry) textureJobs.push(retry);
          continue;
        }
        const group = new THREE.Group();
        buildGeometry(data, false, group, item.name, characterNow);
        decorateGroup(group, item);
        group.traverse(o => { if (o.isSkinnedMesh) { o.boundingBox = null; o.boundingSphere = null; } });
        add.push(group);
        const job = scheduleTextures(group, data, item);
        if (job) textureJobs.push(job);
        mannequinGroups.set(key, { group, key });
      }

      const remove = [];
      for (const [key, value] of [...mannequinGroups]) {
        if (wanted.has(key)) continue;
        remove.push(value.group);
        mannequinGroups.delete(key);
      }

      if (seq !== mannequinSeq) return { ok: false, error: 'stale', triangles: 0, meshes: 0 };
      await Promise.all(textureJobs);
      if (seq !== mannequinSeq) return { ok: false, error: 'stale', triangles: 0, meshes: 0 };

      characterNow.setStats(skelStats);
      maskByGid = null;                 // 新 payload 的 visibleByGid 是基线，掩码等下次推送
      reconcileScene('mannequin', { add, remove });
      registerGroups([...mannequinGroups.values()].map(v => v.group));
      applyBodyVisibility(payload);
      body.applyTo(root);                 // 体型重放到现有骨（新 mesh 共享同一批骨）
      chain.attach(root, chainData);      // 链组重算；不动 mixer（签名没变 → attachRoot no-op）
      anim.attachRoot(characterNow.root, animState, characterNow.generation);
      root.updateMatrixWorld(true);
      frameIfDisplayChanged(payload);  // 只有「显示开关 / 新场景」才回中；编辑数据不动镜头（体型 / 链 / 动画之后才取景）

      const stats = currentStats();
      const meshes = visibleMeshCount();
      return { ok: true, triangles: stats.triangles, meshes, vertices: stats.vertices, missing };
    }

    // 整场重建（首次装配 / 换性别 / 之前不在假人场景）
    mannequinGroups.clear();
    const groups = [];
    const textureJobs = [];
    let total = 0;

    for (const { item, data } of fetched) {
      if (seq !== mannequinSeq) return { ok: false, error: 'stale', triangles: 0, meshes: 0 };

      const group = new THREE.Group();
      buildGeometry(data, false, group, item.name, characterNow);
      total += decorateGroup(group, item);

      groups.push(group);
      mannequinGroups.set(itemKeyOf(item), { group, key: itemKeyOf(item) });
      const job = scheduleTextures(group, data, item);
      if (job) textureJobs.push(job);
    }

    if (seq !== mannequinSeq) return { ok: false, error: 'stale', triangles: 0, meshes: 0 };
    await Promise.all(textureJobs);
    if (seq !== mannequinSeq) return { ok: false, error: 'stale', triangles: 0, meshes: 0 };
    characterNow.setStats(skelStats);      // 装配成功才提交骨架探针
    maskByGid = null;
    // 可见性必须在 showScene 的取景之前应用：反过来的话包围盒按整只假人算，
    // 隐藏态下之后帧状态没变化、不会再重框（单件停在假人位置）
    applyBodyVisibility(payload);
    showScene('mannequin', groups);
    characterNow.attach(root);
    anim.attachRoot(characterNow.root, animState, characterNow.generation);
    root.updateMatrixWorld(true);
    root.traverse(o => {
      if (o.isSkinnedMesh) { o.boundingBox = null; o.boundingSphere = null; }
    });
    registerGroups(groups);
    body.applyTo(root);                 // 体型先落地再取景：反过来的话包围盒 / 距离按没应用体型的骨算
    chain.attach(root, chainData);
    root.updateMatrixWorld(true);
    frameIfDisplayChanged(payload);     // 整场重建：显示开关 / 第一次有内容 / 隐藏态内容变化才装框

    const stats = currentStats();
    return { ok: true, triangles: stats.triangles, meshes: visibleMeshCount(), vertices: stats.vertices, missing };
  } catch (error) {
    lastError = String(error?.message || error);
    syncError();
    const stats = currentStats();
    return { ok: false, error: lastError, triangles: stats.triangles, meshes: 0 };
  }
}

function clearMannequin() {
  mannequinSeq++;
  mannequinGroups.clear();
  maskByGid = null;
  lastMeshKey = '';               // 骨树跟着这次清空一起作废，下次必须重建
  framedKind = null;              // 清屏了：下一次有内容必须重新装框
  framedBody = null;
  framedContent = null;
  chain.clear();
  anim.stop();                      // 停动画并清续播状态
  anim.attachRoot(null, null, null);
  showScene('edit', []);
}

function setMask(gidsVisible) {
  // 假人：只切可见性，不重建场景、不动相机/动画/物理
  if (!currentGroup && S.sceneKind === 'mannequin') {
    applyMannequinMask(gidsVisible);
    const stats = mannequinMaskStats();
    lastError = null;
    syncError();
    return { ok: true, error: null, triangles: stats.triangles, meshes: stats.meshes, vertices: stats.vertices };
  }

  applyVisibility(gidsVisible);
  const hasVisible = frameVisible(currentGroup);
  const stats = visibleStats();
  lastError = hasVisible ? null : 'no_visible_parts';
  syncError();
  return { ok: hasVisible, error: lastError, triangles: stats.triangles, meshes: stats.meshes, vertices: stats.vertices };
}

function clear() {
  clearHl();
  mannequinSeq++;
  lastShown = null;
  if (!initialized) {
    pending = null;
    currentGroup = null;
    return;
  }

  currentGroup = null;
  mannequinGroups.clear();
  maskByGid = null;
  chain.clear();
  anim.stop();
  anim.attachRoot(null, null, null);
  clearPreview();
}

/* 数据代次变化（换 MOD/目录）时调用：先清场景，再释放所有以名字为键的客户端缓存。 */
function clearCaches() {
  mannequinSeq++;
  mannequinGroups.clear();
  maskByGid = null;
  if (initialized) showScene('edit', []);
  // 切成了空 edit 场景：这一次取景的记账整份作废（不然后面同类型的 mannequin 重建
  // 会被 frameIfDisplayChanged 判成「同场景、不重框」，root.position 又被 edit 清回原点
  // → 脚底落在镜头中心、身体从中间往上长，只剩腿在视口上半）
  framedKind = null;
  framedBody = null;
  framedContent = null;
  chain.clear();
  currentGroup = null;
  lastError = null;
  syncError();
  S.texCache?.clear?.();
  S.geoCache?.clear?.();
  S.mdfCache?.clear?.();
  S.matCand?.clear?.();
  S.mdfByMesh?.clear?.();
  S.meshComp?.clear?.();
  // 数据代次变了：骨树里的 rest/骨名可能来自旧游戏数据，整树重置
  anim.stop();
  character.reset();
}

/* 当前部位：3D 高亮按「主件子件 → 部位 → 样式」收窄时要读它。
   ViewerPanel 每次推数据前调一次（缓存/分支判断之前，否则早退时部位不更新）。 */
function setContext(part) {
  const next = part || null;
  if (S.part === next) return;
  S.part = next;
  clearHl();                 // 换部位：旧的悬停高亮作废
}

function hoverGid(gid, on, sub) {
  // 行悬停这一路**不滚列表**：行就在鼠标底下，滚一下反而把中栏拽跑
  return highlightGid(gid, on, false, !!sub);
}

/* 编辑上下文 → 3D 高亮作用域（样式编辑双向 / NPC编辑整件 / 其余无 3D 悬停） */
function setHighlightScope(scope) {
  return setHLScope(scope);
}

/* 「文件修改」页的行悬停高亮。
   target = { mesh: 网格名, parts: [ { sub: 源 submesh 下标, comps: 连通块号[] | null } ] }
   统一走 highlight.js 的叠加高亮：comps 为 null = 整条 submesh（取原始完整索引，被眼睛隐藏的
   连通块也包含在内）；给了 comps = 只叠那几块。隐藏的组 / submesh / 连通块都能亮，观感同网格高亮。
   按网格名 + 源 submesh 下标精确找，不做 gid 收窄（树里本来就是确定的）。 */
function hoverFileEdit(target, on) {
  clearHl();                                    // 熄掉旧的（含叠加网格）
  if (!on || !target || !target.mesh || !Array.isArray(target.parts) || !target.parts.length) return 0;
  const name = String(target.mesh);
  const bySub = new Map();
  for (const list of S.groups.values()) {
    for (const m of list) {
      if (!m || !m.isMesh || m.userData.meshName !== name) continue;
      const sub = m.userData.submeshIndex;
      if (sub == null) continue;
      if (!bySub.has(sub)) bySub.set(sub, m);
    }
  }
  const parts = [];
  for (const part of target.parts) {
    if (!part) continue;
    const m = bySub.get(Number(part.sub));
    if (!m) continue;
    if (part.comps == null) {
      // 整条 submesh：用原始完整索引（__dd2FullIndex），不拿被隐藏过滤后的索引
      const full = compFullIndex(m);
      parts.push({ mesh: m, index: full ? Array.from(full) : null });
    } else {
      const tris = compTriangles(m, part.comps);
      if (tris && tris.length) parts.push({ mesh: m, index: tris });
    }
  }
  return highlightTris(parts);
}

/* 「文件修改」页：拖拽时全组折叠 —— 被拖的那一行会被 Blazor 从 DOM 拆掉，
   源节点上的 dragend 冒泡不到 document（Blazor 委托监听收不到），折叠态就回不来。
   这里在 document 捕获阶段兜底：拖完后的第一个信号（dragend / mouseup / mousemove / Esc）回调 C#（OnDragGuardEnd）还原折叠。
   mousemove 必须有：原生拖拽里鼠标松开不会补发 mouseup，dragend 又发在被拆掉的源节点上（实测取消拖拽就靠它兜住）。 */
let feDragGuardOff = null;
function fileEditDragGuard(dotNetRef) {
  if (feDragGuardOff) feDragGuardOff();
  let off = null;

  // 拖拽时贴边自动滚动：鼠标进 .fe-body 顶/底感应区就按帧滚（越靠边越快）
  const EDGE = 24;          // 感应区 = 行高（顶/底各 24）
  const MAX_STEP = 18;      // 每帧最多滚 18px
  let raf = 0;
  let point = null;
  const tick = () => {
    raf = 0;
    if (!point) return;
    const box = document.querySelector('.fe-body');
    if (!box) return;
    const b = box.getBoundingClientRect();
    if (point.x < b.left || point.x > b.right) return;
    let v = 0;
    if (point.y < b.top + EDGE) v = -(1 - Math.max(0, point.y - b.top) / EDGE);
    else if (point.y > b.bottom - EDGE) v = 1 - Math.max(0, b.bottom - point.y) / EDGE;
    else return;
    const before = box.scrollTop;
    box.scrollTop = before + Math.sign(v) * Math.max(2, Math.abs(v) * MAX_STEP);
    if (box.scrollTop !== before) raf = requestAnimationFrame(tick);
  };
  const onDragOver = e => {
    point = { x: e.clientX, y: e.clientY };
    if (!raf) raf = requestAnimationFrame(tick);
  };

  const done = () => {
    if (off) off();
    try { dotNetRef.invokeMethodAsync('OnDragGuardEnd'); } catch (e) { /* 组件已销毁 */ }
  };
  const onKey = e => { if (e.key === 'Escape') done(); };
  off = () => {
    document.removeEventListener('dragend', done, true);
    document.removeEventListener('mouseup', done, true);
    document.removeEventListener('mousemove', done, true);
    document.removeEventListener('keydown', onKey, true);
    document.removeEventListener('dragover', onDragOver, true);
    if (raf) { cancelAnimationFrame(raf); raf = 0; }
    point = null;
    if (feDragGuardOff === off) feDragGuardOff = null;
  };
  feDragGuardOff = off;
  document.addEventListener('dragend', done, true);
  document.addEventListener('mouseup', done, true);
  document.addEventListener('mousemove', done, true);
  document.addEventListener('keydown', onKey, true);
  document.addEventListener('dragover', onDragOver, true);
}

function inspect() {
  const gids = new Set();
  const emissive = [];
  let total = 0;
  let visible = 0;

  const isVisible = object => {
    for (let node = object; node; node = node.parent) {
      if (node.visible === false) return false;
    }
    return true;
  };

  const bare = [];
  root?.traverse(object => {
    if (!object.isMesh) return;
    total++;
    if (isVisible(object)) visible++;
    // 无贴图件（白模排查用）：报 metal/rough/color 与是否有 map
    const mm = object.material;
    if (mm && !mm.map) {
      bare.push({
        gid: object.userData?.gid ?? null,
        sub: !!(object.userData?.sub),
        metal: mm.metalness,
        rough: mm.roughness,
        color: mm.color?.getHexString?.(),
      });
    }
    const gid = object.userData?.gid;
    if (gid == null) return;
    gids.add(gid);
    const hex = object.material?.emissive?.getHex?.();
    if (hex != null) emissive.push([gid, '#' + hex.toString(16).padStart(6, '0')]);
  });

  const chainInfo = chain.inspect();
  return {
    kind: S.sceneKind || 'none',
    total,
    visible,
    gids: [...gids].sort((left, right) => left - right),
    emissive,
    bare,
    chains: chainInfo,
    bodyBones: chainInfo.bodyBoneCount,
    chainBones: chainInfo.chainBones,
  };
}

window.__dd2Island = {
  init,
  show,
  showMannequin,
  /* 上一帧实际画的是「当前组件」还是「当前装备」：探针断言这条显示规格用（C# 测试看不到岛里的选择） */
  previewMode: () => lastShown,
  /* 假人大类表（9 条）：探针读「哪条是 current、哪条 ×」用 */
  previewParts: () => (lastPayload?.parts || []).map(row => row.category + '|' + row.source + '|' + (row.visible ? '1' : '0')),
  clearMannequin,
  setMask,
  setHighlightScope,
  resetCamera: function () { resetOrbit(); frameAll(true); return true; },
  /* 探针读数：角度/距离/平移/相机位置。复位与换网格前后的对比都用它，别靠截图。 */
  inspectCamera: function () { return cameraState(); },
  setTex: function (on) { return setTextures(on); },
  /* 只读诊断：每个网格到底有没有贴上 albedo/normal（"丢材质"这类问题靠它定位，不看截图猜） */
  // 逐网格材质报告（诊断用）。假人的网格挂在角色骨树上，不一定在 root 下，
  // 所以 root 和 S.groups（registerGroups 收的 gid→mesh）都要遍历，按对象去重。
  // 临时诊断：材质注入调用 / 解析失败 / 补套次数 / 补套成功次数
  texStats: function () {
    return {
      calls: S.texCalls || 0,
      unresolved: S.texUnresolved || 0,
      retries: S.texRetries || 0,
      retryOk: S.texRetryOk || 0,
    };
  },
  materialReport: function () {
    const seen = new Set();
    const out = [];
    const push = (o) => {
      if (!o?.isMesh || seen.has(o)) return;
      seen.add(o);
      out.push({
        name: o.name || null,
        mat: o.material?.name || null,
        map: !!o.material?.map,
        normal: !!o.material?.normalMap,
        alpha: !!o.material?.alphaMap,
        stitch: !!o.material?.userData?.stitch,
        bareMetal: !!o.userData?.bareMetal,
        baseColorSet: !!o.userData?.baseColorSet,
        color: o.material?.color ? '#' + o.material.color.getHexString() : null,
        emis: o.material?.emissive ? '#' + o.material.emissive.getHexString() : null,
        tag: o.userData?.tag ?? null,
        visible: o.visible !== false,
      });
    };
    if (root) root.traverse(push);
    for (const list of S.groups.values()) for (const m of list) push(m);
    return out;
  },
  setLight: setKeyLight,
  setBodyValue: function (key, value, revision) {
    // 拖动直连（不走预览网关）：带 C# 的 BodyShapeState.Revision，岛记住最新版本，
    // 之后到达的旧版本推送快照就不会把刚拖的值改回去。
    if (typeof revision === 'number' && revision > bodyRevision) bodyRevision = revision;
    body.setValue(key, value);
    queueBodyApply();                            // 拖动态：合并到下一帧，一帧最多 apply 一次
    return true;                                 // prefs 落盘归 C#（JS 不再写 body）
  },
  syncBodyDom: function () {
    // 非法输入 / 外部改值后把面板滑块与数值框写回当前真值（body.syncDom 读的是 island 内存里的值）
    body.syncDom();
    return true;
  },
  applyBodyValues: function (values) {
    body.setValues(values || {});
    bodyRevision += 1;                           // 外部直接改值也算更新，旧推送快照不许覆盖
    queueBodyApply();
    return body.getValues();
  },
  resetBody: function () {
    body.reset();
    bodyRevision += 1;
    queueBodyApply();
    return body.getValues();
  },
  bodyValues: function () { return body.getValues(); },
  inspectBody: function () { return body.inspect(); },
  inspectWorld: function () { return body.inspectWorld(); },
  debugApply: function () { return body.debugApply(); },
  setRootScale: function (k) {
      // 调试用：只给顶层骨乘一个倍数，量画面高度到底怎么变
      if (!root) return null;
      let top = null;
      root.traverse(b => { if (top || !b.isBone) return; if (!(b.parent && b.parent.isBone)) top = b; });
      if (!top) return null;
      const rest = top.userData && top.userData.__dd2Rest;
      const base = rest ? rest.s[0] : 1;
      top.scale.setScalar(base * k);
      top.updateMatrixWorld(true);
      return { name: top.name, scale: top.scale.x };
  },
  snapshotBones: function () {
    const out = [];
    if (!root) return out;
    root.traverse(b => {
      if (!b.isBone) return;
      out.push({ n: b.name,
                 p: [+b.position.x.toFixed(6), +b.position.y.toFixed(6), +b.position.z.toFixed(6)],
                 s: [+b.scale.x.toFixed(6), +b.scale.y.toFixed(6), +b.scale.z.toFixed(6)],
                 q: [+b.quaternion.x.toFixed(6), +b.quaternion.y.toFixed(6),
                     +b.quaternion.z.toFixed(6), +b.quaternion.w.toFixed(6)] });
    });
    return out;
  },
  debugScene: function () {
    const out = [];
    try {
      if (scene) {
        for (const ch of scene.children) {
          out.push({ name: ch.name || '(anon)', type: ch.type,
                     s: [+ch.scale.x.toFixed(4), +ch.scale.y.toFixed(4), +ch.scale.z.toFixed(4)],
                     kids: ch.children ? ch.children.length : 0 });
        }
      }
      out.push({ __root: true, name: root && root.name, type: root && root.type,
                 s: root ? [+root.scale.x.toFixed(4), +root.scale.y.toFixed(4), +root.scale.z.toFixed(4)] : null });
    } catch (e) { out.push({ err: String(e) }); }
    return out;
  },
  // 全量滑块探针：体型（骨数/幅度/方向/关联/当前实际偏移）
  inspectSliders: function (onlyActive) {
    return { body: body.inspectSliders(!!onlyActive) };
  },
  setChainEnabled: function (on) { chain.setEnabled(on); return chain.isEnabled(); },
  chainEnabled: function () { return chain.isEnabled(); },
  inspectChains: function () { return chain.inspect(); },
  // 链黑匣子：C# 每次 push 后读一次，非空就写进 app.log（随机绑定错位只这一次现场）
  chainDrift: function () { return (chain.inspect().drift || []).join(' | '); },
  // 3.4 单 clip：motlist 先列 motions，再传下标；单 .mot 省略 motion
  playMot: function (name, motion, hold) { return anim.play(name, motion == null ? null : motion, hold ? { hold: true } : null); },
  stopMot: function () { return anim.stop(); },
  inspectAnim: function () { return anim.inspect(); },
  // 3.4 骨架探针：generation / bones / idle / 每网格 命中-补入-冲突-重映射
  inspectSkeleton: function () { return character.stats(); },
  // 增量换装探针：现役 group 的 key 列表（检查有没有重复/残留）
  // 调试：逐个网格看材质里到底有没有贴图（贴图丢失类问题用）
  inspectMaterials: function () {
    const out = [];
    const walk = o => {
      if (!o) return;
      if (o.isMesh) {
        const m = o.material || {};
        out.push({
          name: o.name,
          tag: o.userData && o.userData.tag,
          mdf: o.userData && o.userData.mdf,
          matIdx: o.userData && o.userData.matIdx,
          map: !!(m.map && m.map.image),
          color: m.color ? '#' + m.color.getHexString() : null,
          emissive: m.emissive ? '#' + m.emissive.getHexString() : null,
          ei: m.emissiveIntensity,
          metal: m.metalness, rough: m.roughness,
          env: !!m.envMap, bare: !!(m.userData && m.userData.bareMetal),
        });
      }
      (o.children || []).forEach(walk);
    };
    walk(root);
    return out;
  },
  // 调试：两套环境图是否都在（场景中性 / 金属蓝紫）
  inspectEnv: function () {
    return {
      sceneEnv: !!scene.environment,
      metalEnv: !!S.metalEnv,
      same: !!(S.metalEnv && scene.environment && S.metalEnv === scene.environment),
    };
  },
  /// 屏幕上到底有没有东西（C# 侧「key 相同就跳过」的判据：只有真有内容才算没变化）
  hasContent: function () { return mannequinGroups.size > 0; },

  // 只读探针：某个网格（组键前缀）权重靠前的骨头 + 它们的当前世界位置
  inspectWeights: function (prefix) {
    const out = [];
    for (const [key, entry] of mannequinGroups) {
      if (prefix && key.indexOf(prefix) !== 0) continue;
      for (const mesh of entry.group.children) {
        if (!mesh.isMesh) continue;
        const sk = mesh.skeleton;
        const skinIdx = mesh.geometry?.attributes?.skinIndex;
        const skinW = mesh.geometry?.attributes?.skinWeight;
        if (!sk || !skinIdx || !skinW) {
          out.push({ key, skinned: false });
          continue;
        }
        const sum = new Map();
        for (let i = 0; i < skinIdx.count; i++) {
          for (let k = 0; k < 4; k++) {
            const bi = skinIdx.getComponent(i, k);
            const w = skinW.getComponent(i, k);
            if (w > 0) sum.set(bi, (sum.get(bi) || 0) + w);
          }
        }
        const v = new THREE.Vector3();
        const m4 = new THREE.Matrix4();
        const top = [...sum.entries()].sort((a, b) => b[1] - a[1]).slice(0, 4).map(([bi, w]) => {
          const bone = sk.bones[bi];
          bone?.getWorldPosition(v);
          // 绑定逆矩阵 vs 当前世界矩阵：两者相乘应≈单位阵（差值大小 = 顶点会被推多远）
          const inv = sk.boneInverses[bi];
          const delta = inv && bone ? m4.copy(bone.matrixWorld).multiply(inv) : null;
          return {
            name: bone?.name || '?',
            w: Math.round(w * 10) / 10,
            at: [v.x, v.y, v.z].map(x => Math.round(x * 100) / 100),
            invT: inv ? [inv.elements[12], inv.elements[13], inv.elements[14]].map(x => Math.round(x * 100) / 100) : null,
            deltaT: delta ? [delta.elements[12], delta.elements[13], delta.elements[14]].map(x => Math.round(x * 100) / 100) : null,
          };
        });
        out.push({ key, skinned: true, bones: sk.bones.length, top });
      }
    }
    return out;
  },

  // 只读探针：每个网格的世界包围盒中心/尺寸（找「飞出去的那件」用它）
  inspectBounds: function () {
    const out = [];
    const tmp = new THREE.Box3();
    for (const [key, entry] of mannequinGroups) {
      for (const mesh of entry.group.children) {
        if (!mesh.isMesh) continue;
        tmp.setFromObject(mesh);
        const c = new THREE.Vector3(), s = new THREE.Vector3();
        tmp.getCenter(c); tmp.getSize(s);
        out.push({
          key,
          tag: mesh.userData.tag || '',
          rounded: [c.x, c.y, c.z].map(v => Math.round(v * 100) / 100),
          size: [s.x, s.y, s.z].map(v => Math.round(v * 1000) / 1000),
          visible: mesh.visible,
        });
      }
    }
    return out;
  },

  // 只读探针：最近一次 payload 原文（可见性/掩码的最终事实）
  inspectPayload: function () { return lastPayload; },

  // 只读探针：逐网格的可见性（谁被遮罩/掩盖挡掉了，一次看清）
  inspectMeshes: function () {
    const out = [];
    for (const [key, entry] of mannequinGroups) {
      for (const mesh of entry.group.children) {
        if (!mesh.isMesh) continue;
        out.push({
          key,
          name: mesh.name || '',
          tag: mesh.userData.tag || '',
          part: mesh.userData.part || '',
          gid: mesh.userData.gid,
          source: mesh.userData.source || '',
          visible: mesh.visible,
          base: mesh.userData.__dd2BaseVisible !== false,
        });
      }
    }
    return out;
  },

  inspectGroups: function () {
    let meshes = 0;
    for (const list of S.groups.values()) meshes += list.length;
    return { keys: [...mannequinGroups.keys()], gids: S.groups.size, meshes, mask: maskByGid ? maskByGid.size : null };
  },
  clear,
  clearCaches,
  stats: currentStats,
  cacheStats,
  inspect,
  inspectHighlightScope: function () { return hlScope(); },

  hoverGid,
  hoverFileEdit,
  fileEditDragGuard,
  setContext,

  lastError: null,
};