/**
 * 剪影栅格：把产品文件（GLB）用**预览同一台正交相机**投影成覆盖率图。
 *
 * 为什么门禁不能读 `preview.png`：那张图是「白模 + 折痕线 + AO」的光栅结果，
 * 覆盖率全靠亮度阈值，光照与抗锯齿一变，边界就漂。这里直接吃三角汤，
 * 实心处恒为 1，边界是几何边界本身——门禁的判据因此与出图风格无关，
 * 也与 `tools/Project-Silhouette.mjs` 走同一条相机路径（两处口径一致才谈得上可比）。
 *
 * 光栅用的是逐三角扫描线填充（像素中心判内），不是「顶点投射 + 画点」：
 * 大三角（底座顶盖、甲片正面）用点采会漏成筛子，行跨度会被吃掉。
 */

import type { ParsedGlb } from "../glb/parse.js";
import { buildTriangleSoup } from "../preview/soup.js";
import { frameView, project, type ViewName } from "../preview/camera.js";
import type { Coverage } from "./silhouette.js";

export interface ProjectionOptions {
  readonly width?: number;
  readonly height?: number;
  readonly view?: ViewName;
  /** 绕竖直轴把模型转多少度再投影（参考图是 3/4 侧身时必须给，默认 0）。 */
  readonly yawDeg?: number;
}

export interface ProjectedCoverage {
  readonly coverage: Coverage;
  /** 相机取景半宽（世界单位），进报告用。 */
  readonly scale: number;
  readonly center: readonly [number, number, number];
  /** 光栅过的三角数与被跳过的退化三角数。 */
  readonly drawn: number;
  readonly skipped: number;
}

/**
 * 投影 + 光栅。
 *
 * 视图坐标 `v` 向上，图像 `y` 向下，所以 `sy = (1 - v) * H`。
 * 这一步搞反会把底座当成头顶、整条轮廓上下颠倒（历史 bug，见工具头注释）。
 */
export function projectCoverage(parsed: ParsedGlb, options: ProjectionOptions = {}): ProjectedCoverage {
  const width = Math.max(16, Math.round(options.width ?? 724));
  const height = Math.max(16, Math.round(options.height ?? 720));
  const soup = buildTriangleSoup(parsed);
  const yawDeg = options.yawDeg ?? 0;
  if (yawDeg !== 0) {
    const angle = (yawDeg * Math.PI) / 180;
    const cos = Math.cos(angle);
    const sin = Math.sin(angle);
    const p = soup.positions;
    for (let index = 0; index < p.length; index += 3) {
      const x = p[index]!;
      const z = p[index + 2]!;
      p[index] = x * cos + z * sin;
      p[index + 2] = -x * sin + z * cos;
    }
  }
  const frame = frameView(soup, options.view ?? "front");

  const cover = new Uint8Array(width * height);
  const positions = soup.positions;
  let drawn = 0;
  let skipped = 0;

  const screen = new Float64Array(6);
  for (let triangle = 0; triangle < soup.triangleCount; triangle++) {
    const at = triangle * 9;
    for (let corner = 0; corner < 3; corner++) {
      const p = project(
        frame,
        positions[at + corner * 3]!,
        positions[at + corner * 3 + 1]!,
        positions[at + corner * 3 + 2]!,
      );
      screen[corner * 2] = p.u * width;
      screen[corner * 2 + 1] = (1 - p.v) * height;
    }
    const [x0, y0, x1, y1, x2, y2] = screen as unknown as [
      number,
      number,
      number,
      number,
      number,
      number,
    ];
    const area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
    if (!Number.isFinite(area) || Math.abs(area) < 1e-9) {
      skipped++;
      continue;
    }
    drawn++;

    const minX = Math.max(0, Math.floor(Math.min(x0, x1, x2)));
    const maxX = Math.min(width - 1, Math.ceil(Math.max(x0, x1, x2)));
    const minY = Math.max(0, Math.floor(Math.min(y0, y1, y2)));
    const maxY = Math.min(height - 1, Math.ceil(Math.max(y0, y1, y2)));
    if (maxX < minX || maxY < minY) continue;

    for (let py = minY; py <= maxY; py++) {
      const cy = py + 0.5;
      for (let px = minX; px <= maxX; px++) {
        const cx = px + 0.5;
        // 三个重心坐标权重与三角形有向面积同号 = 在三角形内（含边界），对两种绕序都成立
        const w0 = (x1 - x0) * (cy - y0) - (y1 - y0) * (cx - x0);
        const w1 = (x2 - x1) * (cy - y1) - (y2 - y1) * (cx - x1);
        const w2 = (x0 - x2) * (cy - y2) - (y0 - y2) * (cx - x2);
        if (w0 * area >= 0 && w1 * area >= 0 && w2 * area >= 0) cover[py * width + px] = 1;
      }
    }
  }

  const data = new Float64Array(width * height);
  for (let index = 0; index < cover.length; index++) data[index] = cover[index] === 1 ? 1 : 0;

  return {
    coverage: { width, height, data },
    scale: frame.scale,
    center: [frame.center[0], frame.center[1], frame.center[2]],
    drawn,
    skipped,
  };
}
