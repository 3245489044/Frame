/**
 * L2 生成器：由「语义描述」直接生成形体，替代在配方里手写一串剖面/脊线数字。
 *
 * 为什么需要它：`lathe` 的 `profile`、`sweep` 的 `spine` 都是**结果**而不是**意图**。
 * 想要「扣在头上的发盖」或「下翻的甲缘」，只能先在心里算出十几个 `[半径,高度]`，
 * 一旦头围或肩宽变了，这十几个数字全部要重算——这就是此前反复调参的根源。
 *
 * 三个生成器：
 * - `skullCapGeometry`：给定颅骨的三个半轴，直接产出**贴着颅骨的发盖曲面**。
 *   前额极角 → 发际线位置，后脑极角 → 披到颈后多深，两者之间按方位角插值，
 *   于是「前高后低」的天然发线是算出来的，不是摆出来的。`uv.x` 取方位角，
 *   因此 `ripple` 的 `cycles` 就等于「一圈几道发绺」。发量按**三个方向分别给**：
 *   此前只有一个 `volume`，想加侧厚只能整体放大，于是发盖同时变成僧帽。
 * - `crestGeometry`：颅顶那一束挑起的头发（沿倾斜脊线扫掠，根粗梢尖），独立成件
 *   而不是塞进发盖——塞进去只能靠把 `volumeTop` 拉很大，那会把整圈发际线一起抬起来。
 * - `domeShellProfile`：给定穹顶的 `radius/height/翻边`，直接算出穹壳剖面。
 *   剖面是椭圆弧采样，所以穹顶是**穹顶**，不会因为手写点少了两三个而变成碟子；
 *   翻边沿**球面弧继续下垂**（不是赤道面上的水平盘子），这是「甲缘」读成甲缘、
 *   而不是「飞盘帽檐」的关键。
 */

import * as THREE from "three";
import { SceneBakeError } from "../errors.js";
import { sweepGeometry } from "./shape/sweep.js";
import { DEG } from "./math/constants.js";

export interface SkullCapSweepPartOptions {
  /** 分缝的方位角（度，0 指向 +Z，正值朝 +X）。 */
  readonly deg: number;
  /** 该方位角的额外外扩（0.08 = 那一绺比周围厚 8%）。 */
  readonly amp: number;
  /** 高斯半宽（度，默认 22）：只影响分缝两侧。 */
  readonly sigmaDeg?: number;
}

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
  /** 均匀发量：三轴一起放大 `1 + volume`（0 = 紧贴颅骨）。 */
  readonly volume?: number;
  /** 只放大竖直方向：颅顶高出来的那部分体积。 */
  readonly volumeTop?: number;
  /** 只放大左右方向：两侧厚度（决定头型宽窄）。 */
  readonly volumeSide?: number;
  /** 只放大前后方向：后脑体积（决定有没有后脑勺）。 */
  readonly volumeBack?: number;
  /** 侧分角（度）：发际线在 +X 侧压低、-X 侧抬高，形成斜向分线；0 = 对称。 */
  readonly sidePart?: number;
  /** 一绺外扩：把「贴头皮」改成「有分缝」。 */
  readonly sweepPart?: SkullCapSweepPartOptions;
}

/**
 * 贴着椭球颅骨的发盖：极角上界随方位角从 `front` 渐变到 `back`，
 * 三轴发量各自独立，另可按方位角叠一绺外扩。
 */
export function skullCapGeometry(options: SkullCapOptions): THREE.BufferGeometry {
  const { rx, ry, rz, front, back } = options;
  const segments = Math.max(8, Math.round(options.segments));
  const rings = Math.max(2, Math.round(options.rings));
  for (const [name, value] of [
    ["rx", rx],
    ["ry", ry],
    ["rz", rz],
  ] as const) {
    if (!Number.isFinite(value) || value <= 0) {
      throw new SceneBakeError("cap/radii-invalid", `skullCap 的 ${name} 必须是正数，实际: ${String(value)}`, {
        name,
        value,
      });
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

  const mid = ((frontDeg + backDeg) / 2) * DEG;
  const amp = ((backDeg - frontDeg) / 2) * DEG;
  const sidePart = Math.min(30, Math.max(-30, options.sidePart ?? 0)) * DEG;
  // 侧分：`sin(phi)` 在 ±X 取反号，于是发际线两侧一高一低，读作斜向分线
  const thetaMaxAt = (phi: number): number => mid - amp * Math.cos(phi) + sidePart * Math.sin(phi);

  // 发量：三轴分开。均匀 `volume` 作为基线，逐轴增量叠在上面。
  const volume = Math.max(-0.2, Math.min(0.4, options.volume ?? 0));
  const scaleSide = Math.max(0.6, Math.min(1.6, 1 + volume + (options.volumeSide ?? 0)));
  const scaleTop = Math.max(0.6, Math.min(1.6, 1 + volume + (options.volumeTop ?? 0)));
  const scaleBack = Math.max(0.6, Math.min(1.6, 1 + volume + (options.volumeBack ?? 0)));
  const ax = rx * scaleSide;
  const ay = ry * scaleTop;
  const az = rz * scaleBack;

  // 一绺外扩：方位角上的高斯。太窄读成「一根角」，太宽就是整体变胖。
  const sweep = options.sweepPart;
  const sweepDeg = sweep ? sweep.deg : 0;
  const sweepAmp = sweep ? Math.max(0, Math.min(0.3, sweep.amp)) : 0;
  const sweepSigma = Math.max(4, sweep?.sigmaDeg ?? 22) * DEG;
  const sweepScaleAt = (phi: number): number => {
    if (sweepAmp <= 0) return 1;
    const delta = Math.atan2(Math.sin(phi - sweepDeg * DEG), Math.cos(phi - sweepDeg * DEG));
    const u = delta / sweepSigma;
    return 1 + sweepAmp * Math.exp(-u * u);
  };

  const positions: number[] = [0, ay, 0];
  const normals: number[] = [0, 1, 0];
  const uvs: number[] = [0, 0.5];

  const push = (theta: number, phi: number, v: number): void => {
    const sinT = Math.sin(theta);
    const grow = sweepScaleAt(phi);
    const x = ax * sinT * Math.sin(phi) * grow;
    const y = ay * Math.cos(theta);
    const z = az * sinT * Math.cos(phi) * grow;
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
    const a = rowStart[1]! + column;
    const b = rowStart[1]! + ((column + 1) % segments);
    indices.push(0, b, a);
  }
  // 行列环带（方位角回绕，接缝共用顶点，保证只有底边是边界边）
  for (let row = 1; row < rings; row++) {
    const upper = rowStart[row]!;
    const lower = rowStart[row + 1]!;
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

export interface CrestOptions {
  /** 根部位置（一般是颅顶略后：`[0, ay*0.98, -rz*0.14]`）。 */
  readonly base: readonly [number, number, number];
  /** 束长（米）。 */
  readonly height: number;
  /** 根部半径（米）。 */
  readonly radius: number;
  /** 相对竖直方向的前后倾角（度）：正 = 朝 +Z（前），负 = 朝后。 */
  readonly tiltDeg: number;
  /** 另加的横向弯曲（米，正值朝 +X），让束不僵直。 */
  readonly bow?: number;
  readonly sides?: number;
}

/**
 * 颅顶发束：一条前倾/后倾的锥形管，根粗、末梢收成尖。
 *
 * 单独成件的理由：顶束要的是「离开头皮的体积」，塞进发盖只能靠把 `volumeTop`
 * 拉大，那会把整圈发际线一起抬起来——两个意图必须由两个件表达。
 */
export function crestGeometry(options: CrestOptions): THREE.BufferGeometry {
  const { base, height, radius } = options;
  if (!(height > 0) || !(radius > 0)) {
    throw new SceneBakeError(
      "cap/crest-invalid",
      `crest 需要 height/radius 为正，实际 height=${String(height)} radius=${String(radius)}`,
      { height, radius },
    );
  }
  const tilt = Math.max(-80, Math.min(80, options.tiltDeg ?? 0)) * DEG;
  const bow = Math.max(-0.2, Math.min(0.2, options.bow ?? 0));
  const stations = [
    [0, 0],
    [0.35, 0.25],
    [0.7, 0.55],
    [1, 1],
  ] as const;
  const spine = stations.map(
    ([along, bend]) =>
      [
        base[0] + bow * bend,
        base[1] + Math.cos(tilt) * height * along,
        base[2] + Math.sin(tilt) * height * along,
      ] as [number, number, number],
  );
  const taper = [1, 0.72, 0.4, 0.06];
  const radii = taper.map((k) => [radius * k, radius * k * 0.85] as [number, number]);

  return sweepGeometry({
    spine,
    radii,
    sides: Math.max(6, Math.round(options.sides ?? 12)),
    refine: 2,
    capStart: true,
    capEnd: true,
  });
}

export interface DomeShellProfileOptions {
  /** 穹顶在水平方向的半径（米）。 */
  readonly radius: number;
  /** 穹顶顶点高出边缘的高度（米）。 */
  readonly height: number;
  /** 弧的终止极角（度）：90 时边缘竖直，>90 开始内收。 */
  readonly thetaMax?: number;
  /** 边缘继续**沿弧下垂**的长度（米），0 = 不翻边。 */
  readonly flange?: number;
  /** 末梢再向内收的厚度（米）：让边缘有板边，不是一张纸的断口。 */
  readonly lip?: number;
  /** 弧采样点数（不含翻边）。 */
  readonly samples?: number;
}

/**
 * 生成 lathe 可用的穹壳剖面：从顶点 `(0, height)` 一路到翻边末端。
 *
 * 翻边不再是「赤道面上的水平外扩」——那是肩甲读成飞盘的直接原因。现在 `flange`
 * 是**沿弧继续下垂的长度**：转过 thetaMax 之后椭圆弧自然向下并略微内收，边缘像甲片
 * 一样扣下来；`lip` 再把最后一段往里收，形成可见板边。长度单位是米，用 `|dP/dθ|`
 * 换算成极角，所以改 radius/height 之后翻边长度不变。
 */
export function domeShellProfile(options: DomeShellProfileOptions): [number, number][] {
  const { radius, height } = options;
  if (!(radius > 0) || !(height > 0)) {
    throw new SceneBakeError(
      "cap/dome-invalid",
      `domeShell 需要 radius/height 为正，实际 radius=${String(radius)} height=${String(height)}`,
      { radius, height },
    );
  }
  const thetaMaxDeg = Math.min(178, Math.max(10, options.thetaMax ?? 92));
  const thetaMax = thetaMaxDeg * DEG;
  const flange = Math.max(0, options.flange ?? 0);
  const lip = Math.max(0, options.lip ?? 0);
  const samples = Math.max(4, Math.round(options.samples ?? 14));

  const cosMax = Math.cos(thetaMax);
  const vertical = height / (1 - cosMax);

  const rim = (theta: number): [number, number] => [
    radius * Math.sin(theta),
    vertical * (Math.cos(theta) - cosMax),
  ];
  const profile: [number, number][] = [];
  for (let index = 0; index <= samples; index++) {
    profile.push(rim((index / samples) * thetaMax));
  }

  if (flange > 0 || lip > 0) {
    // 弧长速度 |dP/dθ|：把「米」换算成极角，翻边长度不随手写点数变
    const speed = Math.hypot(radius * Math.cos(thetaMax), vertical * Math.sin(thetaMax));
    const extra = speed > 1e-9 ? flange / speed : 0;
    const limit = 178 * DEG - thetaMax;
    const extraTheta = Math.max(0, Math.min(extra, limit));
    const segments = extraTheta > 1e-6 ? Math.max(2, Math.round((extraTheta / (thetaMax || 1e-6)) * samples)) : 0;
    for (let index = 1; index <= segments; index++) {
      const u = index / segments;
      const point = rim(thetaMax + extraTheta * u);
      // 末梢内收只在最后 25% 生效：整条压扁会把下垂弧又变成「线性外扩」
      const inward = lip * Math.max(0, (u - 0.75) / 0.25);
      profile.push([Math.max(0, point[0] - inward), point[1] - inward * 0.35]);
    }
  }
  return profile;
}
