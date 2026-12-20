'use strict';
/* 3.4 单 clip 播放：C# /api/mot 只给扁平关键帧（t 已换算成秒），
   这里只做 THREE.AnimationClip 装配与播放，不做解析、不写导出数据。

   边界：
   - 动画状态（在播哪段、时间、暂停）属于视觉状态，留在 JS，不进 MannequinState。
   - 只写 Bone 的 local TRS；不碰材质、可见性、权重。
   - 根骨位移第一版丢弃（假人原地待机，否则会走出取景）。

   每帧顺序由 island 统一调度：body.applyTo → anim.update → chain.update → render。 */

let rootRef = null;
let rootSig = null;             // 骨架签名（目前是 character.generation）：root 对象可能被复用，单看身份不够
let mixer = null;
let action = null;
let currentName = null;         // clip 名（motlist#motion）
let currentMot = null;          // { name: 动作集, motion: 下标 } —— 续播要用原始入参
let paused = false;
/* 计数口径（UI 上要能对得上账）：
   tracks         = clip 里的轨道总数（同一根骨可以有 t + r 两条）
   uniqueBones    = 轨道涉及的唯一骨名数
   tracksBound    = 成功绑到骨上的轨道数
   missingBones   = 骨表里找不到的骨名数（每根可能带 2 条轨道）
   missingTracks  = 因缺骨被跳过的轨道数
   droppedRoot    = 主动丢弃的根骨位移轨道数
   tracksBound + missingTracks + droppedRoot + skipped = tracks */
let lastReport = {
  name: null, motion: null, duration: 0, running: false,
  tracks: 0, uniqueBones: 0, tracksBound: 0, missingBones: 0, missingTracks: 0,
  missing: [], droppedRoot: 0, skipped: 0, error: null,
};

export function attachRoot(root, resume = null, signature = null) {
  // 同一棵骨树才 no-op：root 身份相同但 generation 变了（骨树内部重建）也必须重绑
  if (rootRef === root && rootSig === signature) return;
  stop();                                 // 换骨树（性别/骨架变化）才重建
  rootRef = root || null;
  rootSig = rootRef ? signature : null;
  mixer = rootRef ? new THREE.AnimationMixer(rootRef) : null;
  if (resume && rootRef) {
    // 恢复失败（动作集/轨道没了）就停在 T-pose，inspect 里带 error
    void play(resume.name, resume.motion, { time: resume.time, paused: resume.paused });
  }
}

export function update(dt) {
  if (mixer && action && !paused) mixer.update(dt);
}

export function root() { return rootRef; }
export function signature() { return rootSig; }

/* 续播快照：只有真的在播（有 action）才返回，避免把「停掉的旧状态」带进重建。 */
export function captureState() {
  if (!action || !currentMot) return null;
  return {
    name: currentMot.name,
    motion: currentMot.motion,
    time: action.time,
    paused: paused || !action.isRunning(),
  };
}

export function playing() {
  return !!action && action.isRunning();
}

export function inspect() {
  return {
    ...lastReport,
    running: playing(),
    paused,
    time: action ? +action.time.toFixed(3) : 0,
  };
}

/* 根骨 = 挂在骨树顶层、父不是 Bone 的骨（DD2 是 `root`）。这些骨的位移丢弃。 */
function isRootBone(bone) {
  return !bone?.parent || !bone.parent.isBone;
}

function valuesOf(track) {
  // kind: t/s = Vector3，r = Quaternion；REE-Lib 已经展开成扁平数组
  return track.keys.flatMap(key => (key.v || []).map(Number));
}

function timesOf(track) {
  return track.keys.map(key => Number(key.t) || 0);
}

export async function play(name, motion, opts = null) {
  if (!name) return fail('no_name');
  if (!rootRef || !mixer) return fail('no_skeleton');

  let data;
  try {
    const url = '/api/mot?name=' + encodeURIComponent(name) +
      (motion == null ? '' : '&motion=' + encodeURIComponent(motion));
    const res = await fetch(url);
    data = res.ok ? await res.json() : null;
  } catch (e) {
    data = null;
  }
  if (!data) return fail('mot_not_found');
  if (data.error) return fail(data.error);
  if (!Array.isArray(data.tracks) || !data.tracks.length) return fail('no_tracks');

  const tracks = [];
  const missing = new Set();
  const allBones = new Set();
  let hits = 0;
  let droppedRoot = 0;
  let skipped = 0;
  let missingTracks = 0;

  for (const track of data.tracks) {
    allBones.add(track.bone);
    const bone = rootRef.getObjectByName(track.bone);
    if (!bone) { missing.add(track.bone); missingTracks++; continue; }

    const times = timesOf(track);
    const values = valuesOf(track);
    if (!times.length || !values.length) { skipped++; continue; }

    const prop = track.kind === 'r' ? 'quaternion' : track.kind === 's' ? 'scale' : 'position';
    if (prop === 'position' && isRootBone(bone)) { droppedRoot++; continue; }

    const perKey = prop === 'quaternion' ? 4 : 3;
    if (values.length !== times.length * perKey) { skipped++; continue; }

    const path = bone.name + '.' + prop;
    if (prop === 'quaternion') tracks.push(new THREE.QuaternionKeyframeTrack(path, times, values));
    else tracks.push(new THREE.VectorKeyframeTrack(path, times, values));
    hits++;
  }

  if (!tracks.length) return fail('no_bindable_tracks');

  const clip = new THREE.AnimationClip(
    name + (motion == null ? '' : '#' + motion),
    Math.max(0.01, Number(data.duration) || Math.max(...tracks.map(t => t.times[t.times.length - 1] || 0))),
    tracks);

  mixer.stopAllAction();
  action = mixer.clipAction(clip);
  // hold = 一次性姿势（blend_pose_turn/walk 这种）：播完把最后一帧钉住，
  // 否则循环回第 0 帧会闪回 T-pose。普通动作照旧循环。
  const hold = !!(opts && opts.hold);
  action.setLoop(hold ? THREE.LoopOnce : THREE.LoopRepeat, hold ? 1 : Infinity);
  action.clampWhenFinished = hold;
  action.reset();

  // 续播：从记录的时间开始；paused 时不推进（UI 目前没有暂停键，字段留给换装/性别重建用）
  const at = opts && Number.isFinite(opts.time) ? Math.max(0, opts.time) % Math.max(0.01, clip.duration) : 0;
  action.time = at;
  paused = !!(opts && opts.paused);
  action.play();
  action.paused = paused;
  if (paused) mixer.update(0);   // 暂停也要把姿势摆到 at 的位置

  currentName = clip.name;
  currentMot = { name, motion };
  lastReport = {
    name: clip.name, motion: motion == null ? null : motion,
    duration: +clip.duration.toFixed(3),
    tracks: data.tracks.length, uniqueBones: allBones.size,
    tracksBound: hits, missingBones: missing.size, missingTracks,
    missing: [...missing].slice(0, 40), droppedRoot, skipped, error: null,
  };
  return { ok: true, ...inspect() };
}

function fail(error) {
  // 加载/装配失败时要把上一段动画停干净并回 rest，否则 UI 会显示 error 但模型还在动
  if (mixer) mixer.stopAllAction();
  action = null;
  currentName = null;
  currentMot = null;
  paused = false;
  resetBones();
  lastReport = {
    name: null, motion: null, duration: 0, running: false,
    tracks: 0, uniqueBones: 0, tracksBound: 0, missingBones: 0, missingTracks: 0,
    missing: [], droppedRoot: 0, skipped: 0, error,
  };
  return { ok: false, error };
}

function resetBones() {
  if (!rootRef) return;
  rootRef.traverse(o => {
    const r = o.userData && o.userData.__dd2Rest;
    if (!o.isBone || !r) return;
    o.position.fromArray(r.p);
    o.quaternion.fromArray(r.q);
    o.scale.fromArray(r.s);
  });
  rootRef.updateMatrixWorld(true);
}

/* 关动画：stopAllAction 之后必须按 rest 复写所有骨——
   只 setTime(0) 不会复位「clip 里没有轨道」的骨。 */
export function stop() {
  if (mixer) mixer.stopAllAction();
  action = null;
  currentName = null;
  currentMot = null;      // 停掉就清掉续播来源，避免后续重建把动画「复活」
  paused = false;
  resetBones();
  lastReport = { ...lastReport, running: false, error: null };
  return true;
}

export function current() { return currentName; }
