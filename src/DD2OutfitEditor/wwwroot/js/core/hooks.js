/* 由 main.js 在启动时注入，供底层模块回调上层重绘，避免 import 环 */
export const hooks = {
  renderEditor: () => {},
  renderList: () => {},
  renderStatus: () => {},
  initMannequin: () => {},
  refreshJson: () => {},
  updateEditedMarks: () => {},
  renderMannequin: () => {},
  renderActionBar: () => {},
  fillCats: () => {},
  selectStyle: () => {},
  syncSlotSelects: () => {},
  mannequinActive: () => false,
  refreshMannequinVisibility: () => {},
  currentMask: () => null,
  hideWholePart: () => {},
  filterOf: () => ({}),
};
