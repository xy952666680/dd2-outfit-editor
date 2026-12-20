'use strict';
// 数据通道：/api/* 的 JSON/二进制请求薄封装。
// 只保留 3D 岛（viewer/mesh.js）真正用到的三个端点；旧页面的 loadData/loadEdits
// 已随前端模块一起删除（Blazor 侧直接调 C# 服务）。

const getJSON = path =>
  fetch(path).then(r => r.json()).catch(e => ({ error: 'generic', detail: e.message }));

export const apiMesh = name => getJSON('/api/mesh?name=' + encodeURIComponent(name));
export const apiMdf = name => getJSON('/api/mdf?name=' + encodeURIComponent(name));

/* 贴图是原始 DDS 字节流，不能走 JSON：成功给 ArrayBuffer，失败给 null */
export async function apiTex(path) {
  const name = path.split('/').pop().replace(/\.tex\..*$/, '').replace(/\.tex$/i, '').toLowerCase();
  const r = await fetch('/api/tex?name=' + encodeURIComponent(name) + '&mips=3&path=' + encodeURIComponent(path));
  if (!r.ok) return null;
  return r.arrayBuffer();
}
