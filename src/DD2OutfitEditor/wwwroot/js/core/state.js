/* 全局状态与 64 位掩码工具。
   规则：只有本文件持有 S；其它模块 import { S } 直接读写字段，
   不许在别处 new 一个状态对象，也不许把 S 存到 window 上。 */

import { LruCache } from './cache.js';

/* 3D 缓存预算：贴图按 DDS 压缩字节计，256 MB；几何数据按条数。
   调预算只改这里。 */
export const TEX_CACHE_BUDGET_MB = 256;
export const TEX_CACHE_BUDGET_BYTES = TEX_CACHE_BUDGET_MB * 1024 * 1024;
export const GEO_CACHE_MAX_ENTRIES = 64;
export const MDF_CACHE_MAX_ENTRIES = 256;

const disposeTexture = entry => {
  try { entry?.resource?.dispose?.(); } catch { /* 单个贴图释放失败不影响淘汰流程 */ }
};

const disposeGeometries = entry => {
  for (const geometry of (entry?.geometries || [])) {
    try { geometry?.dispose?.(); } catch { /* 单个几何释放失败不影响淘汰流程 */ }
  }
};

export const S = {
  status: null,
  styles: [], res: [],
  id2name: new Map(), name2id: new Map(),
  meshFiles: new Set(),       // /api/meshes：游戏里真实存在的网格（皮肤名不混进来）
  crossGender: true,          // 改一个性别时另一性别同步（顶栏开关，默认开）
  flags: {}, present: {},
  cat: 'Tops', gen: 'all', q: '',
  cur: null, part: null,
  hlScope: { kind: 'none' },   // 3D 高亮作用域（样式/网格/NPC / 无），由 ViewerPanel 推送
  texOn: true,                // 3D 显示贴图（假人控件「贴图」按钮，默认开；关掉只留分组色）
  mesh: null,
  meshName: null,
  meshMissing: null,        // null | 'sub' | 'none'
  meshFallback: false,
  groups: new Map(),        // gid -> [THREE.Mesh]
  hoverGid: null,
  matCand: new Map(),       // meshName -> [{mdf2,hit,total}]
  mdfByMesh: new Map(),     // meshName -> 决定用来套贴图的 mdf 名（'' = 找不到），每个网格只解析一次
  meshComp: new Map(),      // meshName -> {chain, clsp, gpuc}
  texCache: new LruCache({  // texKey -> Promise<THREE.Texture|null>，按压缩字节做 LRU
    maxBytes: TEX_CACHE_BUDGET_BYTES,
    label: 'tex',
    onEvict: disposeTexture,
  }),
  mdfCache: new LruCache({ maxEntries: MDF_CACHE_MAX_ENTRIES, label: 'mdf' }), // mdfName -> 材质表
  geoCache: new LruCache({ // meshName -> { value: /api/mesh 数据, geometries: [BufferGeometry] }
    maxEntries: GEO_CACHE_MAX_ENTRIES,
    label: 'geo',
    onEvict: disposeGeometries,
    referenceTest: (entry, refs) => (entry.geometries || []).some(g => refs.has(g)),
  }),
  origAll: [],              // 全部样式的原始值快照（导出差异用）
  mq: { g: null, hair: null, slots: {} },   // 假人：性别/头发/六槽位

  palette: [0x7fb2ff, 0x7fd18d, 0xe0a34a, 0xe06c6c, 0xb98cff, 0x54d6d0, 0xf2a6c0,
            0x9fd3ff, 0xc8e06a, 0xffa07a, 0xa0e0ff, 0xd4a6ff, 0x8ce0b0, 0xffd08a],
};

// 只有勾了「加载MOD」才算数：没勾时编辑器看的是原版，
// MME JSON 属于 MOD 的一部分，不该在这个状态下限制编辑。

export const CAT_PFX = { Tops: 'tops', Pants: 'pants', Helm: 'helm', Mantle: 'mantle', Facewear: 'facewear', Underwear: 'underwear' };
