/**
 * IR 内核（SceneFramework · 引擎无关）：
 *   - schema：统一属性契约（RNA 层）
 *   - expr：统一表达式内核（字符串表达式 + 算子树）
 *   - graph：显式依赖图 + 节点级内容寻址缓存 + 反向索引
 *   - modifiers：ModifierRegistry（修改器栈）
 *   - assets：AssetId / OverrideSet / 资产解析
 */

export * from "./schema.js";
export * from "./expr.js";
export * from "./graph.js";
export * from "./modifiers.js";
export * from "./assets.js";
export * from "./contract/index.js";