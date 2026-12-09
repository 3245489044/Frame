/**
 * 阵列排布算子 —— 引擎无关纯计算层。
 *
 * 解决的问题：一批道具的「逻辑」其实是同一件事——把一份零件按规则复制到若干位置
 * （轮胎同轴叠 7 层、砖砌 6×6×3、加强筋沿箱长均布、爬梯 18 级、环向连杆 14 段）。
 * 此前这些位置是手算好抄进 JSON 的，改一个尺寸就要重算全部坐标。
 *
 * 约定（与 THREE 的 XYZ 欧拉一致，弧度）：
 * - `line` / `grid` / `series` 只给位置，不产生自转；需要整体朝向时用声明里的 `rot`。
 * - `grid` 的展开口径是「第一维最外层、最后一维最内层」；`stagger` 在第一维奇数下标处叠加，
 *   用来表达错缝砌筑 / 密排管束的半格错位。
 * - `ring` / `helix` 的 `plane` 决定圆周所在平面，角度从该平面第一根轴量到第二根轴：
 *   `xz`（+X → +Z）、`xy`（+X → +Y）、`yz`（+Y → +Z）。自转把局部 +X（yz 为 +Y）指向径向，
 *   同时局部 +Z 指向切向；`spin.axis` 可改自转轴（例如长轴沿 Z 的环向连杆需要绕 Y 自转）。
 * - 纯函数：同声明同参数逐位一致，不含随机、不读全局状态。
 */

import { toVec3, type Vec3, type Vec3Input } from "../math/vec3.js";

/** 阵列层错误：稳定 code，供上层门禁与诊断归类。 */
export class PatternError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

export type PatternAxis = "x" | "y" | "z";
export type PatternPlane = "xy" | "xz" | "yz";
export type PatternRotation = readonly [number, number, number];

/** 自转控制：`none` 不转；`{ axis }` 绕指定轴转，缺省绕平面法向。 */
export type PatternSpin = "none" | { readonly axis?: PatternAxis };

interface PatternBase {
  /** 整组的起点（第一份的位置），默认原点。 */
  readonly origin?: Vec3Input;
  /** 整组的基础朝向；与 ring/helix 的自转互斥（同时给会报错，不做隐式合成）。 */
  readonly rot?: Vec3Input;
  /** 整组缩放，默认 1。 */
  readonly scale?: number;
}

/** 一维等距：`count` 份，步长 `step`。 */
export interface LinePatternDecl extends PatternBase {
  readonly type: "line";
  readonly count: number;
  readonly step: Vec3Input;
}

/** 二维/三维网格：`count[d]` × `step[d]`，第一维最外层。 */
export interface GridPatternDecl extends PatternBase {
  readonly type: "grid";
  readonly count: readonly number[];
  readonly step: readonly Vec3Input[];
  /** 第一维奇数下标处叠加的错位量（砖缝、管束错排）。 */
  readonly stagger?: Vec3Input;
}

/** 环向排布：圆周平面、半径、起始相位与张角。 */
export interface RingPatternDecl extends PatternBase {
  readonly type: "ring";
  readonly count: number;
  readonly radius: number;
  readonly plane?: PatternPlane;
  /** 起始角（弧度），默认 0。 */
  readonly phase?: number;
  /** 张角（弧度），默认 2π；`count` 份均分该张角，不重复首尾。 */
  readonly arc?: number;
  readonly spin?: PatternSpin;
}

/** 螺旋排布：环向 + 沿平面法向匀速升高。 */
export interface HelixPatternDecl extends PatternBase {
  readonly type: "helix";
  readonly count: number;
  readonly radius: number;
  /** 总升高（可为负）；`count` 份从 0 线性到 `rise`。 */
  readonly rise: number;
  readonly plane?: PatternPlane;
  readonly phase?: number;
  readonly arc?: number;
  readonly spin?: PatternSpin;
}

/** 两点之间的等分：`count` 份从 `from` 到 `to`（首尾都算）。 */
export interface SeriesPatternDecl extends PatternBase {
  readonly type: "series";
  readonly count: number;
  readonly from: Vec3Input;
  readonly to: Vec3Input;
}

export type PatternDecl = LinePatternDecl | GridPatternDecl | RingPatternDecl | HelixPatternDecl | SeriesPatternDecl;

/** 单份排布结果：位置 + 欧拉角 + 缩放。 */
export interface PatternPlacement {
  /** 多维下标；line/series 为 [i]，grid 为 [i, j(, k)]。 */
  readonly index: readonly number[];
  readonly position: readonly [number, number, number];
  readonly rotation: PatternRotation;
  readonly scale: number;
}

export interface ExpandPatternOptions {
  /** 单次展开上限，默认 4096；超过报错而不是截断。 */
  readonly maxPlacements?: number;
  /**
   * 位置量化小数位，默认 6（1 µm）。设为 false 关闭量化。
   * 关闭量化是给「按原始 double 写配方」的内容侧用的：手写循环算出的
   * `-5.695 + 7 * 1.42375` 是 4.271249999999999，而 6 位定点会把它抬成 4.27125，
   * 再经行编码的 4 位取整就跨过半格边界（4.2713 ≠ 4.2712），逐字节比对会失配。
   * 运行期重建与内容侧共用同一份表达式时，两侧都关量化才能与既有配方对齐。
   */
  readonly quantize?: number | false;
}

const DEFAULT_MAX = 4096;

/**
 * 位置量化到 6 位小数（1 µm）。`origin + step * i` 会带出 `0.09999999999999998`
 * 这类浮点尾差：几何上看不见（写进 GLB 还是同一个 float32），却会让计划哈希与
 * 配方 diff 抖动。1 µm 远低于建模精度，量化后「算出来的 0.1」与「手写的 0.1」逐位一致。
 */
const DEFAULT_POSITION_DIGITS = 6;

function readQuantize(value: number | false | undefined): number | false {
  if (value === undefined) return DEFAULT_POSITION_DIGITS;
  if (value === false) return false;
  if (!Number.isInteger(value) || value < 0 || value > 12) {
    fail("pattern/invalid-quantize", "quantize 只能是 false 或 0..12 的整数", { value });
  }
  return value;
}

function quantizePosition(value: number, digits: number | false): number {
  // 用定点文本再解析回来，而不是 round(value*10^n)/10^n —— 后者会再次引入
  // `280000 * 1e-6 = 0.27999999999999997` 的尾差，等于没量化。
  const rounded = digits === false ? value : Number(value.toFixed(digits));
  // 避免 -0 进入 JSON（`-0` 与 `0` 文本不同，会制造无意义的字节差异）。
  return Object.is(rounded, -0) ? 0 : rounded;
}

function positionOf(x: number, y: number, z: number, digits: number | false): readonly [number, number, number] {
  return [quantizePosition(x, digits), quantizePosition(y, digits), quantizePosition(z, digits)];
}

function fail(code: string, message: string, detail?: unknown): never {
  throw new PatternError(code, message, detail);
}

function readCount(value: unknown, label: string): number {
  if (typeof value !== "number" || !Number.isInteger(value) || value <= 0) {
    fail("pattern/invalid-count", `${label} 必须是正整数`, { value });
  }
  return value;
}

function readVec(value: unknown, label: string): Vec3 {
  if (typeof value !== "number" && !Array.isArray(value) && typeof value !== "object") {
    fail("pattern/invalid-vector", `${label} 必须是数字或三分量向量`, { value });
  }
  const vec = toVec3(value as Vec3Input, Number.NaN);
  if (!Number.isFinite(vec.x) || !Number.isFinite(vec.y) || !Number.isFinite(vec.z)) {
    fail("pattern/invalid-vector", `${label} 的分量必须是有限数字`, { value });
  }
  return vec;
}

function readRotation(value: unknown, label: string): PatternRotation {
  const vec = readVec(value, label);
  return [vec.x, vec.y, vec.z];
}

function isZeroRotation(rotation: PatternRotation): boolean {
  return rotation[0] === 0 && rotation[1] === 0 && rotation[2] === 0;
}

function readScale(value: unknown): number {
  if (value === undefined) return 1;
  if (typeof value !== "number" || !Number.isFinite(value) || value <= 0) {
    fail("pattern/invalid-scale", "scale 必须是正数", { value });
  }
  return value;
}

function readPlane(value: unknown): PatternPlane {
  if (value === undefined) return "xz";
  if (value === "xy" || value === "xz" || value === "yz") return value;
  fail("pattern/invalid-plane", `plane 只接受 xy / xz / yz，实际: ${String(value)}`, { value });
}

/** 平面基向量：第一根轴量到第二根轴；返回 [e1, e2, normal]。 */
function planeBasis(plane: PatternPlane): { e1: Vec3; e2: Vec3; normal: Vec3 } {
  if (plane === "xy") return { e1: { x: 1, y: 0, z: 0 }, e2: { x: 0, y: 1, z: 0 }, normal: { x: 0, y: 0, z: 1 } };
  if (plane === "yz") return { e1: { x: 0, y: 1, z: 0 }, e2: { x: 0, y: 0, z: 1 }, normal: { x: 1, y: 0, z: 0 } };
  return { e1: { x: 1, y: 0, z: 0 }, e2: { x: 0, y: 0, z: 1 }, normal: { x: 0, y: 1, z: 0 } };
}

/** 绕轴自转的欧拉角：把该平面的径向/切向对齐到局部轴。 */
function spinRotation(axis: PatternAxis, angle: number): PatternRotation {
  if (axis === "x") return [angle, 0, 0];
  if (axis === "y") return [0, -angle, 0];
  return [0, 0, angle];
}

function normalAxis(plane: PatternPlane): PatternAxis {
  return plane === "xy" ? "z" : plane === "xz" ? "y" : "x";
}

function readSpin(value: unknown): PatternSpin {
  if (value === undefined || value === "none") return value === "none" ? "none" : { axis: undefined };
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    fail("pattern/invalid-spin", "spin 只接受 none 或 { axis }", { value });
  }
  const axis = (value as { axis?: unknown }).axis;
  if (axis !== undefined && axis !== "x" && axis !== "y" && axis !== "z") {
    fail("pattern/invalid-spin", "spin.axis 只接受 x / y / z", { value });
  }
  return { axis: axis as PatternAxis | undefined };
}

/** 多维下标的展开顺序：第一维最外层。 */
function indices(counts: readonly number[], prefix: number[] = []): number[][] {
  if (prefix.length === counts.length) return [prefix];
  const result: number[][] = [];
  const count = counts[prefix.length] as number;
  for (let index = 0; index < count; index++) {
    result.push(...indices(counts, [...prefix, index]));
  }
  return result;
}

function totalOf(counts: readonly number[], max: number): number {
  let total = 1;
  for (const count of counts) {
    total *= count;
    if (total > max) {
      fail("pattern/too-many", `阵列展开超过 ${max} 份，请拆成多条规则`, { counts, max });
    }
  }
  return total;
}

function baseRotation(decl: PatternBase, spin: PatternRotation | null, label: string): PatternRotation {
  const base = decl.rot === undefined ? [0, 0, 0] as const : readRotation(decl.rot, `${label}.rot`);
  if (spin && (!isZeroRotation(base))) {
    fail("pattern/rot-conflict", `${label} 同时给了 rot 与自转：两组欧拉角不做隐式合成，请改用 plane/spin`, { rot: base });
  }
  return spin ?? base;
}

/**
 * 把一条阵列声明展开成若干放置记录。
 *
 * 不做「按预算截断」这类隐式降级：数量超限直接报错，让配方作者显式决定拆几条规则。
 */
export function expandPattern(decl: PatternDecl, options: ExpandPatternOptions = {}): PatternPlacement[] {
  if (!decl || typeof decl !== "object") fail("pattern/invalid-decl", "阵列声明必须是对象", { decl });
  const max = options.maxPlacements ?? DEFAULT_MAX;
  if (!Number.isInteger(max) || max <= 0) fail("pattern/invalid-max", "maxPlacements 必须是正整数", { max });
  const digits = readQuantize(options.quantize);

  const origin = decl.origin === undefined ? { x: 0, y: 0, z: 0 } : readVec(decl.origin, "origin");
  const scale = readScale(decl.scale);
  const type = (decl as { type?: unknown }).type;

  if (type === "line") {
    const line = decl as LinePatternDecl;
    const count = readCount(line.count, "line.count");
    if (count > max) fail("pattern/too-many", `阵列展开超过 ${max} 份`, { count, max });
    const step = readVec(line.step, "line.step");
    const rotation = baseRotation(line, null, "line");
    return Array.from({ length: count }, (_, index) => ({
      index: [index],
      position: positionOf(origin.x + step.x * index, origin.y + step.y * index, origin.z + step.z * index, digits),
      rotation,
      scale,
    }));
  }

  if (type === "grid") {
    const grid = decl as GridPatternDecl;
    if (!Array.isArray(grid.count) || !Array.isArray(grid.step)) {
      fail("pattern/invalid-grid", "grid 需要 count 与 step 两个数组", { count: grid.count, step: grid.step });
    }
    if (grid.count.length < 1 || grid.count.length > 3 || grid.count.length !== grid.step.length) {
      fail("pattern/invalid-grid", "grid.count 与 grid.step 必须等长且为 1..3 维", {
        count: grid.count.length,
        step: grid.step.length,
      });
    }
    const counts = grid.count.map((value, index) => readCount(value, `grid.count[${index}]`));
    const steps = grid.step.map((value, index) => readVec(value, `grid.step[${index}]`));
    const stagger = grid.stagger === undefined ? null : readVec(grid.stagger, "grid.stagger");
    totalOf(counts, max);
    const rotation = baseRotation(grid, null, "grid");
    return indices(counts).map((index) => {
      let position = { x: origin.x, y: origin.y, z: origin.z };
      const oddRow = stagger !== null && (index[0] as number) % 2 === 1;
      counts.forEach((_, dim) => {
        const step = steps[dim] as Vec3;
        const i = index[dim] as number;
        position = {
          x: position.x + step.x * i + (dim === 0 && oddRow && stagger ? stagger.x : 0),
          y: position.y + step.y * i + (dim === 0 && oddRow && stagger ? stagger.y : 0),
          z: position.z + step.z * i + (dim === 0 && oddRow && stagger ? stagger.z : 0),
        };
      });
      return { index, position: positionOf(position.x, position.y, position.z, digits), rotation, scale };
    });
  }

  if (type === "series") {
    const series = decl as SeriesPatternDecl;
    const count = readCount(series.count, "series.count");
    if (count > max) fail("pattern/too-many", `阵列展开超过 ${max} 份`, { count, max });
    const from = readVec(series.from, "series.from");
    const to = readVec(series.to, "series.to");
    const rotation = baseRotation(series, null, "series");
    return Array.from({ length: count }, (_, index) => {
      const t = count === 1 ? 0 : index / (count - 1);
      return {
        index: [index],
        position: positionOf(
          from.x + (to.x - from.x) * t,
          from.y + (to.y - from.y) * t,
          from.z + (to.z - from.z) * t,
          digits,
        ),
        rotation,
        scale,
      };
    });
  }

  if (type === "ring" || type === "helix") {
    const circular = decl as RingPatternDecl | HelixPatternDecl;
    const count = readCount(circular.count, `${type}.count`);
    if (count > max) fail("pattern/too-many", `阵列展开超过 ${max} 份`, { count, max });
    if (typeof circular.radius !== "number" || !Number.isFinite(circular.radius) || circular.radius < 0) {
      fail("pattern/invalid-radius", `${type}.radius 必须是非负有限数`, { radius: circular.radius });
    }
    const plane = readPlane(circular.plane);
    const arc = circular.arc === undefined ? Math.PI * 2 : circular.arc;
    if (!Number.isFinite(arc) || arc === 0) {
      fail("pattern/invalid-arc", `${type}.arc 必须是非零有限数（弧度）`, { arc });
    }
    const phase = circular.phase ?? 0;
    if (!Number.isFinite(phase)) fail("pattern/invalid-phase", `${type}.phase 必须是有限数`, { phase });
    const spin = readSpin(circular.spin);
    const axis = spin === "none" ? null : (spin.axis ?? normalAxis(plane));
    const rise = type === "helix" ? (circular as HelixPatternDecl).rise : 0;
    if (!Number.isFinite(rise)) fail("pattern/invalid-rise", "helix.rise 必须是有限数", { rise });
    const basis = planeBasis(plane);
    const base = circular.rot === undefined ? null : readRotation(circular.rot, `${type}.rot`);
    if (base && axis) {
      fail("pattern/rot-conflict", `${type} 同时给了 rot 与自转：两组欧拉角不做隐式合成，请改用 plane/spin`);
    }

    return Array.from({ length: count }, (_, index) => {
      const angle = phase + (arc * index) / count;
      const cos = Math.cos(angle);
      const sin = Math.sin(angle);
      const t = count === 1 ? 0 : index / (count - 1);
      const pos = positionOf(
        origin.x + basis.e1.x * circular.radius * cos + basis.e2.x * circular.radius * sin + basis.normal.x * rise * t,
        origin.y + basis.e1.y * circular.radius * cos + basis.e2.y * circular.radius * sin + basis.normal.y * rise * t,
        origin.z + basis.e1.z * circular.radius * cos + basis.e2.z * circular.radius * sin + basis.normal.z * rise * t,
        digits,
      );
      const rotation: PatternRotation = axis ? spinRotation(axis, angle) : (base ?? [0, 0, 0]);
      return { index: [index], position: pos, rotation, scale };
    });
  }

  fail("pattern/invalid-type", `未知阵列类型: ${String(type)}（可用 line / grid / series / ring / helix）`, {
    type,
  });
}
