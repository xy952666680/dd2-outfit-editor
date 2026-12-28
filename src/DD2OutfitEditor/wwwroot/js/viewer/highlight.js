'use strict';
/* 3D 高亮 = 悬停的「部位件」（一个 gid 对应的那张网格）。
   与「当前装备」彻底分开：当前装备只决定显示什么（SceneAssembler / BatchSession），
   高亮只表达「鼠标现在停在哪个部位件上」。

   两个入口（都只是告诉这里「哪个 gid」或「哪几张网格」）：
     1. 3D 拾取：scene.pickGid → highlightGid(gid, on) → 同时回调列表行（syncRow）
     2. 部位件行悬停：PartFields.HoverGid → __dd2Island.hoverGid → highlightGid(gid, on)
   一条规则：点亮 = 该 gid 的网格里，「主件/子件 → 部位 → 样式」三层收窄后的那一张（或那几张）。

   遍历场景网格必须走 S.groups：假人网格挂在角色骨树上，不在 root 下
   （root 只有单件预览；materialReport 当初踩过同一个坑）。 */

import { S } from '../core/state.js';

const HL_COLOR = 0x6fa8ff;   // 点亮混色
const HL_MIX = .55;          // 混色比例

let lit = [];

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

/* 点亮/还原一张网格：记住原自发光（皮肤/头发本身带底色自发光），混色而不是直接覆盖。 */
export function applyTo(mesh, on) {
  const m = mesh?.material;
  if (!m?.emissive) return;
  if (on) {
    if (!mesh.userData.hlSaved) {
      mesh.userData.hlSaved = { hex: m.emissive.getHex(), intensity: m.emissiveIntensity };
    }
    m.emissive.setHex(mesh.userData.hlSaved.hex).lerp(new THREE.Color(HL_COLOR), HL_MIX);
    m.emissiveIntensity = 1;
    m.needsUpdate = true;
  } else {
    const sv = mesh.userData.hlSaved;
    m.emissive.setHex(sv ? sv.hex : 0x000000);
    m.emissiveIntensity = sv ? sv.intensity : 1;
    mesh.userData.hlSaved = null;
    m.needsUpdate = true;
  }
}

/** 直接点亮这几张网格（不做收窄，调用方已经算好）。返回点亮数量。 */
export function setMeshes(meshes) {
  for (const mesh of lit) applyTo(mesh, false);
  clearOverlays();                                   // 整张点亮与连通块叠加互斥
  lit = (meshes || []).filter(m => m?.isMesh && !isBody(m));
  for (const mesh of lit) applyTo(mesh, true);
  return lit.length;
}

/* ── 连通块级高亮（「文件修改」页）：临时叠加网格 ──
   一张共用原网格顶点属性（位置/法线/UV/骨骼权重…）、只含目标三角形索引的网格，
   挂在原网格同一父节点下；SkinnedMesh 要绑同一个 skeleton + 同一个 bindMatrix（否则骨骼一动就散）。
   不登记进 S.groups、不参与拾取、不进统计；离开行 / 换行 / clearHl 时销毁。 */
let overlays = [];

function disposeOverlay(o) {
  if (!o) return;
  if (o.parent) o.parent.remove(o);
  try { o.geometry?.dispose?.(); } catch { }
  try { o.material?.dispose?.(); } catch { }
}

/** 熄掉所有连通块叠加。 */
export function clearOverlays() {
  for (const o of overlays) disposeOverlay(o);
  overlays = [];
}

/** 用 indexArray 这几颗三角形给 mesh 叠一层高亮。返回叠加网格（失败返回 null）。 */
export function overlayTris(mesh, indexArray) {
  if (!mesh || !mesh.isMesh || !indexArray || !indexArray.length) return null;
  const src = mesh.geometry;
  if (!src || !mesh.parent) return null;
  const geo = new THREE.BufferGeometry();
  for (const name of Object.keys(src.attributes)) geo.setAttribute(name, src.attributes[name]);
  geo.setIndex(indexArray);
  const mat = new THREE.MeshStandardMaterial({
    color: new THREE.Color(0x000000),
    emissive: new THREE.Color(HL_COLOR),
    emissiveIntensity: 1,
    transparent: true,
    opacity: .6,
    depthWrite: false,
    side: THREE.DoubleSide,
    polygonOffset: true,
    polygonOffsetFactor: -2,
    polygonOffsetUnits: -2,
  });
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

/** 熄灭（悬停离开）。 */
export function clearHl() { clearRows(); return setMeshes([]); }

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
  const meshes = (S.groups.get(gid) || []).filter(m =>
    !isBody(m) &&
    m.userData.style && m.userData.style.s === scope.style &&
    (m.userData.part || null) === (scope.part || null) &&
    (!!m.userData.sub) === !!sub &&
    m.userData.__dd2BaseVisible !== false);
  const n = setMeshes(meshes);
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
      if (!m || !m.isMesh || isBody(m) || !m.visible) continue;
      if (m.userData.style && m.userData.style.s === style) meshes.push(m);
    }
  }
  const n = setMeshes(meshes);
  clearRows();
  return n;
}
