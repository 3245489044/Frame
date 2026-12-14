/**
 * 地面契约：布局计划里的「地」。
 *
 * 计划 → 可采样地面的解析在本文件；装配体落位见 ./seating.ts，地面验收见 ./audit.ts，
 * 契约类型与常量见 ./types.ts，纯几何助手见 ./rectUtils.js。
 *
 * 纯函数、零 THREE、零 DOM、零随机：同一份计划永远解出同一个面。
 */
import { LAYOUT_EPS } from "../util/num.js";
import { classifyBand } from "../terrain/bands.js";
import {
  DEFAULT_CELL,
  areaOf,
  contains,
  distanceToRect,
  interiorOf,
  rampHeight,
  rangeOf,
  sampleField,
  sampleKind,
  sampleMask,
  groundSiteOf,
  seatValue,
} from "./rectUtils.js";
import { GROUND_STEP_UP } from "./types.js";
import type {
  GroundPlan,
  GroundRect,
  GroundSample,
  GroundSurface,
} from "./types.js";

const DEFAULT_STEP_UP = GROUND_STEP_UP;

const DEFAULT_MAX_GRADE = 0.12;

const EPS = LAYOUT_EPS;

interface ResolvedPad {
  readonly id: string;
  readonly owner: string;
  readonly rect: GroundRect;
  readonly h: number;
  readonly edge: "slope" | "riser";
  readonly apron: number;
  readonly priority: number;
}

/**
 * 平台叠放顺序：**全框架只有这一处定义**。
 *
 * 谁在上：`priority` 大者 → 面积小者 → id 字典序。语义是"更具体的要求压过更笼统的要求"：
 * 库房地块压过整片院子，房间地坪压过地块。
 *
 * 为什么必须导出：产品侧常常要**自己栅格化**同一份平台（高度场先烘一遍再采样）。
 * 如果两边各写一套顺序，同一格会解出两个高度——装配体按 A 落位、地面按 B 起伏，
 * 就变成"楼悬在土里"。唯一顺序是这条契约的一部分，不是实现细节。
 */

export function orderGroundPads<T extends { readonly id: string; readonly rect: GroundRect; readonly priority?: number }>(
  pads: readonly T[],
): T[] {
  return pads
    .slice()
    .sort(
      (a, b) =>
        (b.priority ?? 0) - (a.priority ?? 0) ||
        areaOf(a.rect) - areaOf(b.rect) ||
        (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
    );
}

/**
 * 计划 → 可采样的地面。
 *
 * `h: 'auto'` 与 `edge: 'auto'` 在这里一次解完（用下层高度，不含平台自身），
 * 保证下游拿到的每个平台都是确定的数字，不再依赖调用顺序。
 */

export function resolveGround(plan: GroundPlan): GroundSurface {
  const cell = plan.cell && plan.cell > 0 ? plan.cell : DEFAULT_CELL;
  const stepUp = plan.stepUp ?? DEFAULT_STEP_UP;
  const maxGrade = plan.maxGrade && plan.maxGrade > 0 ? plan.maxGrade : DEFAULT_MAX_GRADE;
  const field = plan.field;
  const criteria = field?.bandCriteria;

  const fieldAt = (x: number, z: number): number => (field ? sampleField(field, x, z) : 0);
  const maskAt = (x: number, z: number): number => (field ? sampleMask(field, x, z) : 0.5);
  // 结构格类型是离散标记：按最近格读取，不做双线性插值（插值会把坎壁软化成坡）。
  const kindAt = (x: number, z: number) => (field ? sampleKind(field, x, z) : undefined);

  /** 坡度必须只读底层高度场，禁止经 `sample`/`heightAt` 折返平台层（否则坡 → 样 → 坡成环爆栈）。 */
  const slopeAt = (x: number, z: number): number => {
    const h = Math.max(0.05, cell * 0.5);
    const gx = (fieldAt(x + h, z) - fieldAt(x - h, z)) / (2 * h);
    const gz = (fieldAt(x, z + h) - fieldAt(x, z - h)) / (2 * h);
    return Math.hypot(gx, gz);
  };
  // 分区判定只看地形场本身的坡率：直接对场高度差分，不经过 heightAt→sample 分类链路。
  // 若反过来调对外 slopeAt，会形成 sample→slopeAt→heightAt→sample 的递归环。
  const fieldSlopeAt = (x: number, z: number): number => {
    const h = Math.max(0.05, cell * 0.5);
    const gx = (fieldAt(x + h, z) - fieldAt(x - h, z)) / (2 * h);
    const gz = (fieldAt(x, z + h) - fieldAt(x, z - h)) / (2 * h);
    return Math.hypot(gx, gz);
  };

  // 顺序即语义：先按统一规则排一次，后面"首个命中即此格归属"才和产品侧栅格化一致。
  const pads: ResolvedPad[] = orderGroundPads(plan.pads).map((pad) => {
    // 两个区间各管一件事，不能合并：
    // - `span`：**整块矩形**（含边界），用来量"这块平台要跨过多大落差"——`edge:'auto'` 分档、
    //   坡宽反推都读它，边界那一圈高差正是要跨的那一部分；
    // - `own`：**内部**（去掉一圈边界带），只用来定 `h:'auto'` 的标高——双线性在矩形边界会
    //   吸到邻台标高，拿它取 max 会让平台虚高（实测 lot pad 边缘虚高最多 1.13m）。
    const span = rangeOf(fieldAt, pad.rect, cell);
    const own = pad.h === "auto" ? rangeOf(fieldAt, interiorOf(pad.rect, cell), cell) : span;
    const h = pad.h === "auto" ? seatValue(own, pad.seat ?? "mid") : pad.h;
    // 平台自身与下层的最大偏离：auto 边缘按它分档，缓坡按它反推宽度。
    const drop = Math.max(h - span.min, span.max - h, 0);
    const edge: "slope" | "riser" =
      pad.edge === "auto" ? (drop <= stepUp ? "slope" : "riser") : pad.edge;
    const apron =
      edge !== "slope"
        ? 0
        : pad.apron === undefined || pad.apron === "auto"
          ? Math.min(24, drop / maxGrade)
          : Math.max(0, pad.apron);
    return { id: pad.id, owner: pad.owner, rect: pad.rect, h, edge, apron, priority: pad.priority ?? 0 };
  });

  const ramps = (plan.ramps ?? [])
    .slice()
    .sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0) || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));

  const sample = (x: number, z: number): GroundSample => {
    for (const pad of pads) {
      if (contains(pad.rect, x, z)) return { h: pad.h, kind: "pad", owner: pad.id };
    }
    for (const ramp of ramps) {
      if (contains(ramp.rect, x, z)) return { h: rampHeight(ramp, x, z), kind: "ramp", owner: ramp.id };
    }
    // 收坡带：只在不落在任何平台/坡道内时生效，避免把两块平台之间的窄缝变成斜坡。
    let best: ResolvedPad | null = null;
    let bestDistance = Infinity;
    for (const pad of pads) {
      if (pad.apron <= EPS) continue;
      const d = distanceToRect(pad.rect, x, z);
      if (d > pad.apron) continue;
      if (d < bestDistance - EPS) {
        best = pad;
        bestDistance = d;
      }
    }
    if (best) {
      const base = fieldAt(x, z);
      const t = 1 - bestDistance / best.apron;
      const s = t * t * (3 - 2 * t);
      return { h: base + (best.h - base) * s, kind: "pad", owner: best.id };
    }
    if (field) {
      const h = fieldAt(x, z);
      const slope = fieldSlopeAt(x, z);
      const kind = kindAt(x, z);
      const band = classifyBand(h, slope, maskAt(x, z), criteria, kind);
      return { h, kind: "field", band };
    }
    return { h: 0, kind: "base" };
  };

  const heightAt = (x: number, z: number): number => sample(x, z).h;
  const padHeights = new Map(pads.map((pad) => [pad.id, pad.h] as const));

  return {
    plan,
    cell,
    heightAt,
    sample,
    padHeight: (id) => padHeights.get(id) ?? null,
    range: (rect, step) => rangeOf(heightAt, rect, step ?? cell),
    gradientAt: (x, z, out) => {
      const h = Math.max(0.05, cell * 0.5);
      const target = out ?? { x: 0, z: 0 };
      target.x = (heightAt(x + h, z) - heightAt(x - h, z)) / (2 * h);
      target.z = (heightAt(x, z + h) - heightAt(x, z - h)) / (2 * h);
      return target;
    },
    slopeAt,
    bandAt: (x, z) =>
      classifyBand(fieldAt(x, z), slopeAt(x, z), maskAt(x, z), criteria, kindAt(x, z)),
  };
}

// 对外契约与能力再暴露，保持包根桶导出不变。
export type * from "./types.js";
export { GROUND_PRIORITY, GROUND_STEP_UP, MIN_DECK_THICKNESS } from "./types.js";
export { seatAssemblies } from "./seating.js";
export { auditGround } from "./audit.js";
export {
  groundRectArea,
  groundRectContains,
  groundSiteOf,
  seatValue,
  unionGroundRect,
} from "./rectUtils.js";
