/**
 * 局部 ↔ 世界（XZ 平面）坐标变换与边界贴合判定（纯函数，零 THREE / 零 DOM 依赖）。
 *
 * 框架契约（唯一口径，2026-12-21 统一）：
 * - frame 原点在框架中心；`yaw` 的正方向 ≡ three.js `Object3D.rotation.y` 正方向
 *   （右手系绕 +Y）；模型件的局部 `+Z` 是外法线（右山 `+π/2` → `+u`）。
 * - u → (cos, −sin)，v → (sin, cos)；局部 (u, v) → 世界 = C + u·U + v·V，
 *   与 `new THREE.Object3D(); o.rotation.y = yaw; o.position.set(u, 0, v)` 逐位一致：
 *   `x = u·c + v·s`，`z = −u·s + v·c`。
 * - 旧实现（`u → (cos, sin), v → (−sin, cos)`，等价 `rotation.y = −yaw`）是反向手性：
 *   地块 yaw=±π/2 时位置与朝向互相镜像，整栋里外翻转/散架。已废弃，禁止在包间另抄一份。
 *
 * `SceneLayout/src/modular/frame.ts` 的坐标函数直接从这里再导出，不再保留第二份实现。
 */
import { axisExtent, halfAtYaw } from "./yaw.js";

/** 局部轴在世界中的单位方向（three 口径）：u → (cos, −sin)，v → (sin, cos)。 */
export function localAxisDirection(yaw: number, isU: boolean): { readonly x: number; readonly z: number } {
  const c = Math.cos(yaw);
  const s = Math.sin(yaw);
  return isU ? { x: c, z: -s } : { x: s, z: c };
}

/** 局部 (u, v) → 世界 (x, z)，原点在框架中心。与 three.js `rotation.y = yaw` 同手性。 */
export function localToWorld(
  frame: { readonly cx: number; readonly cz: number; readonly yaw: number },
  point: { readonly u: number; readonly v: number },
): { readonly x: number; readonly z: number } {
  const c = Math.cos(frame.yaw);
  const s = Math.sin(frame.yaw);
  return {
    x: frame.cx + point.u * c + point.v * s,
    z: frame.cz - point.u * s + point.v * c,
  };
}

/** 世界 (x, z) → 局部 (u, v)：`localToWorld` 的逆变换（旋转矩阵转置）。 */
export function worldToLocal(
  frame: { readonly cx: number; readonly cz: number; readonly yaw: number },
  point: { readonly x: number; readonly z: number },
): { readonly u: number; readonly v: number } {
  const c = Math.cos(frame.yaw);
  const s = Math.sin(frame.yaw);
  const dx = point.x - frame.cx;
  const dz = point.z - frame.cz;
  return { u: dx * c - dz * s, v: dx * s + dz * c };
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