/**
 * 曲面浮雕（relief）：沿**径向**把曲面顶起来或压下去的一层位移场。
 *
 * 为什么需要它：五官现在全是「外挂件」——鼻梁两个椭球、嘴一根八边形管、眼五层椭球。
 * 它们和脸是**两张皮**，相交处一定是硬缝，怎么调参数都消不掉。而脸本身是一张放样曲面，
 * 只要允许这张皮自己起伏，鼻梁、眼窝、唇线、颧弓就都成了**同一张面**的一部分，接缝不存在。
 *
 * 数学：一个浮雕 = (沿轴位置 t, 环向角 θ) 上的二维高斯核，位移沿该环的径向。
 *
 *   w = exp(−((t−at)/span)² − (Δθ/degSpan)²),   p′ = c + (p−c)·(1 + h·w/|p−c|)
 *
 * 用高斯而不用 smoothstep 的理由：高斯 C∞ 且各向同性，多个浮雕叠加时不会互相留下折痕；
 * smoothstep 的四阶不连续在两个浮雕交叠处会显成一条浅沟。
 */
import type * as THREE from "three";
import { SceneBakeError } from "../errors.js";

export interface ReliefBump {
  /** 沿脊线的归一化位置 0→1（0 = 起点，1 = 终点）。 */
  readonly at: number;
  /** 沿脊线的高斯尺度（0→1，同单位）；越小越「点状」。 */
  readonly span: number;
  /** 环向中心角（度）。0 = 正面（+z 侧），±180 = 背面。 */
  readonly deg: number;
  /** 环向高斯尺度（度）。 */
  readonly degSpan: number;
  /** 位移（米）。正 = 外凸（鼻梁/唇珠），负 = 内凹（眼窝/人中）。 */
  readonly height: number;
}

const DEG = Math.PI / 180;

function readBumps(value: unknown, key: string): ReliefBump[] {
  if (value === undefined || value === null) return [];
  if (!Array.isArray(value)) throw new SceneBakeError("props/param-invalid", `${key}: 必须是数组`);
  return value.map((item, index) => {
    const record = item as Record<string, unknown>;
    const at = Number(record["at"]);
    const span = Number(record["span"]);
    const deg = Number(record["deg"]);
    const degSpan = Number(record["degSpan"]);
    const height = Number(record["height"]);
    const checks: [string, number, boolean][] = [
      [`${key}[${index}].at`, at, Number.isFinite(at) && at >= 0 && at <= 1],
      [`${key}[${index}].span`, span, Number.isFinite(span) && span > 0 && span <= 1],
      [`${key}[${index}].deg`, deg, Number.isFinite(deg) && Math.abs(deg) <= 180],
      [`${key}[${index}].degSpan`, degSpan, Number.isFinite(degSpan) && degSpan > 0 && degSpan <= 180],
      [`${key}[${index}].height`, height, Number.isFinite(height) && Math.abs(height) <= 0.05],
    ];
    for (const [name, _value, ok] of checks) {
      if (!ok) throw new SceneBakeError("props/param-invalid", `${name}: 取值越界`, { relief: record });
    }
    return { at, span, deg, degSpan, height };
  });
}

/** 从配方参数读浮雕列表（缺省空）。 */
export function readRelief(params: Readonly<Record<string, unknown>>, key = "relief"): ReliefBump[] {
  const raw = params[key];
  if (raw === undefined) return [];
  return readBumps(raw, key);
}

/** 环向参考系：以 +z 为 0°，遇近平行的脊线退化时换 +x。 */
function frameOf(tangent: readonly [number, number, number]): {
  a: [number, number, number];
  b: [number, number, number];
} {
  const reference: [number, number, number] = Math.abs(tangent[2]) > 0.94 ? [1, 0, 0] : [0, 0, 1];
  const dot = tangent[0] * reference[0] + tangent[1] * reference[1] + tangent[2] * reference[2];
  let ax = reference[0] - tangent[0] * dot;
  let ay = reference[1] - tangent[1] * dot;
  let az = reference[2] - tangent[2] * dot;
  const length = Math.hypot(ax, ay, az) || 1;
  ax /= length;
  ay /= length;
  az /= length;
  return {
    a: [ax, ay, az],
    b: [
      tangent[1] * az - tangent[2] * ay,
      tangent[2] * ax - tangent[0] * az,
      tangent[0] * ay - tangent[1] * ax,
    ],
  };
}

/**
 * 对一个 sweep 几何施加浮雕。必须在**生成脊线之后、成壳之前**调用：
 * 位移沿径向，成壳（厚度/板）要在位移后的面上做偏移，否则内外两层会错位。
 */
export function applyRelief(
  geometry: THREE.BufferGeometry,
  spine: readonly (readonly [number, number, number])[],
  bumps: readonly ReliefBump[],
): THREE.BufferGeometry {
  if (bumps.length === 0) return geometry;
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) throw new SceneBakeError("relief/position-missing", "relief 需要 position 属性");
  if (spine.length < 2) throw new SceneBakeError("relief/spine-too-short", "relief 需要 ≥2 个脊线点");

  // 预计算每段的长度与累计长度，用于把顶点投到脊线上取归一化 t。
  const segments = spine.length - 1;
  const lengths: number[] = [];
  const cumulative: number[] = [0];
  for (let index = 0; index < segments; index += 1) {
    const a = spine[index]!;
    const b = spine[index + 1]!;
    const length = Math.hypot(b[0] - a[0], b[1] - a[1], b[2] - a[2]);
    lengths.push(length);
    cumulative.push(cumulative[index]! + length);
  }
  const total = cumulative[segments]! || 1;

  const clone = geometry.clone();
  const attribute = clone.getAttribute("position") as THREE.BufferAttribute;
  for (let vertex = 0; vertex < attribute.count; vertex += 1) {
    const px = attribute.getX(vertex);
    const py = attribute.getY(vertex);
    const pz = attribute.getZ(vertex);

    // 1) 投到脊线：最近段的最近点即该顶点的环心。
    let best = 0;
    let bestLocal = 0;
    let bestDistance = Infinity;
    for (let index = 0; index < segments; index += 1) {
      const a = spine[index]!;
      const b = spine[index + 1]!;
      const dx = b[0] - a[0];
      const dy = b[1] - a[1];
      const dz = b[2] - a[2];
      const square = dx * dx + dy * dy + dz * dz;
      const raw = square === 0 ? 0 : ((px - a[0]) * dx + (py - a[1]) * dy + (pz - a[2]) * dz) / square;
      const local = Math.min(1, Math.max(0, raw));
      const cx = a[0] + dx * local;
      const cy = a[1] + dy * local;
      const cz = a[2] + dz * local;
      const distance = (px - cx) ** 2 + (py - cy) ** 2 + (pz - cz) ** 2;
      if (distance < bestDistance) {
        bestDistance = distance;
        best = index;
        bestLocal = local;
      }
    }

    const a = spine[best]!;
    const b = spine[best + 1]!;
    const tangent: [number, number, number] = [
      (b[0] - a[0]) / (lengths[best]! || 1),
      (b[1] - a[1]) / (lengths[best]! || 1),
      (b[2] - a[2]) / (lengths[best]! || 1),
    ];
    const cx = a[0] + (b[0] - a[0]) * bestLocal;
    const cy = a[1] + (b[1] - a[1]) * bestLocal;
    const cz = a[2] + (b[2] - a[2]) * bestLocal;
    const t = (cumulative[best]! + lengths[best]! * bestLocal) / total;

    const rx = px - cx;
    const ry = py - cy;
    const rz = pz - cz;
    const radius = Math.hypot(rx, ry, rz);
    if (radius < 1e-9) continue;

    const { a: axisA, b: axisB } = frameOf(tangent);
    const angle = Math.atan2(
      rx * axisB[0] + ry * axisB[1] + rz * axisB[2],
      rx * axisA[0] + ry * axisA[1] + rz * axisA[2],
    );

    let shift = 0;
    for (const bump of bumps) {
      const axial = (t - bump.at) / bump.span;
      let difference = (angle / DEG - bump.deg) % 360;
      if (difference > 180) difference -= 360;
      if (difference < -180) difference += 360;
      const lateral = difference / bump.degSpan;
      const weight = Math.exp(-(axial * axial) - (lateral * lateral));
      if (weight > 1e-4) shift += bump.height * weight;
    }

    if (shift !== 0) {
      const scale = (radius + shift) / radius;
      attribute.setXYZ(vertex, cx + rx * scale, cy + ry * scale, cz + rz * scale);
    }
  }

  attribute.needsUpdate = true;
  clone.computeVertexNormals();
  clone.computeBoundingBox();
  clone.computeBoundingSphere();
  return clone;
}
