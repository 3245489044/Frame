/**
 * 约束求解接线：把 FW `solveConstraint` 的解落进放置矩阵。
 *
 * 边界（按 02-B 的约定）：
 * - 只解位姿，不碰几何：输出的矩阵照旧喂给 `compose/bake` 与 `compose/plan`，
 *   零件网格一个字节都不改。
 * - 不引入新的矩阵分解算子：align 的旋转用 `mat4Compose` 构造纯旋转阵左乘，
 *   再恢复平移列（align 语义就是「只转不挪」）；butt 直接平移列相加。
 * - FW 的 `ConstraintError` 原样收敛成同 code 的 `SceneBakeError`，
 *   不静默回零：解不出来就是构建失败。
 */

import {
  ConstraintError,
  mat4Compose,
  mat4Multiply,
  solveConstraint,
  type ConstraintAxis,
  type ConstraintKind,
  type ConstraintRequest,
  type ConstraintSolution,
  type Vec3Input,
} from "scene-framework";
import { SceneBakeError } from "../../errors.js";

export type ComposeConstraintKind = ConstraintKind;

/** 一条已解析好锚点位置的约束请求（矩阵与锚点都在条目局部空间里）。 */
export interface PlacementConstraint {
  readonly kind: ComposeConstraintKind;
  readonly axis?: ConstraintAxis;
  readonly targetAxis?: ConstraintAxis;
  readonly selfAnchor?: Vec3Input;
  readonly targetAnchor?: Vec3Input;
}

/** 平移列下标：矩阵是行主序 4x4，平移落在 12/13/14。 */
const TX = 12;
const TY = 13;
const TZ = 14;

function quatToRotationMatrix(solution: ConstraintSolution): readonly number[] {
  if (!solution.rotation) return [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
  return mat4Compose({ x: 0, y: 0, z: 0 }, solution.rotation, { x: 1, y: 1, z: 1 });
}

/**
 * 求解一条约束并返回新的放置矩阵（入参不被修改）。
 *
 * @throws {SceneBakeError} `constraint/unsupported`（fit 等无几何解的约束）、
 * `constraint/invalid-target`（矩阵/轴退化）。
 */
export function solvePlacement(
  self: readonly number[],
  target: readonly number[],
  constraint: PlacementConstraint,
): readonly number[] {
  const request: ConstraintRequest = {
    self,
    target,
    kind: constraint.kind,
    ...(constraint.axis ? { axis: constraint.axis } : {}),
    ...(constraint.targetAxis ? { targetAxis: constraint.targetAxis } : {}),
    ...(constraint.selfAnchor ? { selfAnchor: constraint.selfAnchor } : {}),
    ...(constraint.targetAnchor ? { targetAnchor: constraint.targetAnchor } : {}),
  };

  let solution: ConstraintSolution;
  // fit 无几何解、mirror 由实例化沿轴取负：都不在这里静默放过（FW 对未知类型返回空解）。
  if (constraint.kind !== "align" && constraint.kind !== "butt") {
    throw new SceneBakeError(
      "constraint/unsupported",
      `约束类型 ${constraint.kind} 没有位姿解（align / butt 之外由实例化层处理）`,
      { kind: constraint.kind },
    );
  }
  try {
    solution = solveConstraint(request);
  } catch (error) {
    if (error instanceof ConstraintError) {
      throw new SceneBakeError(error.code, `约束求解失败（${constraint.kind}）: ${error.message}`, error.detail);
    }
    throw error;
  }

  const out = [...self];
  if (solution.rotation) {
    const rotated = mat4Multiply(quatToRotationMatrix(solution), self);
    for (let i = 0; i < 16; i++) out[i] = rotated[i] as number;
    // align 只转不挪：位置保持原样（绕世界原点转会把件甩走）。
    out[TX] = self[TX] as number;
    out[TY] = self[TY] as number;
    out[TZ] = self[TZ] as number;
  }
  if (solution.translation) {
    out[TX] = (out[TX] as number) + solution.translation.x;
    out[TY] = (out[TY] as number) + solution.translation.y;
    out[TZ] = (out[TZ] as number) + solution.translation.z;
  }
  return out;
}
