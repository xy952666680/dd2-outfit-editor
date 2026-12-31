'use strict';
/* 3D 高亮 = 悬停的「部位件」/ 网格修改页树行 / NPC 整件。
   与「当前装备」彻底分开：当前装备只决定显示什么（SceneAssembler / BatchSession），
   高亮只表达「鼠标现在停在哪个部位件 / 哪些连通块上」。

   唯一一条高亮路径：**临时叠加网格**（highlightTris）。
   不管粒度是整张网格、一个组、一条 submesh 还是几个连通块，都换算成「网格 + 三角形索引」
   叠一层：几何共用原网格顶点属性（位置/法线/UV/骨骼权重…）、只换索引；材质克隆原材质
   并把 emissive 按 HL_COLOR / HL_MIX 混色（跟原网格被点亮同一个观感，贴图/明暗不变）。
   不改原网格材质，所以被眼睛隐藏（索引已滤掉）的三角形也能照常叠加点亮。

   入口（都只是告诉这里「点亮哪些」）：
     1. 3D 拾取 / 部位件行悬停：highlightGid(gid, on) → 同时回调列表行（syncRow）
     2. NPC编辑：highlightNpcItem(style, on)
     3. 网格修改页树行悬停：__dd2Island.hoverFileEdit → highlightTris
   一条规则：点亮 = 该 gid 的网格里，「主件/子件 → 部位 → 样式」三层收窄后的那一张（或那几张）。

   遍历场景网格必须走 S.groups：假人网格挂在角色骨树上，不在 root 下
   （root 只有单件预览；materialReport 当初踩过同一个坑）。 */

import { S } from '../core/state.js';

const HL_COLOR = 0x6fa8ff;   // 点亮混色
const HL_MIX = .55;          // 混色比例

/* 部位件行描边：所有部件行都带 data-gid（字段面板 .pf-gitem、批量部件组 .bp-group），
   直接用 DOM 加 `.ho`，不发 C# 往返。行悬停与 3D 悬停走同一条路，视觉才可能一致。

   `scroll` 只有**从 3D 指着模型**那一路才传 true（列表要跟着滚到那一行）；
   行悬停时行本来就在眼前，再 scrollIntoView 会让中栏自己往下跳
   （用户报「鼠标滑到分组列表 列表会乱滚」——`block:'nearest'` 也会把整条祖先滚动链拉一下）。 */
/* 3D 高亮作用域：由 ViewerPanel 每次推送时写入 S.hlScope
   { kind: 'style'|'mesh'|'npc'|'none', part, style, gender, mesh }
   - style：只点亮当前装备当前部位（主/子各自）的网格 + 对应分组行（双向）
   - npc：按整件装备（同一 style 的全部网格）点亮，不碰列表行
   - 其余：无 3D 悬停高亮（网格编辑只走树行 → 3D 单向） */
export function setHighlightScope(scope) {
  const next = scope && typeof scope === 'object' ? scope : { kind: 'none' };
  const same = JSON.stringify(next) === JSON.stringify(S.hlScope || {});
  S.hlScope = next;
  if (!same) clearHl();
  return true;
}

export function hlScope() { return S.hlScope || { kind: 'none' }; }

function rowKeyOf(scope, piece, gid) {
  return [scope.style || '', scope.gender || '', scope.part || '', piece || 'main', gid].join('|');
}

function markRow(scroll, piece, gid) {
  const scope = hlScope();
  const key = rowKeyOf(scope, piece, gid);
  for (const el of document.querySelectorAll(`[data-hl-key="${key}"]`)) {
    el.classList.add('ho');
    if (scroll && el.scrollIntoView) el.scrollIntoView({ block: 'nearest' });
  }
}

function clearRows() {
  for (const el of document.querySelectorAll('.ho')) el.classList.remove('ho');
}

function isBody(mesh) {
  const tag = mesh?.userData?.tag;
  return tag === 'body' || tag === 'head' || tag === 'hair';   // 假人本体不点亮
}

/* ── 高亮叠加网格 ──
   一张共用原网格顶点属性、只含目标三角形索引的网格，挂在原网格同一父节点下；
   SkinnedMesh 要绑同一个 skeleton + 同一个 bindMatrix（否则骨骼一动就散）。
   不登记进 S.groups、不参与拾取、不进统计；离开行 / 换行 / clearHl 时销毁。
   材质 = 原材质克隆 + emissive 混色（原材质不动，可反复点亮）：
   保留原贴图/明暗，不透明，polygonOffset 压在原网格上。 */
let overlays = [];

function disposeOverlay(o) {
  if (!o) return;
  if (o.parent) o.parent.remove(o);
  // 顶点属性是和原网格共享的 BufferAttribute：先摘掉再 dispose，否则 three 的
  // WebGLGeometries 会把原网格的 GPU 顶点缓冲一起删掉（悬停切换时基模会闪一下）。
  const g = o.geometry;
  if (g) {
    try {
      for (const name of Object.keys(g.attributes)) g.deleteAttribute(name);
      g.dispose();
    } catch { }
  }
  const mat = o.material;
  if (Array.isArray(mat)) { for (const m of mat) { try { m?.dispose?.(); } catch { } } }
  else { try { mat?.dispose?.(); } catch { } }
}

/* 克隆网格材质并做同款点亮混色；原材质没有 emissive（如 Basic）就点不亮，返回 null。 */
function litMaterial(mesh) {
  const src = mesh?.material;
  if (!src) return null;
  const one = (m) => {
    if (!m || !m.emissive) return null;
    const c = m.clone();
    c.emissive.setHex(m.emissive.getHex()).lerp(new THREE.Color(HL_COLOR), HL_MIX);
    c.emissiveIntensity = 1;
    c.polygonOffset = true;
    c.polygonOffsetFactor = -2;
    c.polygonOffsetUnits = -2;
    c.needsUpdate = true;
    return c;
  };
  if (Array.isArray(src)) {
    const arr = src.map(one);
    return arr.some(Boolean) ? arr : null;
  }
  return one(src);
}

/* 用 indexArray 这几颗三角形给 mesh 叠一层高亮；indexArray = null = 整张网格（按当前索引）。 */
function overlayTris(mesh, indexArray) {
  if (!mesh || !mesh.isMesh || !mesh.parent) return null;
  const src = mesh.geometry;
  if (!src) return null;
  if (indexArray && !indexArray.length) return null;
  const mat = litMaterial(mesh);
  if (!mat) return null;
  const geo = new THREE.BufferGeometry();
  for (const name of Object.keys(src.attributes)) geo.setAttribute(name, src.attributes[name]);
  if (indexArray) geo.setIndex(Array.isArray(indexArray) ? indexArray : Array.from(indexArray));
  // 注意：setIndex 只把普通数组包成 BufferAttribute，传 TypedArray 会被原样存成 index.array
  // → 渲染时读 undefined.byteLength 直接抛错、整帧不画。所以这里手工包一个新的 BufferAttribute
  //（不拷贝数据、又不和原几何共用那个 BufferAttribute 对象，dispose 时互不影响）。
  else if (src.index) geo.setIndex(new THREE.BufferAttribute(src.index.array, 1));
  let o;
  if (mesh.isSkinnedMesh && mesh.skeleton) {
    o = new THREE.SkinnedMesh(geo, mat);
    o.frustumCulled = false;
    o.bindMode = mesh.bindMode;
    o.bind(mesh.skeleton, mesh.bindMatrix.clone());   // 显式传 bindMatrix：不传会重算 inverses 覆盖共享骨架
  } else {
    o = new THREE.Mesh(geo, mat);
  }
  o.matrixAutoUpdate = false;
  o.matrix.copy(mesh.matrix);
  o.matrixWorldNeedsUpdate = true;
  o.userData.__dd2HlOverlay = true;
  o.raycast = () => { };
  o.renderOrder = 2;
  mesh.parent.add(o);
  overlays.push(o);
  return o;
}

function clearOverlays() {
  for (const o of overlays) disposeOverlay(o);
  overlays = [];
}

/** 点亮这批三角形（parts = [{ mesh, index: 三角形索引[] | null }]，null = 整张网格）。返回点亮数量。 */
export function highlightTris(parts) {
  clearOverlays();
  let n = 0;
  for (const p of parts || []) {
    const mesh = p && p.mesh;
    if (!mesh || !mesh.isMesh || !mesh.parent || isBody(mesh)) continue;
    if (overlayTris(mesh, p.index == null ? null : p.index)) n++;
  }
  return n;
}

/** 熄灭（悬停离开）。 */
export function clearHl() { clearRows(); clearOverlays(); }

/**
 * 样式编辑（双向）按 gid 点亮「当前装备 · 当前部位 · 当前主/子」的那一张网格，并描边对应分组行。
 * 范围精确到 (style, gender, part, piece, gid)：非当前项的装备（裤子/其它槽件）即使同 gid 也不亮。
 */
export function highlightGid(gid, on, scroll = false, sub = false) {
  if (!on || gid == null) {
    clearHl();
    return 0;
  }
  const scope = hlScope();
  if (scope.kind !== 'style') return 0;
  const piece = sub ? 'sub' : 'main';
  // 不看网格显隐（__dd2BaseVisible）：隐藏组 / 被掩码关掉的 gid 也要亮（叠加网格独立绘制、
  // 不从原网格的 visible 走）。只排除假人本体。
  const meshes = (S.groups.get(gid) || []).filter(m =>
    !isBody(m) &&
    m.userData.style && m.userData.style.s === scope.style &&
    (m.userData.part || null) === (scope.part || null) &&
    (!!m.userData.sub) === !!sub);
  const n = highlightTris(meshes.map(m => ({ mesh: m, index: null })));
  clearRows();
  if (n > 0) markRow(scroll, piece, gid);
  return n;
}

/** NPC编辑（无样式/网格编辑活动）：按整件装备为粒度点亮命中的那一件（同一 style 的全部网格），不碰列表行。 */
export function highlightNpcItem(style, on) {
  if (!on || !style) {
    clearHl();
    return 0;
  }
  const meshes = [];
  for (const list of S.groups.values()) {
    for (const m of list) {
      // NPC 整件是纯预览（不编辑组）：只亮当前看得见的网格，隐藏组不亮（保持 !m.visible）。
      if (!m || !m.isMesh || isBody(m) || !m.visible) continue;
      if (m.userData.style && m.userData.style.s === style) meshes.push(m);
    }
  }
  const n = highlightTris(meshes.map(m => ({ mesh: m, index: null })));
  clearRows();
  return n;
}
