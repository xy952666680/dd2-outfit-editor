/* 基础 DOM 与文案工具。所有模块都可以 import，本文件不依赖任何其它模块。 */

export const $ = (s, r) => (r || document).querySelector(s);
export const $$ = (s, r) => [...(r || document).querySelectorAll(s)];

export const el = (tag, cls, txt) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (txt != null) e.textContent = txt;
  return e;
};

/* 文案：旧页面的 i18n.js 已删除；Blazor 页面没有 #vmsg/#vstats 这些节点，
   这几个 T() 只在兜底路径用，取不到字典就直接返回键名（不抛异常）。 */
export const T = (k, v) => {
  const dict = typeof window !== 'undefined' ? window.__dd2I18N : null;
  if (!dict || typeof dict[k] !== 'string') return k;
  const s = dict[k];
  return v ? s.replace(/\{(\w+)\}/g, (m, name) => (v[name] != null ? v[name] : m)) : s;
};

/* 空贴图路径判断（NullWhite / NullBlack / NullNormal），纯字符串逻辑，与渲染层无关 */
export const isNullTexPath = p => !p || /NullWhite|NullBlack|NullNormal/i.test(p);
