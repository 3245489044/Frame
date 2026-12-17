/**
 * 局部 ↔ 世界（XZ 平面）坐标变换与边界贴合判定（纯函数，零 THREE / 零 DOM 依赖）。
 *
 * 框架契约：frame 原点在框架中心；u → (cos, sin)，v → (−sin, cos)。
 */
import { axisExtent, halfAtYaw } from "./yaw.js";

/** 局部轴在世界中的单位方向：u → (cos, sin)，v → (−sin, cos)。 */
export function localAxisDirection(yaw: number, isU: boolean): { readonly x: number; readonly z: number } {
  const c = Math.cos(yaw);
  const s = Math.sin(yaw);
  return isU ? { x: c, z: s } : { x: -s, z: c };
}

/** 局部 (u, v) → 世界 (x, z)，原点在框架中心。 */
export function localToWorld(
  frame: { readonly cx: number; readonly cz: number; readonly yaw: number },
  point: { readonly u: number; readonly v: number },
): { readonly x: number; readonly z: number } {
  const c = Math.cos(frame.yaw);
  const s = Math.sin(frame.yaw);
  return {
    x: frame.cx + point.u * c - point.v * s,
    z: frame.cz + point.u * s + point.v * c,
  };
}

/** 世界 (x, z) → 局部 (u, v)：`localToWorld` 的逆变换。 */
export function worldToLocal(
  frame: { readonly cx: number; readonly cz: number; readonly yaw: number },
  point: { readonly x: number; readonly z: number },
): { readonly u: number; readonly v: number } {
  const c = Math.cos(frame.yaw);
  const s = Math.sin(frame.yaw);
  const dx = point.x - frame.cx;
  const dz = point.z - frame.cz;
  return { u: dx * c + dz * s, v: -dx * s + dz * c };
}

/**
 * 件是否完整落在可旋转矩形边界内。
 * 判据为“中心 + 半尺寸 ≤ 半可用长度”，不是仅判断中心点是否在界内。
 */
export function fitsLocal(query: {
  readonly world: { readonly w: number; readonly d: number };
  readonly yaw: number;
  readonly point: { readonly u: number; readonly v: number };
  readonly size: readonly [number, number];
  readonly localYaw: number;
  readonly pad?: number;
}): boolean {
  const spans = axisExtent(query.world, query.yaw);
  const half = halfAtYaw(query.size, query.localYaw);
  const pad = query.pad ?? 0.05;
  return (
    Math.abs(query.point.u) + half.hu <= spans.u / 2 + pad &&
    Math.abs(query.point.v) + half.hv <= spans.v / 2 + pad
  );
}
