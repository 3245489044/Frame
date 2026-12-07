/**
 * 布板生成器（`panel`）：一块「随高度张开的布/皮」，不是回转体。
 *
 * 为什么需要它（这是外套读作百褶裙的根因）：`lathe` 只能表达「绕轴转一段角度」，
 * 它的半径是**剖面**的函数；而开襟外套要的是「前襟随高度张开（角度）」与
 * 「下摆向外张开（半径）」同时沿高度变化，再加一圈褶。三者在 `lathe` 的四组剖面半径里
 * 互相拉扯，改一个必然坏两个。
 *
 * `panel` 把三件事拆成三个正交的量：
 * - 每一站的**半径** `r` 与**方位区间** `arc`（起始/跨度，度）；前中缝的宽度由 arc 直接定义；
 * - **下摆外扩** `hem.flare`：只在靠下的段把半径按幂曲线放大（A 字是斜率问题，不是整体宽度）；
 * - **褶** `pleats{count,depth}`：沿方位角逐点加减半径，改变的是**截面形状**（读作褶），
 *   不是法向起伏——后者是 `wrinkle`，由表面层负责。
 *
 * 截面永远水平：布板走的是重力下的垂坠，脊线即使前倾，横截面也不跟着倾斜。
 * 这条选择让「同一份 arc 在三片布上拼成一件外套」不需要对齐三套标架。
 */

import * as THREE from "three";
import { SceneBakeError } from "../errors.js";

export interface PanelSection {
  /** 沿脊线的归一化位置（按弧长，0 = 起点，1 = 终点）。 */
  readonly t: number;
  /** 该站横截面半径（米）：弧的半径，不是半宽。 */
  readonly r: number;
  /** 方位角区间 `[起始, 跨度]`（度；0 指向 +Z，正值朝 +X）。缺省沿用上一站的区间。 */
  readonly arc?: readonly [number, number];
}

export interface PanelPleatsOptions {
  /** 褶数（沿 arc 的周期数）。 */
  readonly count: number;
  /** 褶深（米，半径的峰谷半幅）。 */
  readonly depth: number;
}

export interface PanelHemOptions {
  /** 下摆外扩系数：末站半径放大 `1 + flare`（0.6 = 末站比剖面值宽 60%）。 */
  readonly flare?: number;
  /** 外扩从哪个归一化高度开始（0.5 = 腰以下才开始张开）。 */
  readonly start?: number;
  /** 幂指数：2 时是「越往下越快」的 A 字，1 是直线外扩。 */
  readonly power?: number;
  /** 下摆边缘的径向波浪（周期数）。 */
  readonly waveCycles?: number;
  /** 该波浪的径向振幅（米，只作用在下摆附近）。 */
  readonly waveAmplitude?: number;
}

export interface PanelOptions {
  /** 脊线：至少 2 点；站的位置按这条折线的**弧长**取样。 */
  readonly spine: readonly (readonly [number, number, number])[];
  /** 逐站剖面：t 必须覆盖 0..1 且递增（中间站由插值补齐）。 */
  readonly sections: readonly PanelSection[];
  /** 方位向分段（每站），3–128。 */
  readonly sides: number;
  readonly pleats?: PanelPleatsOptions;
  readonly hem?: PanelHemOptions;
}

const DEG = Math.PI / 180;

/** 折线按弧长取点：t=0 取首点、t=1 取末点，中间线性插值。 */
function pointAt(spine: readonly (readonly [number, number, number])[], t: number): THREE.Vector3 {
  const lengths: number[] = [0];
  let total = 0;
  for (let i = 1; i < spine.length; i++) {
    const previous = spine[i - 1]!;
    const current = spine[i]!;
    total += Math.hypot(current[0] - previous[0], current[1] - previous[1], current[2] - previous[2]);
    lengths.push(total);
  }
  if (!(total > 1e-9)) {
    const first = spine[0]!;
    return new THREE.Vector3(first[0], first[1], first[2]);
  }
  const target = Math.min(1, Math.max(0, t)) * total;
  let segment = 1;
  while (segment < lengths.length - 1 && lengths[segment]! < target) segment++;
  const before = lengths[segment - 1]!;
  const after = lengths[segment]!;
  const u = after - before > 1e-9 ? (target - before) / (after - before) : 0;
  const a = spine[segment - 1]!;
  const b = spine[segment]!;
  return new THREE.Vector3(
    a[0] + (b[0] - a[0]) * u,
    a[1] + (b[1] - a[1]) * u,
    a[2] + (b[2] - a[2]) * u,
  );
}

export interface PanelSampledSection {
  readonly t: number;
  readonly r: number;
  readonly arc: readonly [number, number];
}

/**
 * 逐站剖面采样：中间按 t 线性补齐；半径与方位区间各自按 t 线性插值
 * （不混算，否则开襟边会被半径变化带歪）。
 */
export function samplePanelSections(
  sections: readonly PanelSection[],
  stations: number,
): PanelSampledSection[] {
  if (sections.length < 2) {
    throw new SceneBakeError("panel/sections-invalid", "panel.sections 至少需要 2 站（起点与终点）", {
      sections: sections.length,
    });
  }
  const sorted = [...sections].sort((a, b) => a.t - b.t);
  for (let i = 1; i < sorted.length; i++) {
    if (!(sorted[i]!.t > sorted[i - 1]!.t)) {
      throw new SceneBakeError("panel/sections-invalid", "panel.sections 的 t 必须严格递增", {
        t: sorted.map((item) => item.t),
      });
    }
  }
  if (!(sorted[0]!.t <= 0.02) || !(sorted[sorted.length - 1]!.t >= 0.98)) {
    throw new SceneBakeError(
      "panel/sections-invalid",
      "panel.sections 必须覆盖 t=0..1（首站 t≤0.02、末站 t≥0.98），否则布板端边会悬空",
      { first: sorted[0]!.t, last: sorted[sorted.length - 1]!.t },
    );
  }
  for (const section of sorted) {
    if (!(section.r > 0)) {
      throw new SceneBakeError("panel/sections-invalid", `panel 每站 r 必须为正，t=${section.t} 处为 ${section.r}`, {
        section,
      });
    }
  }

  const count = Math.max(3, Math.round(stations));
  const out: PanelSampledSection[] = [];
  for (let i = 0; i < count; i++) {
    const t = i / (count - 1);
    let segment = 1;
    while (segment < sorted.length - 1 && sorted[segment]!.t < t) segment++;
    const previous = sorted[segment - 1]!;
    const current = sorted[segment]!;
    const span = current.t - previous.t;
    const u = span > 1e-9 ? Math.min(1, Math.max(0, (t - previous.t) / span)) : 0;
    const r = previous.r + (current.r - previous.r) * u;
    const arcFrom = previous.arc ?? current.arc ?? ([0, 360] as const);
    const arcTo = current.arc ?? previous.arc ?? ([0, 360] as const);
    out.push({
      t,
      r,
      arc: [arcFrom[0] + (arcTo[0] - arcFrom[0]) * u, arcFrom[1] + (arcTo[1] - arcFrom[1]) * u],
    });
  }
  return out;
}

/** 布板：逐站水平圆弧截面，首末站各留一排边界边（成壳时就是布边）。 */
export function panelGeometry(options: PanelOptions): THREE.BufferGeometry {
  const sides = Math.max(3, Math.min(Math.round(options.sides), 128));
  const stations = Math.max(3, Math.min(Math.max(options.sections.length, 6), 48));
  const sampled = samplePanelSections(options.sections, stations);

  const pleats = options.pleats;
  const hem = options.hem ?? {};
  const flare = Math.max(0, hem.flare ?? 0);
  const flareStart = Math.min(0.95, Math.max(0, hem.start ?? 0.5));
  const flarePower = Math.max(0.2, hem.power ?? 2);
  const waveCycles = Math.max(0, Math.round(hem.waveCycles ?? 0));
  const waveAmplitude = Math.max(0, hem.waveAmplitude ?? 0);

  const centers = sampled.map((section) => pointAt(options.spine, section.t));

  const positions: number[] = [];
  const uvs: number[] = [];
  for (let i = 0; i < sampled.length; i++) {
    const section = sampled[i]!;
    const center = centers[i]!;
    const t = section.t;
    const grow =
      flare > 0 ? Math.pow(Math.max(0, (t - flareStart) / Math.max(1e-6, 1 - flareStart)), flarePower) : 0;
    const radius = section.r * (1 + flare * grow);
    const [startDeg, spanDeg] = section.arc;
    const span = Math.min(360, Math.max(5, spanDeg));

    for (let j = 0; j <= sides; j++) {
      const u = j / sides;
      const angle = (startDeg + span * u) * DEG;
      let r = radius;
      if (pleats && pleats.count > 0) r += pleats.depth * Math.cos(Math.PI * 2 * pleats.count * u);
      if (waveCycles > 0 && waveAmplitude > 0 && grow > 0) {
        r += waveAmplitude * grow * Math.cos(Math.PI * 2 * waveCycles * u);
      }
      positions.push(center.x + Math.sin(angle) * r, center.y, center.z + Math.cos(angle) * r);
      uvs.push(u, t);
    }
  }

  const indices: number[] = [];
  for (let i = 0; i < sampled.length - 1; i++) {
    const upper = i * (sides + 1);
    const lower = (i + 1) * (sides + 1);
    for (let j = 0; j < sides; j++) {
      const a = upper + j;
      const b = upper + j + 1;
      const c = lower + j;
      const d = lower + j + 1;
      indices.push(a, c, b);
      indices.push(b, c, d);
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();

  // 截面是水平圆弧、v 向下：这样铺出来的三角形法线默认指向轴内，按径向投票整体翻面。
  const normal = geometry.getAttribute("normal") as THREE.BufferAttribute;
  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  let vote = 0;
  for (let vertex = 0; vertex < normal.count; vertex++) {
    const station = Math.min(centers.length - 1, Math.floor(vertex / (sides + 1)));
    const center = centers[station]!;
    const dx = position.getX(vertex) - center.x;
    const dz = position.getZ(vertex) - center.z;
    vote += Math.sign(normal.getX(vertex) * dx + normal.getZ(vertex) * dz) || 0;
  }
  if (vote < 0) {
    const flipped: number[] = [];
    for (let i = 0; i < indices.length; i += 3) flipped.push(indices[i]!, indices[i + 2]!, indices[i + 1]!);
    geometry.setIndex(flipped);
    for (let i = 0; i < normal.count; i++) normal.setXYZ(i, -normal.getX(i), -normal.getY(i), -normal.getZ(i));
    normal.needsUpdate = true;
  }
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}
