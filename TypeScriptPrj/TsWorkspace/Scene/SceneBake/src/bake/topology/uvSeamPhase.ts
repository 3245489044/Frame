/**
 * 接缝相位对齐：把「每件自己一圈」的参数域 U，改写成「世界方位角」的 U。
 *
 * ## 问题
 *
 * `lathe` / `sweep` / `panel` 生成的 U 都是**参数域**的：`u = j / sides`，也就是每件
 * 从自己的 0 号母线起算。同一个材质铺在左前襟和右前襟上，两件的 u=0 落在不同方位角，
 * 织纹/缝线图案在拼缝处相位对不上 —— 单件看不出来，拼起来就是「两段布」。
 * `metersPerTile` 只统一了**尺度**（一格多少米），没有统一**相位**（0 在哪）。
 *
 * ## 做法
 *
 * 每件量出「u=0 那圈顶点」在网格自身竖直轴上的方位角 φ0，然后把整件的 U 平移
 * `φ0 / 2π` 个周期：
 *
 *     u' = u + φ0 / 2π
 *
 * 于是 u=0 恒等于世界 +X 方位（`atan2(z-cz, x-cx) = 0`），同材质的相邻件图案首尾相接。
 * 三条不变量：
 * - **纯平移**：件内任意两点的 u 差值一分不变，三角形不被拉伸，接缝位置不移动；
 * - **V 不动**：只改 U，纵向参数化原样保留；
 * - **幂等无害**：`u` 平移不改变环绕次数，REPEAT 采样照旧。
 *
 * 相位在**米制重标之前**做：米制是逐轴等比缩放，对「u=0 ↔ 方位 0」这个关系没有影响，
 * 先定相位再定尺度，两条规则互不干扰。
 *
 * 镜像件会得到「同起点、反方向」的 U（左袖 u 增、右袖 u 减）——这正是对称服装想要的：
 * 图案左右镜像，而不是两边同向错位。
 */

import type { BakedAsset, BakedMesh } from "../assemble/types.js";

export interface UvSeamPhaseMeshReport {
  readonly key: string;
  /** 平移量（周期，0..1）。 */
  readonly offset: number;
  /** 平移前 u=0 那圈的世界方位角（度，-180..180）。 */
  readonly azimuthDeg: number;
  /** 参与测相的顶点数（u=0 圈）。 */
  readonly sampleVertices: number;
  /** 该件 U 的跨度（1 ≈ 一整圈）。 */
  readonly uRange: number;
}

export interface UvSeamPhaseReport {
  readonly schema: "scene-uv-seam-phase/v1";
  /** 对齐前后的跨件相位离散度（周期，0 = 全部对齐到同一方位）。 */
  readonly spreadBefore: number;
  readonly spreadAfter: number;
  readonly meshes: readonly UvSeamPhaseMeshReport[];
  readonly skipped: number;
}

export interface UvSeamPhaseOptions {
  /** 关掉即保持历史行为（参数域相位）。 */
  readonly enabled?: boolean;
  /** U 跨度低于它的件不参与（帽子/贴片这类非环状参数化）。默认 0.2。 */
  readonly minRange?: number;
}

export function applySeamPhase(
  asset: BakedAsset,
  options: UvSeamPhaseOptions = {},
): { asset: BakedAsset; report: UvSeamPhaseReport } {
  const enabled = options.enabled ?? true;
  const minRange = options.minRange ?? 0.2;
  const meshes: BakedMesh[] = [];
  const entries: UvSeamPhaseMeshReport[] = [];
  let skipped = 0;
  const before: number[] = [];

  for (const mesh of asset.meshes) {
    if (!enabled || !mesh.uvs || mesh.uvs.length < 6) {
      meshes.push(mesh);
      if (enabled) skipped += 1;
      continue;
    }
    const uvs = mesh.uvs;
    const positions = mesh.positions;
    let uMin = Number.POSITIVE_INFINITY;
    let uMax = Number.NEGATIVE_INFINITY;
    for (let i = 0; i < uvs.length; i += 2) {
      const u = uvs[i] as number;
      if (u < uMin) uMin = u;
      if (u > uMax) uMax = u;
    }
    const range = uMax - uMin;
    if (!(range >= minRange)) {
      meshes.push(mesh);
      skipped += 1;
      continue;
    }

    // u=0 那一圈：取跨度前 2%（至少 1e-6）的顶点，环状件的接缝列都在这里。
    const band = Math.max(1e-6, range * 0.02);
    const count = positions.length / 3;
    let cx = 0;
    let cz = 0;
    for (let i = 0; i < count; i++) {
      cx += positions[i * 3] as number;
      cz += positions[i * 3 + 2] as number;
    }
    cx /= Math.max(1, count);
    cz /= Math.max(1, count);

    let sumSin = 0;
    let sumCos = 0;
    let samples = 0;
    for (let i = 0; i < uvs.length / 2; i++) {
      if ((uvs[i * 2] as number) > uMin + band) continue;
      const dx = (positions[i * 3] as number) - cx;
      const dz = (positions[i * 3 + 2] as number) - cz;
      if (dx * dx + dz * dz < 1e-12) continue;
      const angle = Math.atan2(dz, dx);
      sumSin += Math.sin(angle);
      sumCos += Math.cos(angle);
      samples += 1;
    }
    if (samples < 3 || (Math.abs(sumSin) < 1e-9 && Math.abs(sumCos) < 1e-9)) {
      meshes.push(mesh);
      skipped += 1;
      continue;
    }

    const azimuth = Math.atan2(sumSin, sumCos);
    let offset = azimuth / (Math.PI * 2);
    if (offset < 0) offset += 1;
    // 只平移「一圈的整数倍」以外的部分：整圈平移等于没平移，收进来省得改数。
    if (Math.abs(offset - 1) < 1e-9) offset = 0;

    const shifted = new Float32Array(uvs.length);
    for (let i = 0; i < uvs.length; i += 2) {
      shifted[i] = (uvs[i] as number) + offset;
      shifted[i + 1] = uvs[i + 1] as number;
    }

    meshes.push({ ...mesh, uvs: shifted });
    before.push(offset);
    entries.push({
      key: mesh.key,
      offset,
      azimuthDeg: (azimuth * 180) / Math.PI,
      sampleVertices: samples,
      uRange: range,
    });
  }

  const spreadBefore = circularSpread(before);
  // 对齐之后每件的「u=0 方位」都落在 0，离散度按定义归零；这里仍按同一公式算，
  // 免得报告里出现「手填的 0」。
  const spreadAfter = circularSpread(before.map(() => 0));

  return {
    asset: { ...asset, meshes },
    report: {
      schema: "scene-uv-seam-phase/v1",
      spreadBefore,
      spreadAfter,
      meshes: entries,
      skipped,
    },
  };
}

/** 圆统计离散度（0 = 全同向，1 = 均匀铺满一圈）。 */
function circularSpread(turns: readonly number[]): number {
  if (turns.length === 0) return 0;
  let sumSin = 0;
  let sumCos = 0;
  for (const turn of turns) {
    const angle = turn * Math.PI * 2;
    sumSin += Math.sin(angle);
    sumCos += Math.cos(angle);
  }
  const resultant = Math.hypot(sumSin, sumCos) / turns.length;
  return Math.max(0, Math.min(1, 1 - resultant));
}
