/**
 * 过渡兼容层：折线内核已迁入 `./math/polyline.js`。
 *
 * 保留本模块是为了不打破既有 `./polyline.js` 引用；新代码应直接从 `math/polyline.js` 引入。
 * 待批次 3 目录分层完成后，这里的 re-export 会被移除、引用直接指向 math 层。
 */
export {
  polylineLength,
  resampleByArcLength,
  cumulativeLength,
  pointAtArcLength,
} from "./math/polyline.js";
export type { Row, CumulativeLength } from "./math/polyline.js";
