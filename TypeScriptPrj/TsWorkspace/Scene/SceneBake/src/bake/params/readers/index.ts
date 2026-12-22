/**
 * 参数读取层统一出口（E 层）。
 *
 * 子模块分工：
 * - `shared.ts`：通用标量/尺寸/材质/圆角/点列读取与环向段数档位表；
 * - `geometry.ts`：lathe 剖面 / sweep 脊线与半径 / 挤出轮廓；
 * - `section.ts`：截面轮廓（超椭圆 + 前后不对称 + 环向谐波）；
 * - `surface.ts`：ripple / plates / pleats / 布板 sections / warp / 环向取点档位；
 * - `sweep.ts` / `lathe.ts`：按 kind 组装几何选项对象。
 *
 * 本层只做 unknown → 类型化 Options；不实现插值/选站/采样，不产几何。
 */

export {
  ringSegments,
  readNumber,
  readSize,
  readMaterialId,
  readBevel,
  readBulge,
  readSegments,
  readPoint,
  readRingSampling,
  type RingSampling,
} from "./shared.js";
export {
  readProfile,
  readSpine,
  readSweepRadii,
  readOutline,
} from "./geometry.js";
export { readSection, readCoefficient } from "./section.js";
export {
  readRipple,
  readPlates,
  readPleats,
  readPanelOutline,
  readPanel,
  readRingSpacing,
  readWarp,
} from "./surface.js";
export { readWidthAxis, readNormalMode, readRefineParam, sweepOptions } from "./sweep.js";
export { latheOptions } from "./lathe.js";
