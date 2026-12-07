/**
 * 参数化特征（切槽 / 凸台）—— 引擎无关纯计算协议。
 *
 * 现状原语是「固定截面 + 直线/样条扫掠」，没有布尔与复合拓扑：凹面、开孔、扣槽、
 * 耳板只能靠原语并排堆，接缝靠肉眼对齐。本模块先登记参数化特征的声明与包围探针：
 * `cutout`（减法：在主体上切出槽/孔）与 `boss`（加法：在主体上堆出凸台/耳板）。
 *
 * v1 只做特征描述、参数校验与局部 AABB 探针；不执行通用 CSG 求值，不做布尔网格
 * 合并/开孔——通用布尔求值器属第三批重投入，验证收益后再排期。
 */

import type { Aabb } from "../math/aabb.js";
import { toVec3, vlength, vnormalize, type Vec3, type Vec3Input } from "../math/vec3.js";

export type FeatureKind = "cutout" | "boss";

/** 特征声明：锚点（特征中心）、尺寸、可选朝向轴；纯数据可 JSON 往返。 */
export interface FeatureDecl {
  readonly id: string;
  readonly kind: FeatureKind;
  readonly anchor: Vec3Input;
  readonly size: Vec3Input;
  /** 特征主轴（孔深/凸台伸出方向）；缺省 +Z，内部归一化。 */
  readonly axis?: Vec3Input;
  readonly note?: string;
}

/** 校验并归一化后的特征实例。 */
export interface FeatureInstance {
  readonly id: string;
  readonly kind: FeatureKind;
  readonly anchor: Vec3;
  readonly size: Vec3;
  readonly axis: Vec3;
  /** 特征局部轴对齐包围盒（anchor ± size/2）。 */
  readonly bounds: Aabb;
}

/** 特征层错误：稳定 code，供上层门禁/诊断归类。 */
export class FeatureError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

function assertFiniteVec3(value: Vec3Input, label: string, featureId: string): Vec3 {
  const v = toVec3(value);
  if (!Number.isFinite(v.x) || !Number.isFinite(v.y) || !Number.isFinite(v.z)) {
    throw new FeatureError("feature/invalid-vector", `特征 ${featureId} 的 ${label} 必须是有限向量`, { label, value });
  }
  return v;
}

/**
 * 校验特征声明并归一化朝向轴，输出带包围盒探针的实例。
 *
 * 尺寸各分量必须为正数；轴向量不能为零向量。
 */
export function describeFeature(decl: FeatureDecl): FeatureInstance {
  if (typeof decl.id !== "string" || decl.id.trim() === "") {
    throw new FeatureError("feature/invalid-id", "特征 id 不能为空", { decl });
  }
  if (decl.kind !== "cutout" && decl.kind !== "boss") {
    throw new FeatureError("feature/invalid-kind", `特征 ${decl.id} 的 kind 必须是 cutout / boss，实际: ${String(decl.kind)}`, {
      kind: decl.kind,
    });
  }

  const anchor = assertFiniteVec3(decl.anchor, "anchor", decl.id);
  const size = assertFiniteVec3(decl.size, "size", decl.id);
  if (size.x <= 0 || size.y <= 0 || size.z <= 0) {
    throw new FeatureError("feature/invalid-size", `特征 ${decl.id} 的 size 各分量必须为正数`, { size });
  }

  const rawAxis = decl.axis ? toVec3(decl.axis) : { x: 0, y: 0, z: 1 };
  if (vlength(rawAxis) < 1e-12) {
    throw new FeatureError("feature/invalid-axis", `特征 ${decl.id} 的 axis 不能是零向量`, { axis: decl.axis });
  }
  const axis = vnormalize(rawAxis);

  const bounds: Aabb = {
    min: { x: anchor.x - size.x / 2, y: anchor.y - size.y / 2, z: anchor.z - size.z / 2 },
    max: { x: anchor.x + size.x / 2, y: anchor.y + size.y / 2, z: anchor.z + size.z / 2 },
  };

  return { id: decl.id, kind: decl.kind, anchor, size, axis, bounds };
}
