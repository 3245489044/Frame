/**
 * 实体内核 · 参数化楼梯 `stair`：按总升高 / 总进深 / 梯段宽生成阶梯剖面挤出的闭合实体（替代"找整件"）。
 *
 * 局部坐标：起步边在 z = 0 向 +Z 上行，y ∈ [0, riseMeters]；梯段宽沿 X 居中（x ∈ [−w/2, w/2]）。
 * 踏步数 n = max(1, round(riseMeters / riserMeters))；实际踏步高 = rise / n（均分，不打折扣），
 * 踏面深 = run / n。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, SolidVec2, Vec3 } from "./types.js";
import { signedArea, triangulatePolygon } from "./triangulate2d.js";

export interface StairOptions extends SolidBuildOptions {
  /** 总升高（米）。 */
  readonly riseMeters: number;
  /** 总水平进深（米，全部踏面之和）。 */
  readonly runMeters: number;
  /** 梯段宽（米，沿 X）。 */
  readonly widthMeters: number;
  /** 目标踏步高（米），默认 0.15；实际踏步高按总升高均分。 */
  readonly riserMeters?: number;
}

/** 生成参数化楼梯闭合实体。 */
export function stair(options: StairOptions): SolidMesh {
  const rise = options.riseMeters;
  const run = options.runMeters;
  const width = options.widthMeters;
  const riserTarget = options.riserMeters ?? 0.15;
  for (const [label, value] of [
    ["riseMeters", rise],
    ["runMeters", run],
    ["widthMeters", width],
    ["riserMeters", riserTarget],
  ] as const) {
    if (!(typeof value === "number") || !Number.isFinite(value) || value <= 0) {
      throw new Error(`stair: ${label} 必须为正有限数，当前 ${String(value)}`);
    }
  }
  const steps = Math.max(1, Math.round(rise / riserTarget));
  const riser = rise / steps;
  const tread = run / steps;

  // 阶梯剖面：2D 坐标 (u = z, v = y)，逆时针封闭
  const profile: SolidVec2[] = [[0, 0]];
  for (let k = 0; k < steps; k++) {
    profile.push([k * tread, (k + 1) * riser]);
    profile.push([(k + 1) * tread, (k + 1) * riser]);
  }
  profile.push([run, 0]);

  const tri = triangulatePolygon(profile, []);
  const builder = new SolidMeshBuilder();
  const hw = width / 2;
  const sideNeg: number[] = [];
  const sidePos: number[] = [];
  for (const p of tri.points) {
    // p = [z, y]
    sideNeg.push(builder.vertex(-hw, p[1], p[0]));
    sidePos.push(builder.vertex(hw, p[1], p[0]));
  }
  const normalNeg: Vec3 = [-1, 0, 0];
  const normalPos: Vec3 = [1, 0, 0];
  for (let t = 0; t < tri.triangles.length; t += 3) {
    const a = tri.triangles[t] as number;
    const b = tri.triangles[t + 1] as number;
    const c = tri.triangles[t + 2] as number;
    builder.triangle(sideNeg[a] as number, sideNeg[b] as number, sideNeg[c] as number, normalNeg);
    builder.triangle(sidePos[a] as number, sidePos[b] as number, sidePos[c] as number, normalPos);
  }

  // 侧面轮廓壁：统一逆时针（实体在左），外法线 (0, -eu, ev)
  const pts = signedArea(profile) >= 0 ? profile : [...profile].reverse();
  const n = pts.length;
  for (let i = 0; i < n; i++) {
    const a = pts[i] as SolidVec2;
    const b = pts[(i + 1) % n] as SolidVec2;
    const eu = b[0] - a[0];
    const ev = b[1] - a[1];
    const l = Math.hypot(eu, ev);
    if (l <= 1e-12) continue;
    const normal: Vec3 = [0, -eu / l, ev / l];
    const aNeg = builder.vertex(-hw, a[1], a[0]);
    const bNeg = builder.vertex(-hw, b[1], b[0]);
    const bPos = builder.vertex(hw, b[1], b[0]);
    const aPos = builder.vertex(hw, a[1], a[0]);
    builder.polygon([aNeg, bNeg, bPos, aPos], normal);
  }
  return builder.build(options);
}