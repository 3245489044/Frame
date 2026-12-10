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
  /** 沿脊线的高斯尺度（0→1，同单位）；越小越「点状」。compact 核下即**支撑半径**。 */
  readonly span: number;
  /** 环向中心角（度）。0 = 正面（+z 侧），±180 = 背面。 */
  readonly deg: number;
  /** 环向高斯尺度（度）。 */
  readonly degSpan: number;
  /** 位移（米）。正 = 外凸（鼻梁/唇珠），负 = 内凹（眼窝/人中）。 */
  readonly height: number;
  /**
   * 核形状。默认 "gaussian"。
   *
   * "gaussian" 的支撑是无限大的：`span` 是 σ，在 `at ± span` 处权重仍有 0.37，
   * `at ± 2·span` 处还有 0.018。于是「让起伏平滑」所需的宽 span 必然「污染邻居」——
   * 实测鼻梁的 at 落在鼻根、span 0.135，把眼线高度（距 at 只有 0.075）也推前 7.7 mm，
   * 而眼球/眼睑补片不跟着走，眼睛上半整片沉进皮肤。这是核的性质，不是参数能调的。
   *
   * "compact" 用紧支撑核 w = (1−u²)³（|u| < 1，u = hypot(轴向, 环向)）：
   * 支撑外**严格为 0**，且在 |u| = 1 处值与一二阶导都为 0，仍然 C² 平滑。
   * 于是「局部」与「平滑」不再互相矛盾 —— 需要限定作用范围的特征（鼻、唇、眼窝、
   * 颏唇沟）用它；需要与邻居自然融合的大面积起伏（颅顶、颊部整体鼓起）仍可用 gaussian。
   */
  readonly shape?: ReliefShape;
}

export type ReliefShape = "gaussian" | "compact";

const RELIEF_SHAPES: readonly ReliefShape[] = ["gaussian", "compact"];

/**
 * 位移方向。
 *
 * - `normal`（默认）：沿该顶点处**表面的外法线**平移 `shift` 米。位移量与截面尺寸无关，
 *   椭圆截面、锥形收窄、球冠处都不会改变「隆起 3 mm」的实际含义，也不会自交。
 * - `radial`：沿「顶点到脊线」的径向缩放。只在圆形截面上与 `normal` 等价；
 *   椭圆截面（rx≠rz）上两者夹角可达 30°+，在下颌那种陡收窄处会把相邻站的推出方向
 *   互相拧起来，表面自交 → 逐站的 z-fighting（实测正脸下半部 4 条断续白花纹）。
 *   保留它只为兼容既有配方，新配方一律用 `normal`。
 */
export type ReliefDirection = "normal" | "radial";

const RELIEF_DIRECTIONS: readonly ReliefDirection[] = ["normal", "radial"];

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
    const shape = record["shape"] === undefined ? "gaussian" : String(record["shape"]);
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
    if (!RELIEF_SHAPES.includes(shape as ReliefShape)) {
      throw new SceneBakeError("props/param-invalid", `${key}[${index}].shape: 未知核形状`, {
        relief: record,
        allowed: RELIEF_SHAPES,
      });
    }
    return { at, span, deg, degSpan, height, shape: shape as ReliefShape };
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
 * 脊线框架：把「点投到脊线上」所需的段长与累计长预计算一次。
 *
 * 单独成公共函数，是为了让**建造**（`applyRelief` 逐顶点位移）与**查询**
 * （外部问「脸上这一处的浮雕抬了多少」）走同一条投影。此前这条投影只活在
 * `applyRelief` 的循环体里，任何需要「某点抬了多少」的地方都只能重写一遍，
 * 而重写必然与建造漂移——这是本项目反复付学费的地方。
 */
export interface ReliefFrame {
  readonly spine: readonly (readonly [number, number, number])[];
  readonly lengths: readonly number[];
  readonly cumulative: readonly number[];
  readonly total: number;
}

export function buildReliefFrame(
  spine: readonly (readonly [number, number, number])[],
): ReliefFrame {
  if (spine.length < 2) {
    throw new SceneBakeError("relief/spine-too-short", "relief 需要 ≥2 个脊线点");
  }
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
  return { spine, lengths, cumulative, total: cumulative[segments]! || 1 };
}

/** 一个点在脊线框架里的定位：沿轴参数 t、环心、切向、半径、环向角（弧度）。 */
export interface ReliefProbe {
  readonly t: number;
  readonly center: readonly [number, number, number];
  readonly tangent: readonly [number, number, number];
  readonly radius: number;
  readonly angle: number;
}

/** 把点投到脊线上（最近段的最近点）。返回 null 表示点落在脊线上，无环向角可言。 */
export function probeRelief(
  frame: ReliefFrame,
  point: readonly [number, number, number],
): ReliefProbe | null {
  const { spine, lengths, cumulative, total } = frame;
  const segments = spine.length - 1;
  const px = point[0];
  const py = point[1];
  const pz = point[2];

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
  const segmentLength = lengths[best]! || 1;
  const tangent: [number, number, number] = [
    (b[0] - a[0]) / segmentLength,
    (b[1] - a[1]) / segmentLength,
    (b[2] - a[2]) / segmentLength,
  ];
  const center: [number, number, number] = [
    a[0] + (b[0] - a[0]) * bestLocal,
    a[1] + (b[1] - a[1]) * bestLocal,
    a[2] + (b[2] - a[2]) * bestLocal,
  ];
  const rx = px - center[0];
  const ry = py - center[1];
  const rz = pz - center[2];
  const radius = Math.hypot(rx, ry, rz);
  if (radius < 1e-9) return null;

  const { a: axisA, b: axisB } = frameOf(tangent);
  const angle = Math.atan2(
    rx * axisB[0] + ry * axisB[1] + rz * axisB[2],
    rx * axisA[0] + ry * axisA[1] + rz * axisA[2],
  );
  return {
    t: (cumulative[best]! + lengths[best]! * bestLocal) / total,
    center,
    tangent,
    radius,
    angle,
  };
}

/**
 * 给定轴参数 t 与环向角（弧度），求浮雕的位移量（米）。
 *
 * 这是浮雕的**唯一**求值入口：建造（逐顶点）与查询（任意参数点）都调它，
 * 所以「烘出来抬了多少」与「查询说那里抬了多少」不可能不一致。
 */
export function reliefShiftAt(t: number, angle: number, bumps: readonly ReliefBump[]): number {
  let shift = 0;
  for (const bump of bumps) {
    const axial = (t - bump.at) / bump.span;
    let difference = (angle / DEG - bump.deg) % 360;
    if (difference > 180) difference -= 360;
    if (difference < -180) difference += 360;
    const lateral = difference / bump.degSpan;
    if (bump.shape === "compact") {
      // 紧支撑核：u 为归一化椭圆半径，支撑外严格 0，支撑边界处 C² 连续。
      const u = Math.hypot(axial, lateral);
      if (u < 1) {
        const inner = 1 - u * u;
        shift += bump.height * (inner * inner * inner);
      }
    } else {
      const weight = Math.exp(-(axial * axial) - (lateral * lateral));
      if (weight > 1e-4) shift += bump.height * weight;
    }
  }
  return shift;
}

/**
 * 对一个 sweep 几何施加浮雕。必须在**生成脊线之后、成壳之前**调用：
 * 位移沿径向，成壳（厚度/板）要在位移后的面上做偏移，否则内外两层会错位。
 */
export function applyRelief(
  geometry: THREE.BufferGeometry,
  spine: readonly (readonly [number, number, number])[],
  bumps: readonly ReliefBump[],
  direction: ReliefDirection = "normal",
): THREE.BufferGeometry {
  if (bumps.length === 0) return geometry;
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) throw new SceneBakeError("relief/position-missing", "relief 需要 position 属性");
  if (spine.length < 2) throw new SceneBakeError("relief/spine-too-short", "relief 需要 ≥2 个脊线点");

  const clone = geometry.clone();
  // `direction:"normal"` 必须先把**原始面**的法线算出来：位移方向用的是「这一处表面朝哪」，
  // 不是「相对于脊线中心朝哪」。若用径向，椭圆截面（rx≠rz）上两个方向不等，
  // 在陡收窄的下颌处夹角可达 30°+，相邻站的推出方向互相拧 → 面自交 → 逐站 z-fighting。
  const needsNormals = direction === "normal";
  if (needsNormals && !clone.getAttribute("normal")) clone.computeVertexNormals();
  const normal = needsNormals ? (clone.getAttribute("normal") as THREE.BufferAttribute) : undefined;

  // 脊线框架（段长/累计长/总长）只算一次；投影与核求值都走公共函数，
  // 与外部查询共用同一份实现——这才谈得上「查询说抬多少，烘出来就是多少」。
  const frame = buildReliefFrame(spine);

  const attribute = clone.getAttribute("position") as THREE.BufferAttribute;
  for (let vertex = 0; vertex < attribute.count; vertex += 1) {
    const px = attribute.getX(vertex);
    const py = attribute.getY(vertex);
    const pz = attribute.getZ(vertex);

    const probe = probeRelief(frame, [px, py, pz]);
    if (probe === null) continue;
    const shift = reliefShiftAt(probe.t, probe.angle, bumps);
    if (shift === 0) continue;

    if (normal) {
      // 沿该顶点的**真实外法线**平移。位移量以米为单位，与半径无关——
      // 这是「隆起 3 mm」在任何截面尺寸下都等于 3 mm 的唯一写法。
      attribute.setXYZ(
        vertex,
        px + normal.getX(vertex) * shift,
        py + normal.getY(vertex) * shift,
        pz + normal.getZ(vertex) * shift,
      );
    } else {
      // 径向分支：沿「顶点到环心」缩放，只在圆形截面上与法线方向等价。
      const scale = (probe.radius + shift) / probe.radius;
      const [cx, cy, cz] = probe.center;
      attribute.setXYZ(vertex, cx + (px - cx) * scale, cy + (py - cy) * scale, cz + (pz - cz) * scale);
    }
  }

  attribute.needsUpdate = true;
  clone.computeVertexNormals();
  clone.computeBoundingBox();
  clone.computeBoundingSphere();
  return clone;
}
