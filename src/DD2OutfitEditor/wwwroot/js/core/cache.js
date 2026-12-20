'use strict';
/* 3D 资源缓存：带字节/条数预算的 LRU。
   规则：
   - 缓存只负责「持有资源」和「按预算淘汰」，不 import state / scene / three；
   - 引用保护由 scene.js 注入 referenceProvider（当前 root 下实际用到的资源集合）；
   - 淘汰时的真正释放交给 onEvict（贴图 texture.dispose()，几何 geometry.dispose()）。 */

/* 收集当前场景材质里引用到的贴图。
   MeshStandardMaterial 的贴图大多在 map/normalMap/aoMap/... 这些自有属性上，
   这里不维护白名单，直接扫材质自有属性；MaskMap 这类只进 shader uniform 的贴图，
   由 mesh.js 记到 material.userData 里一起收集。 */
function addTexture(refs, value, depth = 0) {
  if (!value || depth > 4) return;
  if (value.isTexture) { refs.add(value); return; }
  if (Array.isArray(value)) {
    for (const item of value) addTexture(refs, item, depth + 1);
    return;
  }
  if (typeof value !== 'object') return;
  // 不往材质/场景对象里递归，避免顺着 parent 把整棵树扫进来
  if (value.isMaterial || value.isObject3D) return;
  for (const key of Object.keys(value)) addTexture(refs, value[key], depth + 1);
}

export function collectReferencedTextures(root) {
  const refs = new Set();
  if (!root?.traverse) return refs;

  root.traverse(object => {
    const material = object.material;
    if (!material) return;
    const materials = Array.isArray(material) ? material : [material];
    for (const mat of materials) {
      if (!mat) continue;
      for (const key of Object.keys(mat)) addTexture(refs, mat[key], 0);
      addTexture(refs, mat.userData, 0);
    }
  });

  return refs;
}

export function collectReferencedGeometries(root) {
  const refs = new Set();
  if (!root?.traverse) return refs;
  root.traverse(object => { if (object.geometry) refs.add(object.geometry); });
  return refs;
}

/* 通用 LRU：
   - maxBytes / maxEntries 任一超限就按访问顺序淘汰最旧条目；
   - resource 是被场景实际引用的对象（贴图/几何），用于引用保护；
   - pending 条目（尚未加载完的 Promise）不参与淘汰，避免把正在解析的资源踢掉。 */
const LruCache = class LruCache {
  constructor({
    maxBytes = Infinity,
    maxEntries = Infinity,
    label = 'cache',
    onEvict = null,
    referenceProvider = null,
    referenceTest = null,
  } = {}) {
    this.maxBytes = maxBytes;
    this.maxEntries = maxEntries;
    this.label = label;
    this._onEvict = onEvict;
    this._referenceProvider = referenceProvider;
    this._referenceTest = referenceTest;
    this._map = new Map();
    this._bytes = 0;
    this._trimming = false;
  }

  get size() { return this._map.size; }
  get bytes() { return this._bytes; }

  has(key) { return this._map.has(key); }
  peek(key) { return this._map.get(key)?.value; }
  entry(key) { return this._map.get(key); }

  get(key) {
    const entry = this._map.get(key);
    if (!entry) return undefined;
    this._moveToTail(entry);
    return entry.value;
  }

  set(key, value, opts = {}) {
    let entry = this._map.get(key);
    if (entry) this._bytes -= entry.bytes;
    else entry = { key, value, bytes: 0, resource: null, pending: false };

    entry.value = value;
    if (Object.prototype.hasOwnProperty.call(opts, 'bytes')) entry.bytes = opts.bytes || 0;
    if (Object.prototype.hasOwnProperty.call(opts, 'resource')) entry.resource = opts.resource || null;
    if (Object.prototype.hasOwnProperty.call(opts, 'pending')) entry.pending = !!opts.pending;

    this._bytes += entry.bytes;
    this._map.set(key, entry);
    this._moveToTail(entry);
    if (!opts.deferTrim) this.trim();
    return entry;
  }

  /* 仅当 key 仍映到同一个 value 时更新（防止异步加载完成时覆盖已被淘汰/替换的条目） */
  update(key, expectedValue, patch = {}) {
    const entry = this._map.get(key);
    if (!entry || entry.value !== expectedValue) return false;

    if (Object.prototype.hasOwnProperty.call(patch, 'bytes')) {
      this._bytes -= entry.bytes;
      entry.bytes = patch.bytes || 0;
      this._bytes += entry.bytes;
    }
    if (Object.prototype.hasOwnProperty.call(patch, 'resource')) entry.resource = patch.resource || null;
    if (Object.prototype.hasOwnProperty.call(patch, 'pending')) entry.pending = !!patch.pending;

    this._moveToTail(entry);
    if (!patch.deferTrim) this.trim();
    return true;
  }

  delete(key) {
    const entry = this._map.get(key);
    if (!entry) return false;
    this._map.delete(key);
    this._bytes -= entry.bytes;
    return true;
  }

  clear() {
    const entries = [...this._map.values()];
    this._map.clear();
    this._bytes = 0;
    for (const entry of entries) this._evict(entry);
  }

  setReferenceProvider(provider) {
    this._referenceProvider = provider || null;
  }

  trim(referenceOverride) {
    if (this._trimming) return;
    this._trimming = true;
    try {
      let refs = referenceOverride;
      if (refs === undefined) {
        refs = this._referenceProvider ? this._referenceProvider() : null;
      }

      let guard = this._map.size + 2;
      while (this._overLimit() && this._map.size && guard-- > 0) {
        let victim = null;
        const protectedKeys = [];

        for (const [key, entry] of this._map) {
          if (entry.pending) continue;                       // 正在加载，无法 dispose
          if (this._isReferenced(entry, refs)) {
            protectedKeys.push(key);
            continue;
          }
          victim = entry;
          break;
        }

        // 仍被场景引用的条目移到队尾（当作刚用过），但不 dispose
        for (const key of protectedKeys) {
          const entry = this._map.get(key);
          if (entry) this._moveToTail(entry);
        }

        if (!victim) break;
        this._map.delete(victim.key);
        this._bytes -= victim.bytes;
        this._evict(victim);
      }
    } finally {
      this._trimming = false;
    }
  }

  _overLimit() {
    return this._bytes > this.maxBytes || this._map.size > this.maxEntries;
  }

  _isReferenced(entry, refs) {
    if (!refs) return false;
    if (this._referenceTest) return !!this._referenceTest(entry, refs);
    return !!(entry.resource && refs.has(entry.resource));
  }

  _moveToTail(entry) {
    if (this._map.get(entry.key) === entry) this._map.delete(entry.key);
    this._map.set(entry.key, entry);
  }

  _evict(entry) {
    try { this._onEvict?.(entry, this); } catch { /* 释放失败不影响其它条目 */ }
  }
};

export { LruCache };
