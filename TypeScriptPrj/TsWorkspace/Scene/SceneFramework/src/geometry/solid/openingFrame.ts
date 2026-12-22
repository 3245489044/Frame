/**
 * 实体内核 · 洞口框 `openingFrame`：窗 / 门洞内的**内退构件**（框 · 玻璃 · 棂条），替代"贴片假窗"。
 *
 * 局部坐标：洞口矩形在 XY 平面居中（x 宽 ∈ [-w/2, w/2]、y 高 ∈ [-h/2, h/2]），
 * 外墙皮 z = 0，向墙内沿 −Z 内退（框深 frameDepthMeters）。
 * 返回三个独立水密实体：
 * - `frame`：矩形环棱柱（框料，45° 斜接转角，与墙洞内壁贴合）；
 * - `glazing`：玻璃薄盒（前表面距外墙皮内退 `glazingInsetMeters`）；
 * - `muntins`：棂条盒（在玻璃前侧、紧贴玻璃面；竖棂通高，横棂按竖棂分段，互不穿插、不共面重叠）。
 */

import { boxSolid } from "./box.js";
import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, Vec3 } from "./types.js";

export interface OpeningSize {
  /** 洞口宽（米，沿 X）。 */
  readonly width: number;
  /** 洞口高（米，沿 Y）。 */
  readonly height: number;
}

export interface SashGrid {
  /** 竖向分格数（≥ 1）：竖棂 = cols − 1。 */
  readonly cols: number;
  /** 横向分格数（≥ 1）：横棂 = rows − 1。 */
  readonly rows: number;
}

export interface OpeningFrameOptions extends SolidBuildOptions {
  /** 框料宽（米，洞口四周环宽）。 */
  readonly frameWidthMeters: number;
  /** 框料深（米，向墙内 −Z 挤出）。 */
  readonly frameDepthMeters: number;
  /** 玻璃厚度（米），默认 0.02。 */
  readonly glazingDepthMeters?: number;
  /** 玻璃前表面距外墙皮的内退量（米），默认 frameDepthMeters / 2；须满足 inset + 玻璃厚 ≤ 框深。 */
  readonly glazingInsetMeters?: number;
  /** 棂格分格；缺省表示无棂条（整块玻璃）。 */
  readonly sash?: SashGrid;
  /** 棂条宽（米），默认 0.04。 */
  readonly barWidthMeters?: number;
  /** 棂条厚（米，沿 Z，从外墙皮向内），默认 min(0.04, glazingInsetMeters)；须 ≤ glazingInset。 */
  readonly barDepthMeters?: number;
  /** 是否生成玻璃薄盒（默认 true）；门扇等实心洞口板件可置 false。 */
  readonly glazing?: boolean;
}

export interface OpeningFrameMesh {
  readonly frame: SolidMesh;
  readonly glazing: SolidMesh | null;
  readonly muntins: readonly SolidMesh[];
}

const EPS = 1e-9;

/** 生成洞口内退构件（框 / 玻璃 / 棂条）。 */
export function openingFrame(size: OpeningSize, options: OpeningFrameOptions): OpeningFrameMesh {
  const w = size.width;
  const h = size.height;
  const fw = options.frameWidthMeters;
  const depth = options.frameDepthMeters;
  const gd = options.glazingDepthMeters ?? 0.02;
  const inset = options.glazingInsetMeters ?? depth / 2;
  for (const [label, value] of [
    ["width", w],
    ["height", h],
    ["frameWidthMeters", fw],
    ["frameDepthMeters", depth],
    ["glazingDepthMeters", gd],
  ] as const) {
    if (!(typeof value === "number") || !Number.isFinite(value) || value <= 0) {
      throw new Error(`openingFrame: ${label} 必须为正有限数，当前 ${String(value)}`);
    }
  }
  if (fw * 2 >= Math.min(w, h)) {
    throw new Error(`openingFrame: frameWidthMeters ${fw} 过大，须小于洞口短边的一半（${Math.min(w, h) / 2}）`);
  }
  if (!(inset >= 0) || inset + gd > depth + EPS) {
    throw new Error(`openingFrame: 玻璃内退 ${inset} + 玻璃厚 ${gd} 超出框深 ${depth}`);
  }
  const innerW = w - fw * 2;
  const innerH = h - fw * 2;
  const hw = w / 2;
  const hh = h / 2;
  const ix = innerW / 2;
  const iy = innerH / 2;

  // ── 框：矩形环棱柱（XY 环，z ∈ [−depth, 0]），前后环带 4 块斜接梯形 + 内外侧壁 8 块四边形 ──
  const b = new SolidMeshBuilder();
  const v = (x: number, y: number, z: number): number => b.vertex(x, y, z);
  const ringAt = (z: number): { outer: [number, number][]; inner: [number, number][] } => ({
    outer: [
      [-hw, hh],
      [hw, hh],
      [hw, -hh],
      [-hw, -hh],
    ],
    inner: [
      [-ix, iy],
      [ix, iy],
      [ix, -iy],
      [-ix, -iy],
    ],
  });
  const front = ringAt(0);
  const back = ringAt(-depth);
  const o0 = front.outer.map(([x, y]) => v(x, y, 0));
  const i0 = front.inner.map(([x, y]) => v(x, y, 0));
  const o1 = back.outer.map(([x, y]) => v(x, y, -depth));
  const i1 = back.inner.map(([x, y]) => v(x, y, -depth));
  // 前后环带（法线 ±Z）：第 k 边与第 k 角点组成梯形 [outer_k, outer_{k+1}, inner_{k+1}, inner_k]
  for (let k = 0; k < 4; k++) {
    const n = (k + 1) % 4;
    b.polygon([o0[k] as number, o0[n] as number, i0[n] as number, i0[k] as number], [0, 0, 1]);
    b.polygon([o1[k] as number, o1[n] as number, i1[n] as number, i1[k] as number], [0, 0, -1]);
  }
  // 外侧壁（沿外环向外）与内侧壁（指向洞口内）
  const ringNormals: Vec3[] = [
    [0, 1, 0], // top edge (y = +hh)
    [1, 0, 0], // right (x = +hw)
    [0, -1, 0], // bottom
    [-1, 0, 0], // left
  ];
  for (let k = 0; k < 4; k++) {
    const n = (k + 1) % 4;
    const outN = ringNormals[k] as Vec3;
    b.polygon([o0[k] as number, o1[k] as number, o1[n] as number, o0[n] as number], outN);
    b.polygon([i0[k] as number, i1[k] as number, i1[n] as number, i0[n] as number], [-outN[0], -outN[1], -outN[2]]);
  }
  const frame = b.build(options);

  // ── 玻璃：薄盒（前表面 z = −inset，厚 gd）；glazing=false 时不出玻璃 ──
  const glazing =
    (options.glazing ?? true) && innerW > EPS && innerH > EPS
      ? boxSolid([-ix, -iy, -inset - gd], [ix, iy, -inset], options)
      : null;

  // ── 棂条：玻璃前侧（z ∈ [−barDepth, 0]），竖棂通高，横棂按竖棂分段 ──
  const muntins: SolidMesh[] = [];
  const cols = Math.max(1, Math.floor(options.sash?.cols ?? 1));
  const rows = Math.max(1, Math.floor(options.sash?.rows ?? 1));
  if (options.sash && (cols > 1 || rows > 1)) {
    const bw = options.barWidthMeters ?? 0.04;
    const bd = options.barDepthMeters ?? Math.min(0.04, inset);
    if (!(bw > 0) || !(bd > 0)) throw new Error("openingFrame: 棂条 barWidthMeters / barDepthMeters 必须为正数");
    if (bd > inset + EPS) throw new Error(`openingFrame: 棂条厚 ${bd} 不得大于玻璃内退 ${inset}（否则穿插玻璃）`);
    if (cols > 1 && bw * cols >= innerW) throw new Error("openingFrame: 棂条总宽超出洞口净宽");
    if (rows > 1 && bw * rows >= innerH) throw new Error("openingFrame: 棂条总高超出洞口净高");
    // 竖棂位置（X）：均匀分格
    const vx: number[] = [];
    for (let i = 1; i < cols; i++) vx.push(-ix + (innerW * i) / cols);
    for (const x of vx) {
      muntins.push(boxSolid([x - bw / 2, -iy, -bd], [x + bw / 2, iy, 0], options));
    }
    // 横棂位置（Y）：在竖棂之间分段（不穿过竖棂）
    for (let j = 1; j < rows; j++) {
      const y = -iy + (innerH * j) / rows;
      const segments: [number, number][] = [];
      let cursor = -ix;
      for (const x of vx) {
        segments.push([cursor, x - bw / 2]);
        cursor = x + bw / 2;
      }
      segments.push([cursor, ix]);
      for (const [x0, x1] of segments) {
        if (x1 - x0 <= EPS) continue;
        muntins.push(boxSolid([x0, y - bw / 2, -bd], [x1, y + bw / 2, 0], options));
      }
    }
  }
  return { frame, glazing, muntins };
}