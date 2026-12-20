/* 退出/切换场景时清场：装配本身只有一份（island:showMannequin），这里不另开入口。 */

import { show } from './scene.js';

/* opt = { name, material?, subName?, subMaterial?, mask?, hidden?: Set<gid>, focus?: gid } */

/* 某个网格有哪些组（调用方只拿 gid 数组，不碰网格结构） */

/* 清掉预览（退出批量时用） */
export function clearPreview() {
  show('edit', []);
}
