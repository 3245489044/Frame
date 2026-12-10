/**
 * CPU z-buffer 光栅器：确定性、零依赖、单件毫秒级。
 *
 * 刻意不做的事：无抗锯齿、无抖动、无阴影、无半透明。低分辨率下的可读性靠
 * 「等比取景 + 深度断差描边」，而不是采样技巧——后者会破坏像素级可比性。
 *
 * 着色：ambient 0.30 + 0.70 × |N·L|，N 按重心坐标逐像素插值（Gouraud），L 固定于世界空间。
 * 曾经是「逐三角一个颜色」（平面着色），代价是光滑曲面被切成明暗竖纹——那是渲染伪影，
 * 不是几何缺陷，但看图时无法分辨，会把人骗去改本来正确的曲面。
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
const OUTLINE_DEPTH_RATIO = 0.22;

/** AO 采样半径（像素）：太小只抓得到单个转折，太大把整体压暗。 */
const AO_RADIUS: readonly number[] = [3, 6, 10];
/** AO 判定间隙（米）：只有当邻域深度比本像素近这么多时，才算被遮挡。 */
const AO_GAP = 0.02;
/** AO 强度上限：凹处最暗到 0.55，保证灰模仍能读出形体。 */
const AO_STRENGTH = 0.45;

/** 折痕边判定（度）：相邻两面法线夹角超过该值才画线，平滑曲面不画。 */
const CREASE_DEG = 22;

export interface ViewStats {
  readonly view: ViewName;
  readonly coverage: number;
  /** 归一化包围盒 [x, y, width, height]。 */
  readonly bbox: readonly [number, number, number, number];
  readonly meanDepth: number;
  readonly hash: string;
}

export type ShadingMode = "solid" | "wire" | "both";

export interface RenderOptions {
  readonly size: number;
  readonly views: readonly ViewName[];
  readonly gutter: number;
  /** 着色呈现：solid（纯色块）/ wire（只画折痕与轮廓线）/ both（色块 + 线）。 */
  readonly shading?: ShadingMode;
  /** 屏幕空间环境光遮蔽：凹处（甲片搭接、布料褶皱、肢体相接）变暗。 */
  readonly ao?: boolean;
  /**
   * 程序化表面求值（默认开启）：按材质声明的预设逐像素算 albedo。
   * 关掉即退回纯基色快照——用于「几何本身长什么样」的对照，不用于交付目检。
   */
  readonly textures?: boolean;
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

function renderOne(soup: TriSoup, frame: ViewFrame, size: number, options: RenderOptions): ViewBuffer {
  const rgba = new Uint8Array(size * size * 4);
  const depth = new Float32Array(size * size).fill(Number.NEGATIVE_INFINITY);
  const covered = new Uint8Array(size * size);

  const positions = soup.positions;
  const normals = soup.normals;
  const tints = soup.tints;
  const uvs = soup.uvs;
  const surfaceOfTriangle = soup.surfaceOfTriangle;
  const surfaces = soup.surfaces;
  // 程序化贴图求值开关：关掉就是纯基色快照（对齐历史预览，也便于对照）。
  const sampleSurfaces = options.textures !== false && surfaces.length > 0;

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

    // 顶点法线：逐像素按重心坐标插值后再归一化（Gouraud）。
    // 早先这里是「三个顶点法线取平均、整块三角一个颜色」，等价于平面着色——曲面会被
    // 切成一条条硬边（裙褶、靴筒、大腿上那种明暗竖纹），看图的人会把它当成几何缺陷。
    // 光栅器本来就逐像素算 w0/w1/w2，插值法线的代价只是一次 sqrt。
    const n0x = normals[base];
    const n0y = normals[base + 1];
    const n0z = normals[base + 2];
    const n1x = normals[base + 3];
    const n1y = normals[base + 4];
    const n1z = normals[base + 5];
    const n2x = normals[base + 6];
    const n2y = normals[base + 7];
    const n2z = normals[base + 8];

    const tr = Math.min(1, Math.max(0, tints[triangle * 3]));
    const tg = Math.min(1, Math.max(0, tints[triangle * 3 + 1]));
    const tb = Math.min(1, Math.max(0, tints[triangle * 3 + 2]));

    // 表面预设：按材质声明逐像素求值（与引擎内嵌贴图同一份图案定义）。
    const surfaceIndex = sampleSurfaces ? surfaceOfTriangle[triangle] : -1;
    const surface = surfaceIndex >= 0 ? surfaces[surfaceIndex] : null;
    const uvBase = triangle * 6;
    const u0 = uvs[uvBase];
    const v0 = uvs[uvBase + 1];
    const u1 = uvs[uvBase + 2];
    const v1 = uvs[uvBase + 3];
    const u2 = uvs[uvBase + 4];
    const v2 = uvs[uvBase + 5];
    const hasUv = surface !== null && (u0 !== 0 || v0 !== 0 || u1 !== 0 || v1 !== 0 || u2 !== 0 || v2 !== 0);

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

        const ix = w0 * n0x + w1 * n1x + w2 * n2x;
        const iy = w0 * n0y + w1 * n1y + w2 * n2y;
        const iz = w0 * n0z + w1 * n1z + w2 * n2z;
        const length = Math.hypot(ix, iy, iz) || 1;
        const lambert = Math.min(1, Math.abs((ix * LIGHT[0] + iy * LIGHT[1] + iz * LIGHT[2]) / length));
        const shade = AMBIENT + (1 - AMBIENT) * lambert;

        depth[at] = z;
        covered[at] = 1;
        const offset = at * 4;
        // 程序化表面：UV 环绕平铺，逐像素求值。表面预设自带颜色，所以不再乘基色
        // （与 glTF 一致：有贴图的材质把 baseColorFactor 写成白色，避免颜色被平方）。
        let cr = tr;
        let cg = tg;
        let cb = tb;
        if (hasUv && surface) {
          const uu = w0 * u0 + w1 * u1 + w2 * u2;
          const vv = w0 * v0 + w1 * v1 + w2 * v2;
          const sample = surface(uu - Math.floor(uu), vv - Math.floor(vv));
          cr = sample.r;
          cg = sample.g;
          cb = sample.b;
        }
        // 转 sRGB 输出（与贴图 albedo 同一口径，视觉亮度一致）。
        rgba[offset] = Math.round(toSrgbByte(cr * shade));
        rgba[offset + 1] = Math.round(toSrgbByte(cg * shade));
        rgba[offset + 2] = Math.round(toSrgbByte(cb * shade));
        rgba[offset + 3] = 255;
      }
    }
  }

  outline(depth, covered, rgba, size);
  if (options.ao !== false) applyAO(depth, covered, rgba, size);
  if (options.shading === "wire") {
    // 只画线时，先把色块压成接近白模的浅灰，让线成为唯一形状信息。
    for (let index = 0; index < covered.length; index++) {
      if (!covered[index]) continue;
      const offset = index * 4;
      const value = Math.round((rgba[offset] * 3 + 236) / 4);
      rgba[offset] = value;
      rgba[offset + 1] = value;
      rgba[offset + 2] = value;
    }
    drawCreaseEdges(soup, frame, size, depth, covered, rgba, 236);
  } else if (options.shading === "both") {
    drawCreaseEdges(soup, frame, size, depth, covered, rgba, 236);
  }
  return { rgba, depth, covered };
}

/**
 * 屏幕空间 AO：只看深度缓冲，不看几何。
 *
 * 判据是「邻域里有比本像素更靠近相机的表面」——这正是凹处的定义：甲片搭接的缝、
 * 布褶的谷、胳膊与躯干的夹角，都会有别的表面比当前表面更接近观察者。凸出的地方
 * 邻域全部更远，不会被压暗，所以形体的高光不受影响。
 */
function applyAO(depth: Float32Array, covered: Uint8Array, rgba: Uint8Array, size: number): void {
  const occluded = new Uint8Array(size * size);
  const samples = 8;
  const directions: readonly (readonly [number, number])[] = [
    [1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1], [0, -1], [1, -1],
  ];
  const radiusCount = AO_RADIUS.length;

  for (let y = 1; y < size - 1; y++) {
    for (let x = 1; x < size - 1; x++) {
      const at = y * size + x;
      if (!covered[at]) continue;
      const value = depth[at];
      let hits = 0;
      let total = 0;
      for (const radius of AO_RADIUS) {
        for (const [dx, dy] of directions) {
          const sx = Math.round(x + dx * radius);
          const sy = Math.round(y + dy * radius);
          if (sx < 0 || sy < 0 || sx >= size || sy >= size) continue;
          const neighbor = sy * size + sx;
          total++;
          if (!covered[neighbor]) continue;
          // 邻居更靠前（深度更大）且超出间隙阈值 → 本像素被它挡住一部分光。
          if (depth[neighbor] - value > AO_GAP) hits++;
        }
      }
      if (total === 0 || hits === 0) continue;
      occluded[at] = Math.min(255, Math.round((hits / total) * 255));
    }
  }

  for (let index = 0; index < covered.length; index++) {
    if (!covered[index] || occluded[index] === 0) continue;
    const ratio = occluded[index] / 255;
    const factor = 1 - AO_STRENGTH * Math.min(1, ratio * 3);
    const offset = index * 4;
    rgba[offset] = Math.round(rgba[offset] * factor);
    rgba[offset + 1] = Math.round(rgba[offset + 1] * factor);
    rgba[offset + 2] = Math.round(rgba[offset + 2] * factor);
  }
}

const creaseCache = new WeakMap<TriSoup, Float32Array>();

/**
 * 折痕边：相邻两面法线夹角超过 CREASE_DEG 的边。
 *
 * 这是「线框」在本光栅器里的可读做法：66k 三角的全量线框在 376 px 上是白噪声，
 * 而真实参考件里的线恰恰都落在折痕与硬边处（甲片边缘、手指分节、衣褶转折）。
 * 边按世界坐标缓存，与视角无关，两个视图共用。
 */
function creaseSegments(soup: TriSoup): Float32Array {
  const cached = creaseCache.get(soup);
  if (cached) return cached;

  const vertexKey = (index: number): string =>
    `${(soup.positions[index * 3]).toFixed(3)},${(soup.positions[index * 3 + 1]).toFixed(3)},${(soup.positions[index * 3 + 2]).toFixed(3)}`;

  interface Face {
    readonly face: readonly [number, number, number];
  }
  const edges = new Map<string, { a: number; b: number; first?: Face; done: boolean }>();
  const segments: number[] = [];
  const cosThreshold = Math.cos((CREASE_DEG * Math.PI) / 180);

  for (let triangle = 0; triangle < soup.triangleCount; triangle++) {
    const baseVertex = triangle * 3;
    const p0 = baseVertex;
    const p1 = baseVertex + 1;
    const p2 = baseVertex + 2;
    const ax = soup.positions[p1 * 3] - soup.positions[p0 * 3];
    const ay = soup.positions[p1 * 3 + 1] - soup.positions[p0 * 3 + 1];
    const az = soup.positions[p1 * 3 + 2] - soup.positions[p0 * 3 + 2];
    const bx = soup.positions[p2 * 3] - soup.positions[p0 * 3];
    const by = soup.positions[p2 * 3 + 1] - soup.positions[p0 * 3 + 1];
    const bz = soup.positions[p2 * 3 + 2] - soup.positions[p0 * 3 + 2];
    let nx = ay * bz - az * by;
    let ny = az * bx - ax * bz;
    let nz = ax * by - ay * bx;
    const length = Math.hypot(nx, ny, nz) || 1;
    const face: readonly [number, number, number] = [nx / length, ny / length, nz / length];

    for (const [va, vb] of [[p0, p1], [p1, p2], [p2, p0]] as const) {
      const ka = vertexKey(va);
      const kb = vertexKey(vb);
      const key = ka < kb ? `${ka}|${kb}` : `${kb}|${ka}`;
      const entry = edges.get(key);
      if (!entry) {
        edges.set(key, { a: va, b: vb, first: { face }, done: false });
        continue;
      }
      if (entry.done || !entry.first) continue; // 第三面及以后（非流形）不参与
      entry.done = true;
      const other = entry.first.face;
      const dot = face[0] * other[0] + face[1] * other[1] + face[2] * other[2];
      if (dot > cosThreshold) continue;
      const pointsA = soup.positions.subarray(entry.a * 3, entry.a * 3 + 3);
      const pointsB = soup.positions.subarray(entry.b * 3, entry.b * 3 + 3);
      segments.push(pointsA[0], pointsA[1], pointsA[2], pointsB[0], pointsB[1], pointsB[2]);
    }
  }

  const result = new Float32Array(segments);
  creaseCache.set(soup, result);
  return result;
}

/** 把折痕边画成 1 px 线，用深度缓冲做遮挡（只画可见的那一面）。 */
function drawCreaseEdges(
  soup: TriSoup,
  frame: ViewFrame,
  size: number,
  depth: Float32Array,
  covered: Uint8Array,
  rgba: Uint8Array,
  tone: number,
): void {
  const segments = creaseSegments(soup);
  let minDepth = Number.POSITIVE_INFINITY;
  let maxDepth = Number.NEGATIVE_INFINITY;
  for (let index = 0; index < depth.length; index++) {
    if (!covered[index]) continue;
    if (depth[index] < minDepth) minDepth = depth[index];
    if (depth[index] > maxDepth) maxDepth = depth[index];
  }
  const tolerance = Math.max(1e-4, (maxDepth - minDepth) * 0.02);

  const blend = (at: number, alpha: number): void => {
    // 向线条色混合：参考件里的线是浅色细线（白线覆盖灰模），所以往亮端插值。
    const offset = at * 4;
    rgba[offset] = Math.round(rgba[offset] * (1 - alpha) + tone * alpha);
    rgba[offset + 1] = Math.round(rgba[offset + 1] * (1 - alpha) + tone * alpha);
    rgba[offset + 2] = Math.round(rgba[offset + 2] * (1 - alpha) + tone * alpha);
  };

  for (let index = 0; index < segments.length; index += 6) {
    const a = project(frame, segments[index], segments[index + 1], segments[index + 2]);
    const b = project(frame, segments[index + 3], segments[index + 4], segments[index + 5]);
    let x0 = a.u * size;
    let y0 = (1 - a.v) * size;
    const x1 = b.u * size;
    const y1 = (1 - b.v) * size;
    const steps = Math.ceil(Math.max(Math.abs(x1 - x0), Math.abs(y1 - y0)));
    if (steps <= 0) continue;
    const dz = (b.depth - a.depth) / steps;
    let z = a.depth;
    const dx = (x1 - x0) / steps;
    const dy = (y1 - y0) / steps;
    for (let step = 0; step <= steps; step++) {
      const px = Math.round(x0);
      const py = Math.round(y0);
      if (px > 0 && py > 0 && px < size - 1 && py < size - 1) {
        const at = py * size + px;
        // 线必须在深度缓冲的表面附近才是可见的；被更近的表面挡住就跳过。
        if (covered[at] && z >= depth[at] - tolerance) blend(at, 0.50);
      }
      x0 += dx;
      y0 += dy;
      z += dz;
    }
  }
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
      rgba[offset] = 62;
      rgba[offset + 1] = 64;
      rgba[offset + 2] = 68;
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
    const buffer = renderOne(soup, frame, size, options);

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
export function averageHash(covered: Uint8Array, size: number): string {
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

