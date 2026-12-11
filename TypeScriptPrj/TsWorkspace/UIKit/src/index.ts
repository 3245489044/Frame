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
 *
 * 源码按职责分六层（依赖只能从上往下，见 docs/04-能力分层.md）：
 *   spec   类型/常量/token 解析 —— 不依赖任何层
 *   expand 组件展开、资源表解析 —— 只依赖 spec
 *   layout 度量、文本宽度、布局求解 —— 依赖 spec/expand
 *   paint  帧差分落地 —— 只认帧，不认识主题
 *   render DOM 表面、舞台、预览页 —— 依赖 layout/paint
 *   check  校验与门禁 —— 只读帧，不回写
 */

export * from './spec/types.js';
export * from './spec/constants.js';
export * from './spec/tokens.js';

export * from './expand/components.js';
export * from './expand/layers.js';
export * from './expand/assets.js';

export * from './layout/measure.js';
export * from './layout/text.js';
export * from './layout/solve.js';

export * from './paint/paint.js';

export * from './check/validate.js';
export * from './check/gates.js';

export * from './render/dom.js';
export * from './render/preview.js';
export * from './render/stage.js';