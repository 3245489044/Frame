/**
 * L2 生成器：由「语义描述」直接生成形体，替代在配方里手写一串剖面/脊线数字。
 *
 * 为什么需要它：`lathe` 的 `profile`、`sweep` 的 `spine` 都是**结果**而不是**意图**。
 * 想要「扣在头上的发盖」或「翻边肩甲」，只能先在心里算出十几个 `[半径,高度]`，
 * 一旦头围或肩宽变了，这十几个数字全部要重算——这就是此前反复调参的根源。
 *
 * 两个生成器：
 * - `skullCapGeometry`：给定颅骨的三个半轴，直接产出**贴着颅骨的发盖曲面**。
 *   前额极角 → 发际线位置，后脑极角 → 披到颈后多深，两者之间按方位角插值，
 *   于是「前高后低」的天然发线是算出来的，不是摆出来的。`uv.x` 取方位角，
 *   因此 `ripple` 的 `cycles` 就等于「一圈几道发绺」。
 * - `domeShellProfile`：给定穹顶的 `radius/height/翻边`，直接算出穹壳剖面。
 *   剖面是椭圆弧采样，所以穹顶是**穹顶**，不会因为手写点少了两三个而变成碟子。
 */

import * as THREE from "three";
import { SceneBakeError } from "../errors.js";

export interface SkullCapOptions {
  /** 颅骨半轴（米）。注意是半轴，不是直径。 */
  readonly rx: number;
  readonly ry: number;
  readonly rz: number;
  /** 前额方向的极角（度）：越小越露额头，60 左右是正常发际线。 */
  readonly front: number;
  /** 后脑方向的极角（度）：越大越往下披，130 左右到颈后。 */
  readonly back: number;
  readonly segments: number;
  readonly rings: number;
  /** 发量：把三个半轴一起放大 `1 + volume`（0 = 紧贴颅骨，0.05–0.12 是有体积的发型）。 */
  readonly volume?: number;
  /** 侧分角（度）：发际线在 +X 侧压低、-X 侧抬高，形成斜向分线；0 = 对称。 */
  readonly sidePart?: number;
}

const DEG = Math.PI / 180;

/** 贴着椭球颅骨的发盖：极角上界随方位角从 `front` 渐变到 `back`。 */
export function skullCapGeometry(options: SkullCapOptions): THREE.BufferGeometry {
  const { rx, ry, rz, front, back } = options;
  const segments = Math.max(8, Math.round(options.segments));
  const rings = Math.max(2, Math.round(options.rings));
  for (const [name, value] of [["rx", rx], ["ry", ry], ["rz", rz]] as const) {
    if (!Number.isFinite(value) || value <= 0) {
      throw new SceneBakeError("cap/radii-invalid", `skullCap 的 ${name} 必须是正数，实际: ${String(value)}`, { name, value });
    }
  }
  const frontDeg = Math.min(170, Math.max(10, front));
  const backDeg = Math.min(178, Math.max(12, back));
  if (backDeg <= frontDeg) {
    throw new SceneBakeError(
      "cap/angles-invalid",
      `skullCap 需要 back > front（后脑比前额披得低），实际 front=${frontDeg} back=${backDeg}`,
      { front: frontDeg, back: backDeg },
    );
  }

  const mid = (frontDeg + backDeg) / 2 * DEG;
  const amp = (backDeg - frontDeg) / 2 * DEG;
  const sidePart = Math.min(30, Math.max(-30, options.sidePart ?? 0)) * DEG;
  // 侧分：`sin(phi)` 在 ±X 取反号，于是发际线在两侧一高一低，读作斜向分线
  const thetaMaxAt = (phi: number): number => mid - amp * Math.cos(phi) + sidePart * Math.sin(phi);

  // 发量：整体外扩。加一点体积才有「发型」而不是「头盔」
  const volume = Math.max(-0.2, Math.min(0.4, options.volume ?? 0));
  const scale = 1 + volume;
  const ax = rx * scale;
  const ay = ry * scale;
  const az = rz * scale;

  const positions: number[] = [0, ay, 0];
  const normals: number[] = [0, 1, 0];
  const uvs: number[] = [0, 0.5];

  const push = (theta: number, phi: number, v: number): void => {
    const sinT = Math.sin(theta);
    const x = ax * sinT * Math.sin(phi);
    const y = ay * Math.cos(theta);
    const z = az * sinT * Math.cos(phi);
    positions.push(x, y, z);
    const nx = x / (ax * ax);
    const ny = y / (ay * ay);
    const nz = z / (az * az);
    const length = Math.hypot(nx, ny, nz) || 1;
    normals.push(nx / length, ny / length, nz / length);
    uvs.push(phi / (Math.PI * 2), v);
  };

  const rowStart: number[] = [0];
  for (let row = 1; row <= rings; row++) {
    rowStart.push(positions.length / 3);
    const v = row / rings;
    for (let column = 0; column < segments; column++) {
      const phi = (column / segments) * Math.PI * 2;
      push(v * thetaMaxAt(phi), phi, v);
    }
  }

  const indices: number[] = [];
  // 冠顶扇面
  for (let column = 0; column < segments; column++) {
    const a = rowStart[1] + column;
    const b = rowStart[1] + ((column + 1) % segments);
    indices.push(0, b, a);
  }
  // 行列环带（方位角回绕，接缝共用顶点，保证只有底边是边界边）
  for (let row = 1; row < rings; row++) {
    const upper = rowStart[row];
    const lower = rowStart[row + 1];
    for (let column = 0; column < segments; column++) {
      const next = (column + 1) % segments;
      indices.push(upper + column, lower + column, lower + next);
      indices.push(upper + column, lower + next, upper + next);
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

export interface DomeShellProfileOptions {
  /** 穹顶在水平方向的半径（米）。 */
  readonly radius: number;
  /** 穹顶顶点高出边缘的高度（米）。 */
  readonly height: number;
  /** 弧的终止极角（度）：90 时边缘竖直，>90 开始内收。 */
  readonly thetaMax?: number;
  /** 底部向外翻的唇边宽度（米），0 = 不翻边。 */
  readonly flange?: number;
  /** 唇边向下的厚度（米）。 */
  readonly lip?: number;
  /** 弧采样点数（不含唇边）。 */
  readonly samples?: number;
}

/** 生成 lathe 可用的穹壳剖面：从顶点 `(0, height)` 一路到唇边下端。 */
export function domeShellProfile(options: DomeShellProfileOptions): [number, number][] {
  const { radius, height } = options;
  if (!(radius > 0) || !(height > 0)) {
    throw new SceneBakeError(
      "cap/dome-invalid",
      `domeShell 需要 radius/height 为正，实际 radius=${String(radius)} height=${String(height)}`,
      { radius, height },
    );
  }
  const thetaMax = (options.thetaMax ?? 92) * DEG;
  const flange = Math.max(0, options.flange ?? 0);
  const lip = Math.max(0, options.lip ?? 0);
  const samples = Math.max(4, Math.round(options.samples ?? 14));

  const cosMax = Math.cos(thetaMax);
  const vertical = height / (1 - cosMax);

  const profile: [number, number][] = [];
  for (let index = 0; index <= samples; index++) {
    const theta = (index / samples) * thetaMax;
    profile.push([radius * Math.sin(theta), vertical * (Math.cos(theta) - cosMax)]);
  }
  if (flange > 0 || lip > 0) {
    const rimRadius = radius * Math.sin(thetaMax);
    profile.push([rimRadius + flange * 0.45, -lip * 0.35]);
    profile.push([rimRadius + flange, -lip * 0.8]);
    profile.push([rimRadius + flange * 0.9, -lip]);
  }
  return profile;
}
