/**
 * 地面矩形 / 区间 / 高度场采样纯工具。
 *
 * 只操作 `GroundRect / GroundRange / 高度场`，不碰计划装配、不消费随机、不依赖地面契约类型的实现。
 * 契约类型仍由 `ground.ts` 定义；这里只做无状态的纯计算，便于单测与复用。
 */

import { clamp01, LAYOUT_EPS } from "../util/num.js";
import { bandCellKindOf, type CellBandKind } from "../terrain/bands.js";
import type {
  GroundField,
  GroundRamp,
  GroundRange,
  GroundRect,
  GroundSeat,
  GroundSite,
  GroundSurface,
} from "./ground.js";

const DEFAULT_CELL = 0.5;
const EPS = LAYOUT_EPS;

/** 多个矩形并成外包矩形；空数组返回退化矩形。 */
export function unionGroundRect(rects: readonly GroundRect[]): GroundRect {
  if (rects.length === 0) return { min: { x: 0, z: 0 }, max: { x: 0, z: 0 } };
  let minX = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxZ = -Infinity;
  for (const rect of rects) {
    if (rect.min.x < minX) minX = rect.min.x;
    if (rect.min.z < minZ) minZ = rect.min.z;
    if (rect.max.x > maxX) maxX = rect.max.x;
    if (rect.max.z > maxZ) maxZ = rect.max.z;
  }
  return { min: { x: minX, z: minZ }, max: { x: maxX, z: maxZ } };
}

export function groundRectContains(rect: GroundRect, x: number, z: number): boolean {
  return x >= rect.min.x && x <= rect.max.x && z >= rect.min.z && z <= rect.max.z;
}

export function groundRectArea(rect: GroundRect): number {
  return Math.max(0, rect.max.x - rect.min.x) * Math.max(0, rect.max.z - rect.min.z);
}

/** 区间取标高；`mid` 取区间中点（挖填平衡）。 */
export function seatValue(range: GroundRange, seat: GroundSeat): number {
  if (seat === "min") return range.min;
  if (seat === "max") return range.max;
  return (range.min + range.max) / 2;
}

/**
 * 候选占地的地形画像。
 *
 * `edge` 取占地外 `probe` 米的一圈（默认一个采样格）：平台边缘/外扩带已经落在圈外，
 * 量到的就是"楼真正站上去之后，脚边露出多少自然地面"。
 */
export function groundSiteOf(
  surface: GroundSurface,
  rect: GroundRect,
  probe = Math.max(1, surface.cell * 2.5),
): GroundSite {
  const range = surface.range(rect);
  const edge = ringRangeOf(surface, rect, probe);
  const mid = (range.min + range.max) / 2;
  // 压在哪些平台上、能不能被单块平台完整盖住：落位资格的硬条件（见 `crossesPadEdge`）。
  const touching: string[] = [];
  let covering = false;
  for (const pad of surface.plan.pads) {
    if (!groundRectsOverlap(pad.rect, rect)) continue;
    touching.push(pad.id);
    if (!covering && groundRectContainsRect(pad.rect, rect)) covering = true;
  }
  return {
    range,
    edge,
    drop: range.drop,
    midFill: Math.max(0, mid - edge.min),
    midCut: Math.max(0, edge.max - mid),
    maxSkirt: Math.max(0, range.max - edge.min),
    pads: touching,
    crossesPadEdge: touching.length > 0 && !covering,
  };
}

/** 两个矩形是否有正面积交叠（贴边不算）。 */
function groundRectsOverlap(a: GroundRect, b: GroundRect): boolean {
  return a.min.x < b.max.x && b.min.x < a.max.x && a.min.z < b.max.z && b.min.z < a.max.z;
}

/** `outer` 是否完整包住 `inner`（含贴边）。 */
function groundRectContainsRect(outer: GroundRect, inner: GroundRect): boolean {
  return (
    outer.min.x <= inner.min.x + EPS &&
    outer.min.z <= inner.min.z + EPS &&
    outer.max.x >= inner.max.x - EPS &&
    outer.max.z >= inner.max.z - EPS
  );
}

/** 沿矩形四边向外 `offset` 米的一圈高度区间（四角重复采样不影响 min/max）。 */
function ringRangeOf(surface: GroundSurface, rect: GroundRect, offset: number): GroundRange {
  const step = Math.max(0.5, surface.cell / 2);
  let min = Infinity;
  let max = -Infinity;
  let sum = 0;
  let count = 0;
  const add = (x: number, z: number): void => {
    const h = surface.heightAt(x, z);
    if (h < min) min = h;
    if (h > max) max = h;
    sum += h;
    count += 1;
  };
  for (let x = rect.min.x; x <= rect.max.x + EPS; x += step) {
    add(x, rect.min.z - offset);
    add(x, rect.max.z + offset);
  }
  for (let z = rect.min.z; z <= rect.max.z + EPS; z += step) {
    add(rect.min.x - offset, z);
    add(rect.max.x + offset, z);
  }
  if (count === 0) return { min: 0, max: 0, mean: 0, drop: 0 };
  return { min, max, mean: sum / count, drop: max - min };
}

function contains(rect: GroundRect, x: number, z: number): boolean {
  return x >= rect.min.x && x <= rect.max.x && z >= rect.min.z && z <= rect.max.z;
}

function areaOf(rect: GroundRect): number {
  return (rect.max.x - rect.min.x) * (rect.max.z - rect.min.z);
}

function distanceToRect(rect: GroundRect, x: number, z: number): number {
  const dx = Math.max(rect.min.x - x, 0, x - rect.max.x);
  const dz = Math.max(rect.min.z - z, 0, z - rect.max.z);
  return Math.hypot(dx, dz);
}

function rampHeight(ramp: GroundRamp, x: number, z: number): number {
  const min = ramp.axis === "x" ? ramp.rect.min.x : ramp.rect.min.z;
  const max = ramp.axis === "x" ? ramp.rect.max.x : ramp.rect.max.z;
  const span = max - min;
  if (span <= EPS) return ramp.from;
  const t = Math.min(1, Math.max(0, ((ramp.axis === "x" ? x : z) - min) / span));
  return ramp.from + (ramp.to - ramp.from) * t;
}

/**
 * 场采样：双线性，越界按最近格钳制（不产生外部悬崖）。
 */
function sampleField(field: GroundField, x: number, z: number): number {
  const { cell, x0, z0, nx, nz, heights } = field;
  if (nx <= 0 || nz <= 0 || heights.length < nx * nz) return 0;
  const fx = (x - x0) / cell;
  const fz = (z - z0) / cell;
  const cx = Math.min(nx - 1, Math.max(0, fx));
  const cz = Math.min(nz - 1, Math.max(0, fz));
  const i = Math.min(nx - 2 >= 0 ? nx - 2 : 0, Math.floor(cx));
  const j = Math.min(nz - 2 >= 0 ? nz - 2 : 0, Math.floor(cz));
  const tx = cx - i;
  const tz = cz - j;
  const at = (ii: number, jj: number): number => heights[jj * nx + ii];
  const i1 = Math.min(nx - 1, i + 1);
  const j1 = Math.min(nz - 1, j + 1);
  const h0 = at(i, j) + (at(i1, j) - at(i, j)) * tx;
  const h1 = at(i, j1) + (at(i1, j1) - at(i, j1)) * tx;
  return h0 + (h1 - h0) * tz;
}

/**
 * 分区掩码采样：与 {@link sampleField} 同一网格双线性插值；未给 masks 时返回中性 0.5。
 * 越界同样钳到最近格，避免边界掩码突变造成分区色带。
 */
function sampleMask(field: GroundField, x: number, z: number): number {
  const { cell, x0, z0, nx, nz, masks } = field;
  if (!masks || nx <= 0 || nz <= 0 || masks.length < nx * nz) return 0.5;
  const fx = (x - x0) / cell;
  const fz = (z - z0) / cell;
  const cx = Math.min(nx - 1, Math.max(0, fx));
  const cz = Math.min(nz - 1, Math.max(0, fz));
  const i = Math.min(nx - 2 >= 0 ? nx - 2 : 0, Math.floor(cx));
  const j = Math.min(nz - 2 >= 0 ? nz - 2 : 0, Math.floor(cz));
  const tx = cx - i;
  const tz = cz - j;
  const at = (ii: number, jj: number): number => masks[jj * nx + ii];
  const i1 = Math.min(nx - 1, i + 1);
  const j1 = Math.min(nz - 1, j + 1);
  const m0 = at(i, j) + (at(i1, j) - at(i, j)) * tx;
  const m1 = at(i, j1) + (at(i1, j1) - at(i, j1)) * tx;
  return clamp01(m0 + (m1 - m0) * tz);
}

/**
 * 结构格类型采样：最近格读取（离散标记不插值）；未给 kinds 或无法识别时返回 undefined。
 * 越界钳到最近格，与 {@link sampleField} 同一网格口径，避免边界标记突变造成分区跳变。
 */
function sampleKind(field: GroundField, x: number, z: number): CellBandKind | undefined {
  const { cell, x0, z0, nx, nz, kinds } = field;
  if (!kinds || nx <= 0 || nz <= 0 || kinds.length < nx * nz) return undefined;
  const i = Math.min(nx - 1, Math.max(0, Math.round((x - x0) / cell)));
  const j = Math.min(nz - 1, Math.max(0, Math.round((z - z0) / cell)));
  return bandCellKindOf(kinds[j * nx + i]) ?? undefined;
}

/**
 * 矩形的"内部"：四边各收进 `inset` 米。
 *
 * 用途只有一个——`h:'auto'` 取标高时避开边界过渡带。收到比半宽还窄就退化成中心十字，
 * 再窄就用中心点，保证窄条（走廊、散水）也有确定值。
 */
function interiorOf(rect: GroundRect, inset: number): GroundRect {
  const w = rect.max.x - rect.min.x;
  const d = rect.max.z - rect.min.z;
  const ix = Math.max(0, Math.min(inset, w / 2 - 1e-6));
  const iz = Math.max(0, Math.min(inset, d / 2 - 1e-6));
  return {
    min: { x: rect.min.x + ix, z: rect.min.z + iz },
    max: { x: rect.max.x - ix, z: rect.max.z - iz },
  };
}

function rangeOf(at: (x: number, z: number) => number, rect: GroundRect, cell: number): GroundRange {
  const width = Math.max(0, rect.max.x - rect.min.x);
  const depth = Math.max(0, rect.max.z - rect.min.z);
  const step = cell > 0 ? cell : DEFAULT_CELL;
  // 上限 64×64：装配体/平台都是十几米量级，1 格内 64 段已远密于任何几何精度。
  const nx = Math.max(1, Math.min(64, Math.ceil(width / step)));
  const nz = Math.max(1, Math.min(64, Math.ceil(depth / step)));
  let min = Infinity;
  let max = -Infinity;
  let sum = 0;
  let count = 0;
  for (let j = 0; j <= nz; j++) {
    const z = rect.min.z + (depth * j) / nz;
    for (let i = 0; i <= nx; i++) {
      const x = rect.min.x + (width * i) / nx;
      const h = at(x, z);
      if (h < min) min = h;
      if (h > max) max = h;
      sum += h;
      count += 1;
    }
  }
  if (count === 0) return { min: 0, max: 0, mean: 0, drop: 0 };
  return { min, max, mean: sum / count, drop: max - min };
}

export {
  DEFAULT_CELL,
  areaOf,
  contains,
  distanceToRect,
  interiorOf,
  rampHeight,
  rangeOf,
  ringRangeOf,
  sampleField,
  sampleKind,
  sampleMask,
};
