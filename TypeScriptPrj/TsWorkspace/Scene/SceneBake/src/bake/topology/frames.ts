import * as THREE from "three";
import { normalizeOr } from "../math/vectors.js";
import { SceneBakeError } from "../../errors.js";

/**
 * 旋转最小标架（Rotation Minimizing Frame，RMF），离散实现用 **双反射法**。
 *
 * 为什么不用 Frenet 标架：Frenet 的主法向在拐点处会翻转，沿曲线扫掠出来的曲面会
 * 突然拧一下——这正是本仓库早期「脊线一斜、宽厚自己互换」的根本原因。
 * 双反射法（Wang et al., ACM TOG 27(1), 2008）每帧只需两次平面反射，
 * 全局误差 O(h^4)，且不随拐点翻转。
 *
 * 契约：`normal` 是截面第一轴、`binormal = tangent × normal` 是第二轴，
 * 相邻帧之间绕切向的转动尽可能小（顺序固定，不会自己翻面）。
 */
export interface RotationFrame {
  readonly tangent: THREE.Vector3;
  readonly normal: THREE.Vector3;
  readonly binormal: THREE.Vector3;
}

/** 起始轴：优先世界 X，脊线接近 X 时退到世界 Z——保证「宽沿 X、厚沿 Z」的直觉。 */
function seedNormal(tangent: THREE.Vector3): THREE.Vector3 {
  const axis = Math.abs(tangent.x) < 0.9 ? new THREE.Vector3(1, 0, 0) : new THREE.Vector3(0, 0, 1);
  return normalizeOr(new THREE.Vector3().crossVectors(axis, tangent), new THREE.Vector3(0, 0, 1));
}

function stationTangents(points: readonly THREE.Vector3[]): THREE.Vector3[] {
  const tangents: THREE.Vector3[] = [];
  for (let i = 0; i < points.length; i++) {
    const previous = points[Math.max(0, i - 1)]!;
    const next = points[Math.min(points.length - 1, i + 1)]!;
    const tangent = new THREE.Vector3().subVectors(next, previous);
    tangents.push(
      tangent.lengthSq() < 1e-12
        ? tangents.length > 0
          ? tangents[tangents.length - 1]!.clone()
          : new THREE.Vector3(0, 1, 0)
        : tangent.normalize(),
    );
  }
  return tangents;
}

/**
 * 沿归一化弧长的角度表 `[[t, deg], …]`（`sweep.tilt` 与 `extrude / ops.sweep.twist` 共用解析与语义）。
 * t 必须非降序；超界取端点值；缺省 = 常值 `fallback`（默认 0°）。
 */
export function readAngleTable(value: unknown, key: string, label: string, fallback = 0): (t: number) => number {
  if (value === undefined || value === null) return () => fallback;
  if (!Array.isArray(value) || value.length === 0) {
    throw new SceneBakeError("props/param-invalid", `${label}.${key} 必须是 [[t, 度数], …] 表`, { value });
  }
  const pts: [number, number][] = [];
  for (const item of value) {
    if (
      !Array.isArray(item) ||
      item.length !== 2 ||
      typeof item[0] !== "number" ||
      typeof item[1] !== "number" ||
      !Number.isFinite(item[0]) ||
      !Number.isFinite(item[1])
    ) {
      throw new SceneBakeError("props/param-invalid", `${label}.${key} 表项必须是 [t, 度数]`, { value });
    }
    pts.push([item[0], item[1]]);
  }
  for (let i = 1; i < pts.length; i += 1) {
    if (pts[i]![0] < pts[i - 1]![0]) {
      throw new SceneBakeError("props/param-invalid", `${label}.${key} 的 t 必须非降序`, { value });
    }
  }
  const first = pts[0]!;
  const last = pts[pts.length - 1]!;
  return (t: number): number => {
    if (t <= first[0]) return first[1];
    if (t >= last[0]) return last[1];
    for (let i = 1; i < pts.length; i += 1) {
      const a = pts[i - 1]!;
      const b = pts[i]!;
      if (t <= b[0]) {
        if (b[0] === a[0]) return b[1];
        return a[1] + ((b[1] - a[1]) * (t - a[0])) / (b[0] - a[0]);
      }
    }
    return last[1];
  };
}

/** 绕切向旋转标架两轴（度）：与 `extrude.twist` 的 `(u cos − v sin, u sin + v cos)` 同一旋转方向。 */
export function rotateFrameAxes(rx: THREE.Vector3, ry: THREE.Vector3, deg: number): void {
  if (deg === 0) return;
  const rad = (deg * Math.PI) / 180;
  const cos = Math.cos(rad);
  const sin = Math.sin(rad);
  const nx = rx.clone().multiplyScalar(cos).addScaledVector(ry, sin);
  const ny = ry.clone().multiplyScalar(cos).addScaledVector(rx, -sin);
  rx.copy(nx);
  ry.copy(ny);
}

/**
 * @param seedAxis 可选：首站法向的偏好方向（会先投影到切向的垂直面）。
 *   不给 = 历史口径（世界 X，脊线近 X 时退 Z；sweep 用）；
 *   profileSweep 传 X / Y 以复现「轮廓 u→X、v→Y 沿 +Z 拉伸」的老 extrude 方位。
 */
export function rotationMinimizingFrames(points: readonly THREE.Vector3[], seedAxis?: THREE.Vector3): RotationFrame[] {
  if (points.length < 2) throw new Error("rotationMinimizingFrames 至少需要 2 个点");
  const tangents = stationTangents(points);
  const seed = seedAxis
    ? normalizeOr(
        new THREE.Vector3().copy(seedAxis).sub(tangents[0]!.clone().multiplyScalar(seedAxis.dot(tangents[0]!))),
        seedNormal(tangents[0]!),
      )
    : seedNormal(tangents[0]!);
  const normal0 = seed;
  const frames: RotationFrame[] = [
    {
      tangent: tangents[0]!.clone(),
      normal: normal0,
      binormal: normalizeOr(new THREE.Vector3().crossVectors(tangents[0]!, normal0), new THREE.Vector3(0, 0, 1)),
    },
  ];

  for (let i = 1; i < points.length; i++) {
    const previous = frames[i - 1]!;
    const v1 = points[i]!.clone().sub(points[i - 1]!);
    const c1 = v1.lengthSq();

    // 第一次反射：以 v1 的中垂面把上一帧折过去（切向随之转到「半路上」）。
    let reflectedNormal = previous.normal.clone();
    let reflectedTangent = previous.tangent.clone();
    if (c1 > 1e-14) {
      const scale1 = 2 / c1;
      reflectedNormal.sub(v1.clone().multiplyScalar(scale1 * previous.normal.dot(v1)));
      reflectedTangent.sub(v1.clone().multiplyScalar(scale1 * previous.tangent.dot(v1)));
    }

    // 第二次反射：把折过去的切向对齐到当前切向，法向跟着一起转。
    const v2 = tangents[i]!.clone().sub(reflectedTangent);
    const c2 = v2.lengthSq();
    let normal = reflectedNormal.clone();
    if (c2 > 1e-14) {
      normal.sub(v2.clone().multiplyScalar(2 / c2 * reflectedNormal.dot(v2)));
    }
    normal.sub(tangents[i]!.clone().multiplyScalar(normal.dot(tangents[i]!)));
    normal = normalizeOr(normal, seedNormal(tangents[i]!));

    frames.push({
      tangent: tangents[i]!.clone(),
      normal,
      binormal: normalizeOr(new THREE.Vector3().crossVectors(tangents[i]!, normal), new THREE.Vector3(0, 0, 1)),
    });
  }

  return frames;
}
