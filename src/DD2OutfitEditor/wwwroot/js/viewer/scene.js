/* 3D 场景唯一归属地。
   规则：整个工程只有本文件可以 root.add() / root.remove()。
   其它模块「造」THREE.Group，然后调 show(kind, groups) 交给这里。 */

import { S } from '../core/state.js';
import { $, T } from '../core/util.js';
import { collectReferencedTextures, collectReferencedGeometries } from '../core/cache.js';
import { highlightGid, highlightNpcItem, hlScope, clearHl as clearHL } from './highlight.js';

let renderer;
export let scene, camera, root, raycaster, ndc;
/* 初始视角：复位按钮和「换场景」都用这一份，别在别处再写一遍字面量 */
const AZ0 = .5, ELV0 = .12, DIST0 = 3.2;
let az = AZ0, elv = ELV0, dist = DIST0, dragging = false, lx = 0, ly = 0;
let lastFrame = 0;
const pan = new THREE.Vector3();
/* 取景体积：居中后的可见顶点采样（世界轴、相对居中点）。不是包围球半径，也不是包围盒的 8 个角——
   盒子有大量空角（头顶 + 手宽组合出来的假角），按角算会把模型缩到 66%。
   距离把采样点投到当前相机的 right/up/dir 上算，限制那一维占画布 FILL（用户口径：占满 80%）。 */
const FILL = .8;
let fitPoints = [];
let hasFit = false;
export function setFitPoints(points) {
  fitPoints = Array.isArray(points) ? points : [];
  hasFit = fitPoints.length > 0;
}
/* 没有顶点数据时的退回路径：用盒子的 8 个角当采样点 */
export function setFitBox(hx, hy, hz) {
  const x = Math.max(hx, 0), y = Math.max(hy, 0), z = Math.max(hz, 0);
  fitPoints = [];
  for (const sx of [-1, 1]) for (const sy of [-1, 1]) for (const sz of [-1, 1])
    fitPoints.push(new THREE.Vector3(sx * x, sy * y, sz * z));
  hasFit = fitPoints.length > 0;
}
function clearFit() { fitPoints = []; hasFit = false; }

/* 单网格采样上限：整只假人 ~90k 顶点，每张网格抽 ≤800 个点足够贴到轮廓 */
const SAMPLE_PER_MESH = 800;
const _sampleTmp = new THREE.Vector3();
const _zero = new THREE.Vector3();
function sampleVisiblePoints(node, visibleAncestor, out, origin) {
  const vis = visibleAncestor && node.visible !== false;
  const pos = vis && node.isMesh && node.geometry?.attributes?.position;
  if (pos) {
    node.updateWorldMatrix(true, false);
    const step = Math.max(1, Math.floor(pos.count / SAMPLE_PER_MESH));
    for (let i = 0; i < pos.count; i += step) {
      _sampleTmp.fromBufferAttribute(pos, i).applyMatrix4(node.matrixWorld);
      out.push(new THREE.Vector3(_sampleTmp.x - origin.x, _sampleTmp.y - origin.y, _sampleTmp.z - origin.z));
    }
  }
  for (const child of node.children) sampleVisiblePoints(child, vis, out, origin);
}


let frameHooks = [];
export function addFrameHook(fn) {
  if (typeof fn === 'function' && !frameHooks.includes(fn)) frameHooks.push(fn);
}
// 兼容旧调用；3.4 动画用 addFrameHook，不会覆盖链条。
export function setFrameHook(fn) { addFrameHook(fn); }



/* 简易渐变环境贴图：MaskMap 会把 metalness 推到 1，没有环境反射时金属件会发黑。
   用 6 面竖向渐变当 IBL，既便宜又只影响金属/高光，不动任何数据。 */
/* 环境渐变。stops 为 [位置, 颜色] 数组。
   场景默认用中性灰（否则皮肤等所有材质都被染色）；金属件单独用蓝紫那套（见 metalEnv）。 */
const STOPS_NEUTRAL = [[0, '#f4f6f8'], [.32, '#dfe3e8'], [.58, '#b9bfc7'], [.78, '#767d87'], [1, '#1c1f24']];
const STOPS_METAL = [[0, '#a8c8ff'], [.32, '#6f7bff'], [.58, '#8b5cf6'], [.78, '#c069d8'], [1, '#1a1026']];

function makeGradientEnv(stops) {
  const faces = [];
  for (let i = 0; i < 6; i++) {
    const c = document.createElement('canvas');
    c.width = c.height = 16;
    const g = c.getContext('2d');
    const grad = g.createLinearGradient(0, 0, 0, 16);
    for (const [p, col] of (stops || STOPS_NEUTRAL)) grad.addColorStop(p, col);
    g.fillStyle = grad;
    g.fillRect(0, 0, 16, 16);
    faces.push(c);
  }
  const tex = new THREE.CubeTexture(faces);
  tex.needsUpdate = true;
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

export function initViewer() {
  const cv = $('#cv'), wrap = $('#cvWrap');
  renderer = new THREE.WebGLRenderer({ canvas: cv, antialias: true });
  renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  renderer.toneMapping = THREE.ACESFilmicToneMapping;
  renderer.toneMappingExposure = 1.0;
  scene = new THREE.Scene();
  // 画布底色取 tokens.css 的 --bg-3d（纯黑）；取不到退回 #000000 —— 唯一出处是 token，不在 JS 里另写色值
  const bg3d = getComputedStyle(document.documentElement).getPropertyValue('--bg-3d').trim();
  scene.background = new THREE.Color(bg3d || '#000000');
  // 必须过 PMREM：直接把裸 CubeTexture 赋给 scene.environment，three 的金属着色拿不到
  // 预过滤的辐照度，metalness=1 的件（缝线、扣件、无贴图装备）就渲染成一片白/黑 —— 这就是白模。
  try {
    const pmrem = new THREE.PMREMGenerator(renderer);
    pmrem.compileCubemapShader();
    scene.environment = pmrem.fromCubemap(makeGradientEnv(STOPS_NEUTRAL)).texture;
    // 金属件专用环境（蓝紫）：材质级 envMap 优先于 scene.environment，
    // 所以只有 applyBareMetal 的件反射蓝紫，皮肤/布甲不受影响。
    S.metalEnv = pmrem.fromCubemap(makeGradientEnv(STOPS_METAL)).texture;
  } catch (err) {
    try { scene.environment = makeGradientEnv(STOPS_NEUTRAL); } catch { /* 走纯灯光 */ }
  }
  scene.add(new THREE.HemisphereLight(0xffffff, 0x22262e, 0.55));
  const d1 = new THREE.DirectionalLight(0xffffff, 1.35); d1.position.set(.8, 1.4, 1.2); scene.add(d1);
  S.keyLight = d1;   /* 正面主光，强度由 UI 调，纯视图 */
  const d2 = new THREE.DirectionalLight(0xdfe4ec, 0.38); d2.position.set(-1.2, -.3, -.8); scene.add(d2);
  // 诊断：WebView2 的压缩贴图扩展（BC7=BPTC / BC5=RGTC / BC1=S3TC）
  try {
    const gl = renderer.getContext();
    S.caps = {
      webgl2: renderer.capabilities.isWebGL2,
      bptc: !!gl.getExtension('EXT_texture_compression_bptc'),
      rgtc: !!gl.getExtension('EXT_texture_compression_rgtc'),
      s3tc: !!gl.getExtension('WEBGL_compressed_texture_s3tc'),
    };
    console.log('caps', JSON.stringify(S.caps));
  } catch (e) { S.caps = { err: String(e) }; }

  camera = new THREE.PerspectiveCamera(40, 1, .01, 100);
  root = new THREE.Group(); scene.add(root);
  // 贴图 LRU 的引用保护：只允许淘汰当前 root 里完全没用到的贴图
  S.texCache?.setReferenceProvider?.(() => collectReferencedTextures(root));
  S.geoCache?.setReferenceProvider?.(() => collectReferencedGeometries(root));
  raycaster = new THREE.Raycaster();
  ndc = new THREE.Vector2();

  cv.addEventListener('contextmenu', e => e.preventDefault());
  // 左键旋转，右键平移，中键 = 复位视角（角度 + 取景一起回默认，不参与平移）
  cv.addEventListener('mousedown', e => {
    if (e.button === 0) dragging = 'rot';
    else if (e.button === 2) dragging = 'pan';
    else if (e.button === 1) {
      e.preventDefault();                     // 挡掉浏览器中键自动滚动
      resetOrbit();
      frameAll(true);
      return;
    }
    else return;
    e.preventDefault();
    lx = e.clientX; ly = e.clientY;
  });
  cv.addEventListener('auxclick', e => { if (e.button === 1) e.preventDefault(); });
  addEventListener('mouseup', () => { dragging = null; });
  cv.addEventListener('mousemove', e => {
    if (dragging === 'rot') {
      az -= (e.clientX - lx) * .01;
      elv = Math.max(-1.3, Math.min(1.3, elv + (e.clientY - ly) * .01));
      lx = e.clientX; ly = e.clientY; updateCamera();
      return;
    }
    if (dragging === 'pan') {
      // 按当前视角的右/上方向平移目标点
      const k = dist * .0016;
      const right = new THREE.Vector3().setFromMatrixColumn(camera.matrix, 0);
      const up = new THREE.Vector3().setFromMatrixColumn(camera.matrix, 1);
      pan.copy(pan).addScaledVector(right, -(e.clientX - lx) * k).addScaledVector(up, (e.clientY - ly) * k);
      lx = e.clientX; ly = e.clientY; updateCamera();
      return;
    }
    const hit = pickHit(e);
    const scope = hlScope();
    let key = null;
    if (hit) {
      if (scope.kind === 'style') key = 's|' + (hit.userData.sub ? 1 : 0) + '|' + hit.userData.gid;
      else if (scope.kind === 'npc') key = 'n|' + (hit.userData.style?.s || '');
    }
    if (key !== S.hoverGid) {
      S.hoverGid = key;
      clearHL();
      if (hit) {
        if (scope.kind === 'style') highlightGid(hit.userData.gid, true, true, !!hit.userData.sub);
        else if (scope.kind === 'npc') highlightNpcItem(hit.userData.style?.s, true);
      }
    }
  });
  cv.addEventListener('mouseleave', () => {
    if (S.hoverGid != null) { clearHL(); S.hoverGid = null; }
  });
  cv.addEventListener('wheel', e => {
    e.preventDefault();
    S.userZoom = true;
    dist = Math.max(.6, Math.min(8, dist * (e.deltaY > 0 ? 1.1 : .9)));
    updateCamera();
  }, { passive: false });

  addEventListener('resize', resizeViewer);
  new ResizeObserver(resizeViewer).observe(wrap);
  resizeViewer();
  (function loop() {
    requestAnimationFrame(loop);
    if (frameHooks.length) {
      const now = performance.now();
      const dt = lastFrame ? (now - lastFrame) / 1000 : 0;
      lastFrame = now;
      for (const hook of frameHooks) {
        try { hook(dt); } catch { /* 单个 hook 失败不拖垮渲染 */ }
      }
    }
    renderer.render(scene, camera);
  })();
}

function resizeViewer() {
  const wrap = $('#cvWrap');
  if (!wrap || !renderer) return;
  const w = wrap.clientWidth, h = wrap.clientHeight;
  if (!w || !h) return;
  renderer.setSize(w, h, false);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  if (!S.userZoom) fitDistance();   // 用户自己缩放过就别抢镜头
  updateCamera();
}

/* 按盒子投影取景：限制维（限制宽/高）占画布 FILL，四周不再按包围球多留一圈 */
export function fitDistance() {
  if (!hasFit) { dist = 2; return; }
  const vFov = camera.fov * Math.PI / 180;
  const hFov = 2 * Math.atan(Math.tan(vFov / 2) * Math.max(camera.aspect, 0.0001));
  const dir = new THREE.Vector3(Math.cos(elv) * Math.sin(az), Math.sin(elv), Math.cos(elv) * Math.cos(az));
  const right = new THREE.Vector3().crossVectors(new THREE.Vector3(0, 1, 0), dir).normalize();
  const up = new THREE.Vector3().crossVectors(dir, right).normalize();
  const tanV = Math.tan(vFov / 2), tanH = Math.tan(hFov / 2);
  // 采样点 (u, v, w)（w = 朝相机方向的深度）投影 |v| ≤ FILL·tanV·(d − w)
  // → d ≥ w + max(|u|/(tanH·FILL), |v|/(tanV·FILL))，取所有采样点里最远的
  let need = 0;
  for (const p of fitPoints) {
    const w = p.dot(dir);
    const d = w + Math.max(Math.abs(p.dot(right)) / (tanH * FILL), Math.abs(p.dot(up)) / (tanV * FILL));
    if (d > need) need = d;
  }
  dist = need;
}

export function updateCamera() {
  camera.position.set(Math.cos(elv) * Math.sin(az) * dist, Math.sin(elv) * dist, Math.cos(elv) * Math.cos(az) * dist).add(pan);
  camera.lookAt(pan);
}

/* 回收一棵场景子树：几何 / SkinnedMesh 的 boneTexture / 材质。
   贴图由 core/cache.js 的 LRU 持有并负责 dispose，这里不碰，避免误杀还要复用的资源。 */
function disposeTree(obj) {
  obj.traverse(o => {
    // 进过 geoCache 的几何由缓存持有，淘汰时统一 dispose；否则换场景会误杀还要复用的几何
    if (!o.geometry?.userData?.__dd2Cached) o.geometry?.dispose?.();
    // SkinnedMesh 的 skeleton 有自己的 boneTexture；几何/材质之外也要回收
    if (o.isSkinnedMesh) o.skeleton?.dispose?.();
    // material.dispose() 不会顺手释放贴图
    if (Array.isArray(o.material)) o.material.forEach(m => m?.dispose?.());
    else o.material?.dispose?.();
  });
}

/* 只清场景内容。相机状态（az/elv/dist/pan/userZoom）**不在这里清** ——
   编辑页每换一次网格都会走 show('edit')，在这里清 pan/userZoom 就等于
   把用户手调的视角打回一半（用户报「操作按钮导致镜头半复位」）。
   换**场景类型**（edit ⇄ mannequin）时才在 show() 里重置。 */
function clearScene() {
  for (const child of [...root.children]) {
    root.remove(child);
    disposeTree(child);
  }
  S.groups.clear();
  S.hoverGid = null;
  clearFit();
  S.sceneKind = 'none';
}

/* 完整的「复位视角」：角度、距离、平移、用户缩放全部回初始。 */
export function resetOrbit() {
  az = AZ0;
  elv = ELV0;
  dist = DIST0;
  pan.set(0, 0, 0);
  S.userZoom = false;
  updateCamera();
}

/* 探针读数：复位/换网格前后比这一份，别看截图猜。 */
export function cameraState() {
  return {
    az: +az.toFixed(4), elv: +elv.toFixed(4), dist: +dist.toFixed(4),
    pan: [+pan.x.toFixed(4), +pan.y.toFixed(4), +pan.z.toFixed(4)],
    userZoom: !!S.userZoom,
    pos: camera ? [+camera.position.x.toFixed(4), +camera.position.y.toFixed(4), +camera.position.z.toFixed(4)] : null,
  };
}

/* 唯一的「换场景」入口：先清空，再按 items 添加。
   items 由 viewer/mesh.js（单件预览 / 假人共用 buildGeometry）造好；材质注入统一走 mesh.js:applyMaterials。 */
export function show(kind, items) {
  const sameKind = S.sceneKind === kind && kind !== 'none';
  clearScene();
  S.sceneKind = kind;
  // 同类型重建（编辑页换网格 / 换材质 / 改掩码）保留用户的视角；换场景才重新取景
  if (!sameKind) {
    S.userZoom = false;
    pan.set(0, 0, 0);
  }
  for (const it of items || []) if (it) root.add(it);
  // 假人的取景统一在「可见性应用之后」由 preview-island.frameIfDisplayChanged 做
  // （在这里先框一次会按没应用隐藏的整只假人算包围盒，隐藏态下框错）
  if (kind === 'edit') { root.position.set(0, 0, 0); }
  setStats(kind, items);
  // 场景切换后引用关系已稳定，再按预算淘汰；此处不会误伤新场景正在用的贴图
  S.texCache?.trim?.();
  S.geoCache?.trim?.();
}

/* 增量换装：不 clearScene、不动 root 上的骨树/相机，只 diff mesh group。
   add/remove 由 island 算好（按 itemKey 对齐），这里只负责增删 + 回收 + 统计。 */
export function reconcile(kind, { add = [], remove = [] } = {}) {
  S.sceneKind = kind;
  for (const it of remove) {
    if (!it) continue;
    root.remove(it);
    disposeTree(it);
  }
  for (const it of add) if (it) root.add(it);
  S.groups.clear();          // 调用方负责 registerGroups() 重建 gid → mesh 表
  setStats(kind, root.children);
  S.texCache?.trim?.();
  S.geoCache?.trim?.();
  return { added: add.length, removed: remove.length, children: root.children.length };
}

/* 顶点统计：edit 用 viewer.stats，mannequin 用 mq.stats */
function setStats(kindOrItems, maybeItems) {
  let kind = typeof kindOrItems === 'string' ? kindOrItems : (S.sceneKind || 'edit');
  let items = maybeItems || (typeof kindOrItems === 'string' ? [] : kindOrItems) || [];
  const vstats = $('#vstats');
  if (!vstats) return;
  let verts = 0, tris = 0;
  const gids = new Set();
  const walk = o => {
    if (o.geometry?.attributes?.position) {
      verts += o.geometry.attributes.position.count;
      if (o.geometry.index) tris += o.geometry.index.count / 3;
      if (o.userData?.gid != null) gids.add(o.userData.gid);
    }
  };
  for (const it of items) it?.traverse?.(walk);
  if (kind === 'mannequin') {
    let n = 0;
    for (const it of items) it?.traverse?.(o => { if (o.isMesh) n++; });
    vstats.textContent = T('mq.stats', { n, v: verts });
  } else if (!items.length && !root.children.length) {
    vstats.textContent = '';
  } else {
    vstats.textContent = T('viewer.stats', { g: gids.size, v: verts, t: Math.round(tris) }) + '  · tex ' + S.texCache.size;
  }
}

/* ---- 贴图总开关：关掉只留分组色，贴图对象留着，随时能开回来 ---- */
function applyTextureToggle() {
  if (!root) return;
  root.traverse(o => {
    if (!o.isMesh || !o.material) return;
    const m = o.material;
    if (S.texOn) {
      if (m.userData && m.userData.hiddenMap) {
        m.map = m.userData.hiddenMap;
        delete m.userData.hiddenMap;
        m.needsUpdate = true;
      }
    } else if (m.map) {
      m.userData = m.userData || {};
      m.userData.hiddenMap = m.map;
      m.map = null;
      m.needsUpdate = true;
    }
  });
}

export function setTextures(on) {
  S.texOn = !!on;
  applyTextureToggle();
  return S.texOn;
}

export function frameAll(force = false) {
  if (!root.children.length) return false;   // 没内容：没框成，false（调用方别把「框过了」记上）
  if (force) S.userZoom = false;     // 内容变了就重新装框（用户手动缩放过也重新框）
  const prevPos = root.position.clone();
  root.position.set(0, 0, 0);
  root.updateMatrixWorld(true);      // 关键：不算世界矩阵，包围盒会沿用上一次的偏移 → 模型越换越偏
  const box = new THREE.Box3();
  for (const m of root.children) expandVisibleBox(box, m, m.visible !== false);
  if (box.isEmpty()) {
    // 全被藏掉（掩码全关 / 假人关且无装备）：没框成，镜头一点不动——
    // 位置还原、pan 也还没清（以前先归零再判空，失败后 root 留在原点，切回显示不再取景 → 模型飞到镜头上方）
    root.position.copy(prevPos);
    root.updateMatrixWorld(true);
    return false;
  }
  pan.set(0, 0, 0);
  const c = box.getCenter(new THREE.Vector3());
  const sz = box.getSize(new THREE.Vector3());
  root.position.set(-c.x, -c.y, -c.z);
  root.updateMatrixWorld(true);
  // 居中后世界原点就是内容中心：采样点直接是世界轴相对坐标（别再减一次 c）
  const pts = [];
  for (const m of root.children) sampleVisiblePoints(m, m.visible !== false, pts, _zero);
  if (pts.length) setFitPoints(pts);
  else setFitBox(sz.x / 2, sz.y / 2, sz.z / 2);
  if (!S.userZoom) fitDistance();
  updateCamera();
  return true;
}

/* 只算可见网格：假人本体（头身发 + 槽件）隐藏后，包围盒自然缩到「当前装备」上。 */
const _visBox = new THREE.Box3();
function expandVisibleBox(box, node, visibleAncestor) {
  const vis = visibleAncestor && node.visible !== false;
  if (vis && node.isMesh && node.geometry) {
    if (!node.geometry.boundingBox) node.geometry.computeBoundingBox();
    if (node.geometry.boundingBox) {
      _visBox.copy(node.geometry.boundingBox).applyMatrix4(node.matrixWorld);
      box.union(_visBox);
    }
  }
  for (const child of node.children) expandVisibleBox(box, child, vis);
}

/* 只按实际可见的网格取景：掩码隐藏的部件不参与包围盒/相机距离。
   group 已由 show('edit', [group]) 挂到 root 上；返回是否还有可见网格。 */
export function frameVisible(group) {
  if (!root || !group) return false;
  root.updateMatrixWorld(true);

  const box = new THREE.Box3();
  let visible = 0;
  for (const mesh of group.children) {
    if (!mesh.isMesh || mesh.visible !== true) continue;
    box.expandByObject(mesh);
    visible++;
  }

  if (!visible || box.isEmpty()) {
    clearFit();
    if (!S.userZoom) {
      pan.set(0, 0, 0);
      fitDistance();
      updateCamera();
    }
    return false;
  }

  // edit 场景里 group 的父节点 root 在原点且无旋转/缩放；把可见中心挪回原点
  const center = box.getCenter(new THREE.Vector3());
  group.position.sub(center);
  root.updateMatrixWorld(true);

  const size = box.getSize(new THREE.Vector3());
  const pts = [];
  for (const mesh of group.children) {
    if (mesh.isMesh && mesh.visible === true) sampleVisiblePoints(mesh, true, pts, _zero);
  }
  if (pts.length) setFitPoints(pts);
  else setFitBox(size.x / 2, size.y / 2, size.z / 2);
  if (!S.userZoom) fitDistance();   // 用户手动缩放过就别抢镜头
  updateCamera();
  return true;
}

/* 3D 高亮不归本文件管：悬停部位件的点亮/还原全在 viewer/highlight.js。
   这里只保留「3D 拾取 → 点亮 + 通知列表行」这一条线路。 */
export { highlightGid, clearHl } from './highlight.js';
function pickHit(ev) {
  const cv = $('#cv');
  if (!cv || !raycaster) return null;
  const scope = hlScope();
  // 只有样式编辑（双向）与 NPC编辑（整件级）允许 3D 悬停点亮；网格编辑/批量/模拟不反向。
  if (scope.kind !== 'style' && scope.kind !== 'npc') return null;
  const r = cv.getBoundingClientRect();
  ndc.x = ((ev.clientX - r.left) / r.width) * 2 - 1;
  ndc.y = -((ev.clientY - r.top) / r.height) * 2 + 1;
  raycaster.setFromCamera(ndc, camera);
  // 拾取必须覆盖假人网格：假人挂在角色骨树上（scene 下），不在 root 下。
  const candidates = [];
  const seen = new Set();
  for (const list of S.groups.values()) for (const m of list) { if (!seen.has(m)) { seen.add(m); candidates.push(m); } }
  const hits = raycaster.intersectObjects(candidates, true);
  for (const h of hits) {
    const obj = h.object;
    const ud = obj?.userData || {};
    // 假人本体（身体/头/头发）与幽灵件不参与拾取
    if (ud.tag === 'body' || ud.tag === 'head' || ud.tag === 'hair') continue;
    if (ud.__ghost || !obj.visible) continue;
    if (ud.gid == null) continue;
    if (scope.kind === 'style') {
      if (!ud.style || ud.style.s !== scope.style) continue;
      if ((ud.part || null) !== (scope.part || null)) continue;
      return obj;
    }
    if (scope.kind === 'npc') {
      if (!ud.style?.s) continue;
      return obj;
    }
  }
  return null;
}

/* 复位相机（切性别/换装备时用） */
function resetPan() { pan.set(0, 0, 0); updateCamera(); }

/** 正面主光强度 0~3，只影响预览。 */
export function setKeyLight(v) {
  const n = Number(v);
  if (!S || !S.keyLight || !Number.isFinite(n)) return false;
  S.keyLight.intensity = Math.max(0, Math.min(3, n));
  return true;
}