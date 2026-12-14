/**
 * 兼容入口：道具构造已迁到内容层 `content/props/`（05-B）。
 *
 * 保留本文件是为了不打断既有调用面（`pipeline/bake.ts`、`actions/kinds.ts`、
 * `bake/assemble.ts` 与 `@scene-bake` 对外导出）；实现与登记全部在内容层，
 * 框架包不 import 具体道具，依赖方向为 content → framework。
 */

export { createBuiltinProps, propBatchKey } from "../../content/props/index.js";
export type { BuiltinProps, PropBuilderEntry, PropEmit, PropParamSchema } from "../../content/props/index.js";
