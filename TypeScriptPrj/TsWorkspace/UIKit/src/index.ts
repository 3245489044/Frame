/**
 * UiKit：声明式 UI 的配方层 + 布局内核 + 门禁。
 *
 * 与 SceneBake 的分工完全对称：SceneBake 把配方烘成 GLB，UiKit 把配方烘成
 * 「绘制帧」；前者的判据是三角数/体积/包围盒，后者是溢出/对比度/命中尺寸。
 * 两者共享同一套工作流：写配方 → 烘焙 → 看图 → 读 verdict → 改配方。
 *
 * 硬约束：
 * 1. 布局与门禁是纯函数，Node 与浏览器给出同一串帧；
 * 2. 配方不含文案，只有数据绑定；
 * 3. 颜色/间距/字级只来自主题 token。
 */

export * from './types.js';
export * from './components.js';
export * from './tokens.js';
export * from './measure.js';
export * from './validate.js';
export * from './layout.js';
export * from './gates.js';
export * from './paint.js';
export * from './preview.js';
export * from './stage.js';
export * from './dom.js';