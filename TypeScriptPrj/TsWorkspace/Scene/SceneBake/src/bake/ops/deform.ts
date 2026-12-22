/**
 * 通用算子 `ops.deform`（B1-3）：弯折（Bend）+ 扭转（Twist），对齐 Blender Simple Deform。
 *
 * 语义（截面刚性）：
 *   - `twist`：绕 `axis` 线性扭转——轴向坐标 s ∈ [-span/2, +span/2] 处转 θ(s) = angle·s/span，
 *     截面 (u, v) 正交旋转（保弧长、保体积），右手定则绕 +axis 为正。
 *   - `bend`：把沿 `axis` 的直线等长弯成半径 R = span/θ 的圆弧，向 `toward` 方向鼓出
 *     （缺省弯向 = 按 x→y→z 顺序第一个与 axis 不同的轴）。映射：
 *       φ = (s / span)·θ；a' = mid + (R − t)·sin φ；t' = R − (R − t)·cos φ（t = toward 轴坐标相对弯心的偏移）。
 *     θ→0 时退化为恒等（不做数值除法）。
 *
 * 三角数不变（`OPS_CONTRACTS.deform.triangleRule === "none"`）；位置改了，法线重算（按索引平滑）。
 */

import * as THREE from "three";
import { applyNormals } from "./normals.js";
import { SceneBakeError } from "../../errors.js";

export type DeformAxis = "x" | "y" | "z";

export interface BendOptions {
  /** 总弯折角（度，可为负 = 反向鼓出）。 */
  readonly angle: number;
  /** 长度轴（缺省 "y"）。 */
  readonly axis?: DeformAxis;
  /** 弯向（缺省按 x→y→z 取第一个与 axis 不同的轴）。 */
  readonly toward?: DeformAxis;
}

export interface TwistOptions {
  /** 总扭转角（度，可为负）。 */
  readonly angle: number;
  /** 扭转轴（缺省 "y"）。 */
  readonly axis?: DeformAxis;
}

export interface DeformOpOptions {
  readonly bend?: BendOptions;
  readonly twist?: TwistOptions;
}

export interface DeformStats {
  readonly bend: { readonly angle: number; readonly axis: DeformAxis; readonly toward: DeformAxis } | null;
  readonly twist: { readonly angle: number; readonly axis: DeformAxis } | null;
  readonly vertices: number;
}

const AXES: readonly DeformAxis[] = ["x", "y", "z"];
const AXIS_INDEX: Readonly<Record<DeformAxis, number>> = { x: 0, y: 1, z: 2 };

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

function checkAxis(value: unknown, field: string): DeformAxis {
  if (value === undefined) return "y";
  if (value !== "x" && value !== "y" && value !== "z") {
    fail("ops/param-invalid", `ops.deform.${field} 必须是 "x" | "y" | "z"`, { [field]: value });
  }
  return value;
}

function defaultToward(axis: DeformAxis): DeformAxis {
  for (const candidate of AXES) if (candidate !== axis) return candidate;
  return "x";
}

/** 读取 position 并按「弯折 → 扭转」施加到每个顶点；缺 position 抛 `ops/param-invalid`。 */
export function applyDeform(geometry: THREE.BufferGeometry, options: DeformOpOptions = {}): THREE.BufferGeometry {
  const bend = options.bend;
  const twist = options.twist;
  if (!bend && !twist) return geometry;

  const bendAngle = bend?.angle ?? 0;
  const twistAngle = twist?.angle ?? 0;
  if (typeof bendAngle !== "number" || !Number.isFinite(bendAngle)) {
    fail("ops/param-invalid", "ops.deform.bend.angle 必须是有限数（度）", { angle: bend?.angle });
  }
  if (typeof twistAngle !== "number" || !Number.isFinite(twistAngle)) {
    fail("ops/param-invalid", "ops.deform.twist.angle 必须是有限数（度）", { angle: twist?.angle });
  }
  const bendAxis = checkAxis(bend?.axis, "bend.axis");
  const towardRaw = bend?.toward;
  if (towardRaw !== undefined && towardRaw !== "x" && towardRaw !== "y" && towardRaw !== "z") {
    fail("ops/param-invalid", 'ops.deform.bend.toward 必须是 "x" | "y" | "z"', { toward: towardRaw });
  }
  if (towardRaw !== undefined && towardRaw === bendAxis) {
    fail("ops/param-invalid", "ops.deform.bend.toward 不能与 bend.axis 相同", { axis: bendAxis, toward: towardRaw });
  }
  const bendToward = towardRaw ?? defaultToward(bendAxis);
  const twistAxis = checkAxis(twist?.axis, "twist.axis");

  if (Math.abs(bendAngle) < 1e-12 && Math.abs(twistAngle) < 1e-12) return geometry;

  const src = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!src) fail("ops/param-invalid", "ops.deform 需要 position 属性");

  const out = geometry.clone();
  const position = out.getAttribute("position") as THREE.BufferAttribute;
  const count = position.count;

  const applyBend = Math.abs(bendAngle) >= 1e-12;
  const applyTwist = Math.abs(twistAngle) >= 1e-12;

  // 先取坐标副本：弯折会改变轴向坐标，扭转必须在弯折之后的口径上做（按 bend 之后的轴坐标已经不成立，
  // 故先弯折写回，再按写回后的坐标做扭转）。
  if (applyBend) {
    const ai = AXIS_INDEX[bendAxis];
    const ti = AXIS_INDEX[bendToward];
    let min = Infinity;
    let max = -Infinity;
    for (let i = 0; i < count; i += 1) {
      const c = ai === 0 ? position.getX(i) : ai === 1 ? position.getY(i) : position.getZ(i);
      if (c < min) min = c;
      if (c > max) max = c;
    }
    const span = max - min;
    const theta = (bendAngle * Math.PI) / 180;
    if (span > 1e-12) {
      const mid = (min + max) / 2;
      const radius = span / theta; // 带符号：θ<0 时圆心在 −toward 侧
      const buf = [0, 0, 0];
      for (let i = 0; i < count; i += 1) {
        buf[0] = position.getX(i);
        buf[1] = position.getY(i);
        buf[2] = position.getZ(i);
        const a = buf[ai]!;
        const t = buf[ti]!;
        const phi = ((a - mid) / span) * theta;
        const r = radius - t;
        buf[ai] = mid + r * Math.sin(phi);
        buf[ti] = radius - r * Math.cos(phi);
        position.setXYZ(i, buf[0]!, buf[1]!, buf[2]!);
      }
    }
  }

  if (applyTwist) {
    const ai = AXIS_INDEX[twistAxis];
    const perp = AXES.filter((axis) => axis !== twistAxis).map((axis) => AXIS_INDEX[axis]);
    const ui = perp[0]!;
    const vi = perp[1]!;
    let min = Infinity;
    let max = -Infinity;
    for (let i = 0; i < count; i += 1) {
      const c = ai === 0 ? position.getX(i) : ai === 1 ? position.getY(i) : position.getZ(i);
      if (c < min) min = c;
      if (c > max) max = c;
    }
    const span = max - min;
    const theta = (twistAngle * Math.PI) / 180;
    if (span > 1e-12) {
      const mid = (min + max) / 2;
      const buf = [0, 0, 0];
      for (let i = 0; i < count; i += 1) {
        buf[0] = position.getX(i);
        buf[1] = position.getY(i);
        buf[2] = position.getZ(i);
        const s = (buf[ai]! - mid) / span;
        const angle = theta * s;
        const cos = Math.cos(angle);
        const sin = Math.sin(angle);
        const u = buf[ui]!;
        const v = buf[vi]!;
        buf[ui] = u * cos - v * sin;
        buf[vi] = u * sin + v * cos;
        position.setXYZ(i, buf[0]!, buf[1]!, buf[2]!);
      }
    }
  }

  position.needsUpdate = true;
  // 法线收尾统一走 ops.normals（保留多边形面与硬边；autoSmooth:false = 不按角度凭空切硬边）。
  const shaded = applyNormals(out, { autoSmooth: false });

  const stats: DeformStats = {
    bend: bend ? { angle: bendAngle, axis: bendAxis, toward: bendToward } : null,
    twist: twist ? { angle: twistAngle, axis: twistAxis } : null,
    vertices: count,
  };
  shaded.userData = { ...shaded.userData, deformStats: stats };
  return shaded;
}