/**
 * 过渡兼容层：样条内核已迁入 `./math/splines.js`。
 *
 * 保留本模块是为了不打破既有 `./coefficient.js` 引用；新代码应直接从 `math/splines.js` 引入。
 */
export { evalKnotSeries, type KnotSeries } from "./math/splines.js";
