/**
 * 骨段取样脊线（spineBone）：让 `sweep` 的脊线直接长在骨架上，而不是手抄一串坐标。
 *
 * 起因很具体：把「腿分开」写成 `skeleton.stance.splayDeg` 之后，如果 boot/shin/thigh 的
 * 脊线仍是 5 个绝对坐标，腿一张开这些点就全部错位——于是又回到「改一个数、跟着改三十处」。
 * 而把每个点写成 `@bone.ankleL.0 * 0.83 + @bone.kneeL.0 * 0.17` 这种混比表达式，
 * 一份配方会长成算式表，人已经读不出形状。
 *
 * 所以这层只做一件事：给定「从哪个骨点、到哪个骨点、中间取几个 t」，把脊线算出来；
 * 形状偏移用 `bow`（沿 +Z）与 `lateral`（沿 X，正值向 +X）单独给。
 *
 * ```json
 * "spineBone": { "from": "ankleL", "to": "kneeL", "points": 5,
 *                "bow": [0.012, 0.004, -0.004, -0.008, -0.012] }
 * ```
 *
 * 语义要点：
 * - 端点严格落在骨点上（t=0 就是 from，t=1 就是 to），所以肢体分段之间天然续接。
 * - `points` 是等分取样；要非等分就写 `t`（严格递增数组），两者二选一。
 *   `t` 允许越界（<0 或 >1）：沿骨段延长线外插，跨关节的护臂/护腕靠它。
 * - `bow`（沿 +Z）/`lateral`（沿 +X）/`rise`（沿 +Y）逐点给，长度必须等于取样点数；
 *   长度 1 时广播到所有点。这三个都是**形状量**，所以要写很小的数（厘米级）。
 */

import type { SceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";

export interface SpineBoneDecl {
  from: string;
  to: string;
  /** 等分取样点数（≥ 2）。 */
  points?: number;
  /** 或直接给参数位置（0..1 递增），长度 ≥ 2。 */
  t?: number[];
  /** 沿 +Z 的逐点偏移（米，形状量）。 */
  bow?: number | number[];
  /** 沿 +X 的逐点偏移（米，形状量）。 */
  lateral?: number | number[];
  /** 沿 +Y 的逐点偏移（米，形状量）。手指/垂饰这类「挂在骨点上下垂」的件靠它。 */
  rise?: number | number[];
}

type BoneTable = Readonly<Record<string, number | readonly number[]>>;

function readPoint(bones: BoneTable, key: string, where: string): readonly [number, number, number] {
  const value = bones[key];
  if (!Array.isArray(value) || value.length !== 3) {
    throw new SceneBakeError(
      "spinebone/bone-missing",
      `${where} 引用的骨点不存在或不是三维点：@bone.${key}`,
      { key, where },
    );
  }
  return value as unknown as readonly [number, number, number];
}

function readOffsets(value: number | number[] | undefined, count: number, name: string): number[] {
  if (value === undefined) return new Array<number>(count).fill(0);
  if (typeof value === "number") {
    if (!Number.isFinite(value)) {
      throw new SceneBakeError("spinebone/offset-invalid", `spineBone.${name} 必须是有限数: ${String(value)}`, {
        name,
        value,
      });
    }
    return new Array<number>(count).fill(value);
  }
  if (!Array.isArray(value) || value.length !== count) {
    throw new SceneBakeError(
      "spinebone/offset-invalid",
      `spineBone.${name} 的长度必须等于取样点数 ${count}（或写单个数广播），实际 ${value?.length ?? "非数组"}`,
      { name, count, length: Array.isArray(value) ? value.length : null },
    );
  }
  for (const item of value) {
    if (!Number.isFinite(item)) {
      throw new SceneBakeError("spinebone/offset-invalid", `spineBone.${name} 含非有限数: ${String(item)}`, {
        name,
        item,
      });
    }
  }
  return value as number[];
}

function readTs(decl: SpineBoneDecl): number[] {
  if (Array.isArray(decl.t)) {
    if (decl.t.length < 2) {
      throw new SceneBakeError("spinebone/points-invalid", `spineBone.t 至少要有 2 个参数位置`, {
        t: decl.t,
      });
    }
    for (let i = 1; i < decl.t.length; i++) {
      if (!(decl.t[i] > decl.t[i - 1])) {
        throw new SceneBakeError("spinebone/points-invalid", `spineBone.t 必须严格递增`, { t: decl.t });
      }
    }
    return [...decl.t];
  }
  const count = decl.points;
  if (!Number.isInteger(count) || (count as number) < 2) {
    throw new SceneBakeError(
      "spinebone/points-invalid",
      `spineBone 必须给 points（整数 ≥ 2）或 t（0..1 递增数组）`,
      { points: decl.points, t: decl.t },
    );
  }
  const n = count as number;
  return new Array<number>(n).fill(0).map((_, index) => index / (n - 1));
}

/** 单条骨段 → 脊线点列。端点严格等于骨点，中间按 t 线性插值。 */
export function sampleSpine(params: SpineBoneDecl, bones: BoneTable): number[][] {
  const from = readPoint(bones, params.from, "spineBone.from");
  const to = readPoint(bones, params.to, "spineBone.to");
  const ts = readTs(params);
  const bow = readOffsets(params.bow, ts.length, "bow");
  const lateral = readOffsets(params.lateral, ts.length, "lateral");
  const rise = readOffsets(params.rise, ts.length, "rise");

  return ts.map((u, index) => {
    // t 正好落在端点上时直接取骨点原值，避免浮点插值在 t=1 处留下 1e-9 的缝。
    // t 可以越界（沿骨段延长线外插）——护臂、护腕这类跨关节的件需要它。
    if (index === 0 && u === 0) {
      return [from[0] + lateral[0], from[1] + rise[0], from[2] + bow[0]];
    }
    if (index === ts.length - 1 && u === 1) {
      return [to[0] + lateral[index], to[1] + rise[index], to[2] + bow[index]];
    }
    return [
      from[0] * (1 - u) + to[0] * u + lateral[index],
      from[1] * (1 - u) + to[1] * u + rise[index],
      from[2] * (1 - u) + to[2] * u + bow[index],
    ];
  });
}

export interface BoneSpineReport {
  readonly decl: SceneDecl;
  /** 被展开的 `spineBone` 条数。 */
  readonly spineCount: number;
}

/**
 * 把 decl 里所有节点的 `spineBone` 展开成 `spine`（数值），并删掉声明字段。
 *
 * 这一步必须发生在派生**之后**：骨点表要先由 skeleton 段展开，否则 from/to 无解。
 */
export function expandBoneSpines(decl: SceneDecl, bones: BoneTable): BoneSpineReport {
  const nodes = decl.nodes as unknown as readonly { id?: unknown; params?: Record<string, unknown> }[];
  let spineCount = 0;

  const resolvedNodes = nodes.map((node) => {
    const params = node.params;
    if (!params || params.spineBone === undefined) return node;
    const spineBone = params.spineBone as SpineBoneDecl;
    if (!spineBone || typeof spineBone !== "object" || typeof spineBone.from !== "string" || typeof spineBone.to !== "string") {
      throw new SceneBakeError(
        "spinebone/invalid",
        `${String(node.id)}.spineBone 必须是 { from, to, points | t }`,
        { id: node.id, spineBone },
      );
    }
    const spine = sampleSpine(spineBone, bones);
    const next: Record<string, unknown> = { ...params, spine };
    delete next.spineBone;
    spineCount += 1;
    return { ...node, params: next };
  });

  return { decl: { ...decl, nodes: resolvedNodes } as unknown as SceneDecl, spineCount };
}
