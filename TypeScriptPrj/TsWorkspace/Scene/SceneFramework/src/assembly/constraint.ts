/**
 * 模板约束吸附求解 —— 引擎无关纯计算。
 *
 * 模板节点之间的对齐 / 对接关系在此求解成确定性的旋转与平移量；装配层拿到解后
 * 自行组合进局部/世界矩阵。本模块不创建 THREE 对象，不读时间/随机/环境，同输入
 * 同解逐位一致。
 *
 * 约束覆盖（v1）：
 * - `align`：把本节点指定轴的世界方向转到目标节点轴方向，输出对齐旋转；位置不动。
 * - `butt`：沿连接锚点对接，输出把本节点锚点移到目标锚点的世界平移；旋转不变。
 * - `fit`：贴合（按目标面尺寸缩放/套合）仅登记枚举，几何求解留待后续。
 * - `mirror`：已在模板实例化内沿轴取负，不在本求解器重复处理。
 */

import { mat4TransformDirection, mat4TransformPoint, type Mat4 } from "../math/mat4.js";
import type { Quat } from "../math/quat.js";
import {
  vcross,
  vdot,
  vlength,
  vnormalize,
  vsub,
  vec3,
  type Vec3,
  type Vec3Input,
  toVec3,
} from "../math/vec3.js";
import type { ConstraintKind } from "./template.js";

export type ConstraintAxis = "x" | "y" | "z";

const AXIS_VECTORS: Readonly<Record<ConstraintAxis, Vec3>> = {
  x: vec3(1, 0, 0),
  y: vec3(0, 1, 0),
  z: vec3(0, 0, 1),
};

/** 约束层错误：稳定 code，供上层门禁/诊断归类。 */
export class ConstraintError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

export interface ConstraintRequest {
  /** 本节点世界矩阵。 */
  readonly self: Mat4;
  /** 约束目标节点世界矩阵。 */
  readonly target: Mat4;
  readonly kind: ConstraintKind;
  /** 本节点参与约束的轴；align 默认 x，butt 仅用于取锚点方向参考（保留）。 */
  readonly axis?: ConstraintAxis;
  /** 目标节点对齐轴；缺省与 `axis` 同轴。 */
  readonly targetAxis?: ConstraintAxis;
  /** 本节点局部锚点（默认原点）。 */
  readonly selfAnchor?: Vec3Input;
  /** 目标节点局部锚点（默认原点）。 */
  readonly targetAnchor?: Vec3Input;
}

export interface ConstraintSolution {
  /** align 求解到的对齐旋转（世界系）；未涉及旋转时缺省。 */
  readonly rotation?: Quat;
  /** butt 求解到的对接平移（世界系，叠加到本节点位置）；未涉及平移时缺省。 */
  readonly translation?: Vec3;
}

/** 世界矩阵某局部轴的方向（归一化）。 */
function worldDirection(matrix: Mat4, axis: ConstraintAxis): Vec3 {
  return vnormalize(mat4TransformDirection(matrix, AXIS_VECTORS[axis]));
}

/** 局部点经世界矩阵变换后的世界坐标；缺省锚点取矩阵平移列。 */
function worldAnchor(matrix: Mat4, anchor?: Vec3Input): Vec3 {
  if (anchor === undefined) {
    return vec3(matrix[12] as number, matrix[13] as number, matrix[14] as number);
  }
  return mat4TransformPoint(matrix, toVec3(anchor));
}

/** 把单位向量 a 旋到单位向量 b 的四元数（含反平行 180° 退化处理）。 */
function quatFromUnitVectors(a: Vec3, b: Vec3): Quat {
  const dot = Math.min(1, Math.max(-1, vdot(a, b)));
  if (dot > 1 - 1e-12) return { x: 0, y: 0, z: 0, w: 1 };

  if (dot < -1 + 1e-12) {
    // 反平行：取任一与 a 垂直的轴旋转 180°。
    const fallback = Math.abs(a.x) < 0.9 ? vec3(1, 0, 0) : vec3(0, 1, 0);
    const perp = vnormalize(vcross(a, fallback));
    return { x: perp.x, y: perp.y, z: perp.z, w: 0 };
  }

  const cross = vcross(a, b);
  const s = Math.sqrt((1 + dot) * 2);
  const inv = 1 / s;
  return {
    x: cross.x * inv,
    y: cross.y * inv,
    z: cross.z * inv,
    w: s / 2,
  };
}

/**
 * 求解一条模板约束。纯函数：不修改入参矩阵，返回需要叠加的旋转/平移分量。
 *
 * @throws {ConstraintError} `fit` 尚未实现；目标矩阵非法时抛 `constraint/invalid-target`。
 */
export function solveConstraint(request: ConstraintRequest): ConstraintSolution {
  const { self, target, kind } = request;
  if (!self || self.length !== 16 || !target || target.length !== 16) {
    throw new ConstraintError("constraint/invalid-target", "约束求解需要两端 4x4 世界矩阵", { kind });
  }

  if (kind === "align") {
    const axis = request.axis ?? "x";
    const targetAxis = request.targetAxis ?? axis;
    const from = worldDirection(self, axis);
    const to = worldDirection(target, targetAxis);
    if (vlength(from) < 1e-12 || vlength(to) < 1e-12) {
      throw new ConstraintError("constraint/invalid-target", "约束轴方向退化，无法对齐", { kind, axis });
    }
    return { rotation: quatFromUnitVectors(from, to) };
  }

  if (kind === "butt") {
    const selfPoint = worldAnchor(self, request.selfAnchor);
    const targetPoint = worldAnchor(target, request.targetAnchor);
    return { translation: vsub(targetPoint, selfPoint) };
  }

  if (kind === "fit") {
    throw new ConstraintError("constraint/unsupported", "fit 贴合约束的几何求解尚未实现", { kind });
  }

  // mirror 由模板实例化处理；其余未知类型返回空解，不做静默吸附。
  return {};
}
