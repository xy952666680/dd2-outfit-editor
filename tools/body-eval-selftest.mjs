// 体型求值器自检（node，无依赖）：只读 wwwroot/data/body-sliders.json + body-eval.js。
// 跑法：node tools/body-eval-selftest.mjs   （check.sh 第 3 步里会跑）
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  evalTargets, ratioOf, ratioOfValue, internalOf, rangeOf, sliderOf, scaledQuat, HEIGHT_KEY,
  tableBoneNames, inheritBoneNames, localOf, diag3,
} from '../src/DD2OutfitEditor/wwwroot/js/viewer/body-eval.js';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const catalog = JSON.parse(fs.readFileSync(
  path.join(root, 'src/DD2OutfitEditor/wwwroot/data/body-sliders.json'), 'utf8'));

let pass = 0, fail = 0;
function check(name, ok, detail) {
  if (ok) { pass++; return; }
  fail++;
  console.log('FAIL ' + name + (detail !== undefined ? ' — ' + detail : ''));
}
function near(a, b, tol = 1e-6) { return typeof a === 'number' && typeof b === 'number' && Math.abs(a - b) <= tol; }
function nearArr(a, b, tol = 1e-6) {
  return Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((v, i) => near(v, b[i], tol));
}
function neutralValues() {
  const v = {};
  for (const s of catalog.sliders) v[s.key] = s.neutral;
  return v;
}
function jointOf(slider, gender, name) {
  return (slider.joints[gender] || []).find(j => j.name === name) || null;
}

// ---- 目录本身 ----
check('catalog.version', catalog.version === 2, catalog.version);
check('catalog.count', catalog.sliders.length === 36, catalog.sliders.length);
const height = sliderOf(catalog, HEIGHT_KEY);
check('height.source_range', height && nearArr(height.source_range, [140, 180, 215]), height && height.source_range);
// 游戏 UI 范围 min/max（绿段）+ 工具范围 range{F,M}（量程按 gain 折回 UI）+ gain{F,M} + step；clamp 已删
check('height.ui', height && height.min === 160 && height.max === 215 && height.step === 1 && height.gain.F === 1 && height.gain.M === 1
  && nearArr(height.range.F, [140, 215]) && nearArr(height.range.M, [140, 215]));
const bustDist = sliderOf(catalog, 'Core_Torso_Bust__Distance');
check('bustDist.ui', bustDist && bustDist.min === 0 && bustDist.max === 100 && bustDist.step === 0.5 && bustDist.gain.F === 1
  && nearArr(bustDist.range.F, [-100, 100]) && nearArr(bustDist.range.M, [-100, 100]),
  bustDist && JSON.stringify([bustDist.min, bustDist.max, bustDist.range, bustDist.step]));
const bustSize0 = sliderOf(catalog, 'Core_Torso_Bust__Size');
check('bustSize.gain', bustSize0 && near(bustSize0.gain.F, 0.209, 1e-3) && near(bustSize0.gain.M, 0.268, 1e-3)
  && nearArr(bustSize0.range.F, [-479, 479]) && nearArr(bustSize0.range.M, [-374, 374]),
  bustSize0 && JSON.stringify([bustSize0.gain, bustSize0.range]));
check('catalog.noClamp', catalog.sliders.every(s => !('clamp' in s) && !('ui_range' in s)));
check('catalog.gainRangeAll', catalog.sliders.every(s => s.gain && s.gain.F > 0 && s.gain.M > 0 && Array.isArray(s.range.F) && s.range.F.length === 2 && Array.isArray(s.range.M) && s.range.M.length === 2),
  catalog.sliders.filter(s => !(s.gain && Array.isArray(s.range && s.range.F))).map(s => s.key));
check('catalog.stepOrDefault', catalog.sliders.every(s => typeof s.step === 'number' && s.step > 0),
  catalog.sliders.filter(s => !(typeof s.step === 'number' && s.step > 0)).map(s => s.key));
const waist = sliderOf(catalog, 'General_Height_Torso__Length');
check('waist.visible', waist && waist.hidden === false && waist.category === 'body');
check('waist.key', waist && waist.hash === 3845860653);
const heightAdjust = sliderOf(catalog, 'General_Height_Height__Adjust');
check('heightAdjust.hidden', heightAdjust && heightAdjust.hidden === true && heightAdjust.joints.F.length === 55 && heightAdjust.joints.M.length === 54);
const fatUpper = sliderOf(catalog, 'General_Fat_Upper');
check('fatUpper.no-joints', fatUpper && fatUpper.joints.F.length === 0 && fatUpper.joints.M.length === 0);
check('fatUpper.drives', fatUpper && fatUpper.drives.join() === 'General_Fat_Upper_Mass,General_Fat_Upper_Subcutaneous', fatUpper && fatUpper.drives);
check('muscleBoth.removed', !sliderOf(catalog, 'General_Muscle_Both') && !catalog.sliders.some(x => x.label === '肌肉程度'));

// ---- 全默认 ≡ rest（求值器不出任何骨条目、heightFactor=1） ----
for (const g of ['F', 'M']) {
  const r = evalTargets(catalog, g, neutralValues());
  check('neutral.bones.' + g, r.bones.size === 0, r.bones.size);
  check('neutral.heightFactor.' + g, r.heightFactor === 1, r.heightFactor);
}

// ---- 分段 _Ratio（default 把量程切成两半，分母不同） ----
check('ratio.height.215', near(ratioOf(catalog, 'F', height, 215), 1));
check('ratio.height.180', ratioOf(catalog, 'F', height, 180) === 0);
check('ratio.height.160', near(ratioOf(catalog, 'F', height, 160), -0.5));   // UI 下界 160 → (160-180)/(180-140)
check('ratio.height.internal.140', near(ratioOfValue(height, 140), -1));

// ---- 身高 215（女）：104 骨全 1.193、Hip 位移、脸部骨不在条目里（由 body.js 保持 rest 继承） ----
{
  const v = neutralValues(); v[HEIGHT_KEY] = 215;
  const r = evalTargets(catalog, 'F', v);
  const us = jointOf(height, 'F', 'L_Leg_Lower').upper.s;
  const hipT = jointOf(height, 'F', 'Hip').upper.t;
  check('height215.heightFactor', near(r.heightFactor, 215 / 180, 1e-9), r.heightFactor);
  check('height215.bones', r.bones.size === 104, r.bones.size);
  let allS = true, sumT = 0;
  for (const b of r.bones.values()) {
    if (!nearArr(b.s, us, 1e-9)) allS = false;
    sumT += Math.abs(b.t[0]) + Math.abs(b.t[1]) + Math.abs(b.t[2]);
  }
  check('height215.all-uniform', allS);
  check('height215.hip-t', nearArr(r.bones.get('Hip').t, hipT, 1e-9), JSON.stringify(r.bones.get('Hip').t));
  check('height215.unlisted-facial', !r.bones.has('FacialJnt_Face'));
  void sumT;
}

// ---- 身高 215（男）：121 骨 ----
{
  const v = neutralValues(); v[HEIGHT_KEY] = 215;
  const r = evalTargets(catalog, 'M', v);
  check('height215.bones.M', r.bones.size === 121, r.bones.size);
}

// ---- 腰高（UI +100 = 内部 −100 → lower 端点）：22 骨 x 轴，Hip 位移 ----
{
  const v = neutralValues(); v[waist.key] = 100;
  const r = evalTargets(catalog, 'F', v);
  check('waist.internal', near(internalOf(catalog, 'F', waist, 100), -100));
  check('waist.bones', r.bones.size === 22, r.bones.size);
  let xOnly = true;
  const xs = new Set();
  for (const b of r.bones.values()) {
    if (!near(b.s[1], 1, 1e-9) || !near(b.s[2], 1, 1e-9)) xOnly = false;
    xs.add(+b.s[0].toFixed(4));
  }
  check('waist.x-only', xOnly);
  const allowedLower = new Set(waist.joints.F.map(j => +j.lower.s[0].toFixed(4)));
  check('waist.x-set', [...xs].every(x => allowedLower.has(x)), [...xs].join(','));
  const hipLower = jointOf(waist, 'F', 'Hip').lower.t;
  check('waist.hip-t', nearArr(r.bones.get('Hip').t, hipLower, 1e-9), JSON.stringify(r.bones.get('Hip').t));
  const spineLower = jointOf(waist, 'F', 'Spine_2').lower.s[0];
  check('waist.spine.s', near(r.bones.get('Spine_2').s[0], spineLower, 1e-9));
}

// ---- 腰高（UI −100 = 内部 +100 → upper 端点） ----
{
  const v = neutralValues(); v[waist.key] = -100;
  const r = evalTargets(catalog, 'F', v);
  const hipUpper = jointOf(waist, 'F', 'Hip').upper.t;
  check('waist-neg.hip-t', nearArr(r.bones.get('Hip').t, hipUpper, 1e-9));
  const spineUpper = jointOf(waist, 'F', 'Spine_2').upper.s[0];
  check('waist-neg.spine.s', near(r.bones.get('Spine_2').s[0], spineUpper, 1e-9));
}

// ---- 胸部聚拢：UI −100..100 ↔ 内部 100..−100（ui2f = [-1,0]；游戏 UI 拖动只到 0..100，见 ui_range） ----
{
  const bust = sliderOf(catalog, 'Core_Torso_Bust__Distance');
  check('bustDist.ui100', near(internalOf(catalog, 'F', bust, 100), -100, 1e-9));
  check('bustDist.ui0', near(internalOf(catalog, 'F', bust, 0), 0, 1e-9));
}

// ---- gain（UI ±100 实际走完量程的几成，实测中位数）：女胸围 F 0.209 / M 0.268 ----
// UI 100 → 内部 20.9 → ratio 0.209（游戏里拖到 UI 满只走完量程的 21%）；UI 479（工具上限）→ 内部 100 → ratio 1。
{
  const bustSize = sliderOf(catalog, 'Core_Torso_Bust__Size');
  check('gain.bustSize.rangeOf', nearArr(rangeOf(bustSize, 'F'), [-479, 479]) && nearArr(rangeOf(bustSize, 'M'), [-374, 374]));
  check('gain.bustSize.F.100', near(internalOf(catalog, 'F', bustSize, 100), 20.9, 1e-9));
  check('gain.bustSize.F.ratio', near(ratioOf(catalog, 'F', bustSize, 100), 0.209, 1e-9));
  check('gain.bustSize.F.max', near(internalOf(catalog, 'F', bustSize, 479), 100, 1e-9));
  check('gain.bustSize.M.100', near(internalOf(catalog, 'M', bustSize, 100), 26.8, 1e-9));
  const v = neutralValues(); v[bustSize.key] = 100;
  const r = evalTargets(catalog, 'F', v);
  const first = bustSize.joints.F[0];
  const expect = 1 + (first.upper.s[0] - 1) * 0.209;
  check('gain.bustSize.s', near(r.bones.get(first.name).s[0], expect, 1e-9),
    `${r.bones.get(first.name).s[0]} vs ${expect}`);
  // 工具上限（比例到 1.0）→ upper 端点
  const vmax = neutralValues(); vmax[bustSize.key] = 479;
  const rmax = evalTargets(catalog, 'F', vmax);
  check('gain.bustSize.max.s', near(rmax.bones.get(first.name).s[0], first.upper.s[0], 1e-9));
}

// ---- 父项 0 骨：拖它不出任何骨条目（值传播在 C# MannequinPanel 按 drives 做） ----
{
  const v = neutralValues(); v[fatUpper.key] = 100;
  const r = evalTargets(catalog, 'F', v);
  check('fatUpper.no-effect', r.bones.size === 0, r.bones.size);
}

// ---- 旋转：端点四元数按 |R| 缩放 ----
{
  check('quat.identity', nearArr(scaledQuat([0, 0, 0, 1], 0.7), [0, 0, 0, 1]));
  const q90z = [0, 0, Math.SQRT1_2, Math.SQRT1_2];
  const half = scaledQuat(q90z, 0.5);
  const s45 = Math.sin(Math.PI / 8), c45 = Math.cos(Math.PI / 8);
  check('quat.half', nearArr(half, [0, 0, s45, c45], 1e-9), JSON.stringify(half));
}

// ---- 表内骨 / 随父头骨 / 落 local 的规则（body.js 逐骨调 localOf，A 写进 skin 的 boneInverses）----
{
  const tb = tableBoneNames(catalog);
  const ib = inheritBoneNames(catalog);
  check('tableBones.hasBody', tb.has('Hip') && tb.has('Spine_0') && tb.has('Neck_0') && tb.has('Head_0'));
  check('tableBones.noAux', !tb.has('FacialJnt_Face') && !tb.has('L_Eye') && !tb.has('C_Jaw') && !tb.has('L_Breast'));
  check('inheritBones.head', ib.has('FacialJnt_Face') && ib.has('L_Eye') && ib.has('C_Jaw') && ib.has('C_Tongue_0'));
  check('inheritBones.notBody', !ib.has('L_Breast') && !ib.has('Hip') && !ib.has('Spine_0'));
  check('inheritBones.count', ib.size === 202, ib.size);

  const diagOf = (A) => [A[0][0], A[1][1], A[2][2]];
  const rest = { p: [0, 0, 0.2], s: [1, 1, 1], q: [0, 0, 0, 1] };

  // 腰高 +100（UI）→ 内部 −100 → Spine 0.8615：Spine 自己 A=diag(0.8615,1,1)；子骨偏移被父骨 A 推开
  const s0 = localOf(rest, { s: [0.8615, 1, 1], t: [0, 0, 0], q: [0, 0, 0, 1] }, null, false);
  check('local.spine0.A', nearArr(diagOf(s0.A), [0.8615, 1, 1]) && nearArr(s0.s, [1, 1, 1]), JSON.stringify(diagOf(s0.A)));
  // 表内骨但没被腰高点名（Neck_0/Head_0/锁骨…）：A=I → 头不变形、肩不变宽；偏移被父骨 A 推开（躯干变短）
  const neckRest = { p: [0.2, 0, 0], s: [1, 1, 1], q: [0, 0, 0, 1] };
  const neck = localOf(neckRest, null, diag3([0.8615, 1, 1]), false);
  check('local.neck.A', nearArr(diagOf(neck.A), [1, 1, 1]), JSON.stringify(diagOf(neck.A)));
  check('local.neck.offset', near(neck.p[0], 0.2 * 0.8615, 1e-9), JSON.stringify(neck.p));
  // 身体 aux（胸/Offset 助手）：A=I 且不随父
  const breast = localOf(rest, null, diag3([0.8615, 1, 1]), false);
  check('local.breast.A', nearArr(diagOf(breast.A), [1, 1, 1]));
  // 头网格随父骨（眼/唇…）：A = 父骨 A（换到自己的轴里；rest 轴一致时就是同一个对角阵）
  const aux = localOf(rest, null, diag3([1.193, 1.193, 1.193]), true);
  check('local.aux.inherit', nearArr(diagOf(aux.A), [1.193, 1.193, 1.193]) && nearArr(aux.s, [1, 1, 1]));
  // 身高 215：表内骨点名 1.193；位置被父骨 A 推开（0.2 × 1.193）
  const head = localOf(rest, { s: [1.193, 1.193, 1.193], t: [0, 0, 0], q: [0, 0, 0, 1] }, diag3([1.193, 1.193, 1.193]), false);
  check('local.height.A', nearArr(diagOf(head.A), [1.193, 1.193, 1.193]) && nearArr(head.s, [1, 1, 1]));
  check('local.height.offset', near(head.p[2], 0.2 * 1.193, 1e-9));
  // 体型表的位移 t 直接就是父系位移（实测 local dp == 表 t）：rest 绕 z 转 90° 也不旋转 t
  const quarter = [0, 0, Math.SQRT1_2, Math.SQRT1_2];
  const bodyT = localOf({ p: [0, 0, 0], s: [1, 1, 1], q: quarter }, { s: [1, 1, 1], t: [1, 0, 0], q: [0, 0, 0, 1] }, null, false);
  check('local.t.parent-frame', nearArr(bodyT.p, [1, 0, 0], 1e-9), JSON.stringify(bodyT.p));
  // 脸部表（Face_ 滑块）的位移 t 在骨自己的 rest 局部系里 → 先经 R_local 旋到父系
  const faceT = localOf({ p: [0, 0, 0], s: [1, 1, 1], q: quarter }, { s: [1, 1, 1], t: [1, 0, 0], q: [0, 0, 0, 1], faceFrame: true }, null, false);
  check('local.t.face-frame', nearArr(faceT.p, [0, 1, 0], 1e-9), JSON.stringify(faceT.p));
  // 真实 FacialJnt_Face：rest q = 绕 z −90°（自己 y = 父系 −x），脸部位置 t=(0,−0.00448,0) → 父系 (−0.00448,0,0)
  const fq = [0, 0, -Math.SQRT1_2, Math.SQRT1_2];
  const faceUp = localOf({ p: [0, 0, 0], s: [1, 1, 1], q: fq }, { s: [1, 1, 1], t: [0, -0.00448, 0], q: [0, 0, 0, 1], faceFrame: true }, null, false);
  check('local.t.facial-face', nearArr(faceUp.p, [-0.00448, 0, 0], 1e-9), JSON.stringify(faceUp.p));
  // 头网格「随父」骨自己被滑块点名（脸部表 FacialJnt_Face：只有位移、无缩放）时，头骨的缩放不能丢
  const faceEnt = { s: [1, 1, 1], t: [0, 0, 0], q: [0, 0, 0, 1], faceFrame: true };
  const inhEnt = localOf({ p: [0, 0, 0], s: [1, 1, 1], q: [0, 0, 0, 1] }, faceEnt, diag3([1.193, 1.193, 1.193]), true);
  check('local.inherit+ent.scale', nearArr(diagOf(inhEnt.A), [1.193, 1.193, 1.193]), JSON.stringify(diagOf(inhEnt.A)));
  // 自己被点名的缩放叠在继承缩放之上（头 1.193 × 自己 x 1.1 → x 1.3123，其余 1.193）
  const inhEnt2 = localOf({ p: [0, 0, 0], s: [1, 1, 1], q: [0, 0, 0, 1] }, { s: [1.1, 1, 1], t: [0, 0, 0], q: [0, 0, 0, 1] }, diag3([1.193, 1.193, 1.193]), true);
  check('local.inherit+ent.mult', nearArr(diagOf(inhEnt2.A), [1.193 * 1.1, 1.193, 1.193], 1e-9), JSON.stringify(diagOf(inhEnt2.A)));
  // 「随父」缩放要换到自己的轴里：父 A=diag(1.1,1,1)（沿父 x 拉伸）、子自己的 x = 父 y（rest 绕 z 90°）
  // → 子在**自己的 y** 上被拉伸：A = diag(1, 1.1, 1)（不是 diag(1.1,1,1)）
  const inh = localOf({ p: [0, 0, 0], s: [1, 1, 1], q: quarter }, null, diag3([1.1, 1, 1]), true);
  check('local.inherit.reorient', nearArr(diagOf(inh.A), [1, 1.1, 1], 1e-9) && near(inh.A[0][1], 0, 1e-9) && near(inh.A[1][0], 0, 1e-9),
    JSON.stringify(inh.A));
  // Hip 腰高位移（Hip 的父是 root，A=I，rest 轴与世界一致）
  const hip = localOf(rest, { s: [1, 1, 1], t: [0, 0.072861, 0], q: [0, 0, 0, 1] }, null, false);
  check('local.hip.t', near(hip.p[1], 0.072861, 1e-9));

  // 模拟一整条腰高链（Spine_0 → Spine_1 → Neck_0 → Head_0 与 FacialJnt_Face`，rest 轴一致）
  const chain = [['Spine_0'], ['Spine_1'], ['Neck_0'], ['Head_0'], ['FacialJnt_Face']];
  let parentA = null;
  const worldA = {};
  for (const [name] of chain) {
    const ent = name.startsWith('Spine') ? { s: [0.8615, 1, 1], t: [0, 0, 0], q: [0, 0, 0, 1] } : null;
    const loc = localOf({ p: [0, 0, 0.2], s: [1, 1, 1], q: [0, 0, 0, 1] }, ent, parentA, ib.has(name));
    worldA[name] = diagOf(loc.A);
    parentA = loc.A;
  }
  check('chain.spine', nearArr(worldA.Spine_0, [0.8615, 1, 1]) && nearArr(worldA.Spine_1, [0.8615, 1, 1]));
  check('chain.head', nearArr(worldA.Neck_0, [1, 1, 1]) && nearArr(worldA.Head_0, [1, 1, 1]));
  check('chain.facial', nearArr(worldA.FacialJnt_Face, [1, 1, 1]));
}

console.log(`${pass} passed, ${fail} failed`);
process.exit(fail === 0 ? 0 : 1);
