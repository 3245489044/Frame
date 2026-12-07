/**
 * CPU z-buffer 光栅器：确定性、零依赖、单件毫秒级。
 *
 * 刻意不做的事：无抗锯齿、无抖动、无阴影、无半透明。低分辨率下的可读性靠
 * 「等比取景 + 平面着色 + 深度断差描边」，而不是采样技巧——后者会破坏像素级可比性。
 *
 * 着色：ambient 0.30 + 0.70 × |N·L|，N 取三角面法线（平面着色），L 固定于世界空间。
 */

import { type ViewFrame, type ViewName, frameView, project } from "./camera.js";
import type { TriSoup } from "./soup.js";

const LIGHT: readonly [number, number, number] = (() => {
  const x = 0.35;
  const y = 0.8;
  const z = 0.45;
  const length = Math.hypot(x, y, z);
  return [x / length, y / length, z / length];
})();

const AMBIENT = 0.3;
const OUTLINE_DEPTH_RATIO = 0.12;

export interface ViewStats {
  readonly view: ViewName;
  readonly coverage: number;
  /** 归一化包围盒 [x, y, width, height]。 */
  readonly bbox: readonly [number, number, number, number];
  readonly meanDepth: number;
  readonly hash: string;
}

export interface RenderOptions {
  readonly size: number;
  readonly views: readonly ViewName[];
  readonly gutter: number;
}

export interface RenderResult {
  readonly rgba: Uint8Array;
  readonly width: number;
  readonly height: number;
  readonly views: readonly ViewStats[];
  readonly size: number;
  readonly gutter: number;
}

interface ViewBuffer {
  readonly rgba: Uint8Array;
  readonly depth: Float32Array;
  readonly covered: Uint8Array;
}

function renderOne(soup: TriSoup, frame: ViewFrame, size: number): ViewBuffer {
  const rgba = new Uint8Array(size * size * 4);
  const depth = new Float32Array(size * size).fill(Number.NEGATIVE_INFINITY);
  const covered = new Uint8Array(size * size);

  const positions = soup.positions;
  const normals = soup.normals;
  const tints = soup.tints;

  for (let triangle = 0; triangle < soup.triangleCount; triangle++) {
    const base = triangle * 9;
    const p0 = project(frame, positions[base], positions[base + 1], positions[base + 2]);
    const p1 = project(frame, positions[base + 3], positions[base + 4], positions[base + 5]);
    const p2 = project(frame, positions[base + 6], positions[base + 7], positions[base + 8]);

    // 归一化坐标 → 像素坐标（y 轴翻转：视图 v 向上，像素 y 向下）。
    const x0 = p0.u * size;
    const y0 = (1 - p0.v) * size;
    const x1 = p1.u * size;
    const y1 = (1 - p1.v) * size;
    const x2 = p2.u * size;
    const y2 = (1 - p2.v) * size;

    const area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
    if (Math.abs(area) < 1e-9) continue;

    const minX = Math.max(0, Math.floor(Math.min(x0, x1, x2)));
    const maxX = Math.min(size - 1, Math.ceil(Math.max(x0, x1, x2)));
    const minY = Math.max(0, Math.floor(Math.min(y0, y1, y2)));
    const maxY = Math.min(size - 1, Math.ceil(Math.max(y0, y1, y2)));

    const normalX = (normals[base] + normals[base + 3] + normals[base + 6]) / 3;
    const normalY = (normals[base + 1] + normals[base + 4] + normals[base + 7]) / 3;
    const normalZ = (normals[base + 2] + normals[base + 5] + normals[base + 8]) / 3;
    const normalLength = Math.hypot(normalX, normalY, normalZ) || 1;
    const nx = normalX / normalLength;
    const ny = normalY / normalLength;
    const nz = normalZ / normalLength;
    const lambert = Math.min(1, Math.abs(nx * LIGHT[0] + ny * LIGHT[1] + nz * LIGHT[2]));
    const shade = AMBIENT + (1 - AMBIENT) * lambert;

    const tr = Math.min(1, Math.max(0, tints[triangle * 3]));
    const tg = Math.min(1, Math.max(0, tints[triangle * 3 + 1]));
    const tb = Math.min(1, Math.max(0, tints[triangle * 3 + 2]));

    // 转 sRGB 输出（与贴图 albedo 同一口径，视觉亮度一致）。
    const r = Math.round(toSrgbByte(tr * shade));
    const g = Math.round(toSrgbByte(tg * shade));
    const b = Math.round(toSrgbByte(tb * shade));

    for (let py = minY; py <= maxY; py++) {
      for (let px = minX; px <= maxX; px++) {
        const cx = px + 0.5;
        const cy = py + 0.5;
        // 统一用像素中心做重心坐标，避免用 px 与 cy 混算导致半像素偏移。
        const w0 = ((y1 - y2) * (cx - x2) + (x2 - x1) * (cy - y2)) / area;
        const w1 = ((y2 - y0) * (cx - x2) + (x0 - x2) * (cy - y2)) / area;
        const w2 = 1 - w0 - w1;
        if (w0 < 0 || w1 < 0 || w2 < 0) continue;

        const z = w0 * p0.depth + w1 * p1.depth + w2 * p2.depth;
        const at = py * size + px;
        if (z <= depth[at]) continue;

        depth[at] = z;
        covered[at] = 1;
        const offset = at * 4;
        rgba[offset] = r;
        rgba[offset + 1] = g;
        rgba[offset + 2] = b;
        rgba[offset + 3] = 255;
      }
    }
  }

  outline(depth, covered, rgba, size);
  return { rgba, depth, covered };
}

function toSrgbByte(linear: number): number {
  const value = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.pow(linear, 1 / 2.4) - 0.055;
  const clamped = value < 0 ? 0 : value > 1 ? 1 : value;
  return clamped * 255;
}

/** 深度断差描边：低分辨率下比任何抗锯齿都更能保住轮廓。 */
function outline(depth: Float32Array, covered: Uint8Array, rgba: Uint8Array, size: number): void {
  let minDepth = Number.POSITIVE_INFINITY;
  let maxDepth = Number.NEGATIVE_INFINITY;
  for (let index = 0; index < depth.length; index++) {
    if (!covered[index]) continue;
    if (depth[index] < minDepth) minDepth = depth[index];
    if (depth[index] > maxDepth) maxDepth = depth[index];
  }
  const range = maxDepth - minDepth;
  if (!(range > 0)) return;
  const threshold = range * OUTLINE_DEPTH_RATIO;

  for (let y = 1; y < size - 1; y++) {
    for (let x = 1; x < size - 1; x++) {
      const at = y * size + x;
      if (!covered[at]) continue;
      const value = depth[at];
      let edge = false;
      for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]] as const) {
        const neighbor = (y + dy) * size + (x + dx);
        if (!covered[neighbor] || Math.abs(depth[neighbor] - value) > threshold) {
          edge = true;
          break;
        }
      }
      if (!edge) continue;
      const offset = at * 4;
      rgba[offset] = 24;
      rgba[offset + 1] = 26;
      rgba[offset + 2] = 30;
    }
  }
}

export function renderViews(soup: TriSoup, options: RenderOptions): RenderResult {
  const { size, views, gutter } = options;
  const width = views.length * size + Math.max(0, views.length - 1) * gutter;
  const height = size;
  const rgba = new Uint8Array(width * height * 4);
  const stats: ViewStats[] = [];

  views.forEach((view, viewIndex) => {
    const frame = frameView(soup, view);
    const buffer = renderOne(soup, frame, size);

    // 拼接
    const offsetX = viewIndex * (size + gutter);
    for (let y = 0; y < size; y++) {
      const srcStart = y * size * 4;
      const dstStart = (y * width + offsetX) * 4;
      rgba.set(buffer.rgba.subarray(srcStart, srcStart + size * 4), dstStart);
    }

    stats.push(computeStats(view, buffer, size));
  });

  return { rgba, width, height, views: stats, size, gutter };
}

function computeStats(view: ViewName, buffer: ViewBuffer, size: number): ViewStats {
  const total = size * size;
  let coveredCount = 0;
  let minX = size;
  let minY = size;
  let maxX = -1;
  let maxY = -1;
  let depthSum = 0;

  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const at = y * size + x;
      if (!buffer.covered[at]) continue;
      coveredCount++;
      depthSum += buffer.depth[at];
      if (x < minX) minX = x;
      if (x > maxX) maxX = x;
      if (y < minY) minY = y;
      if (y > maxY) maxY = y;
    }
  }

  const bbox: [number, number, number, number] =
    coveredCount === 0
      ? [0, 0, 0, 0]
      : [minX / size, minY / size, (maxX - minX + 1) / size, (maxY - minY + 1) / size];

  return {
    view,
    coverage: coveredCount / total,
    bbox,
    meanDepth: coveredCount === 0 ? 0 : depthSum / coveredCount,
    hash: averageHash(buffer.covered, size),
  };
}

/** 16×16 平均哈希（64 bit）：对覆盖率与轮廓变化敏感，对像素噪声不敏感。 */
function averageHash(covered: Uint8Array, size: number): string {
  const grid = 16;
  const cell = size / grid;
  const values = new Float64Array(grid * grid);

  for (let gy = 0; gy < grid; gy++) {
    for (let gx = 0; gx < grid; gx++) {
      let sum = 0;
      const startX = Math.floor(gx * cell);
      const endX = Math.min(size, Math.floor((gx + 1) * cell));
      const startY = Math.floor(gy * cell);
      const endY = Math.min(size, Math.floor((gy + 1) * cell));
      for (let y = startY; y < endY; y++) {
        for (let x = startX; x < endX; x++) sum += covered[y * size + x];
      }
      const area = Math.max(1, (endX - startX) * (endY - startY));
      values[gy * grid + gx] = sum / area;
    }
  }

  let mean = 0;
  for (const value of values) mean += value;
  mean /= values.length;

  let bits = 0n;
  for (let index = 0; index < values.length; index++) {
    if (values[index] > mean) bits |= 1n << BigInt(index);
  }
  return bits.toString(16).padStart(16, "0");
}

/** 从拼合图切片出单视图掩码（供 diff 用）。 */
export function sliceMask(
  rgba: Uint8Array,
  width: number,
  size: number,
  gutter: number,
  viewIndex: number,
): Uint8Array {
  const mask = new Uint8Array(size * size);
  const offsetX = viewIndex * (size + gutter);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const alpha = rgba[(y * width + offsetX + x) * 4 + 3];
      mask[y * size + x] = alpha > 127 ? 255 : 0;
    }
  }
  return mask;
}
