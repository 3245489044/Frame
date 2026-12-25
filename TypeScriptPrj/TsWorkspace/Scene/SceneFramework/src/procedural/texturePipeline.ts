/**
 * 贴图通道管线与质量指标 —— 引擎无关纯计算。
 *
 * 在现有 `bakeMapPixels`（albedo/normal/ORM）之上补：
 * - 可选高度/深度灰度通道（R=height，G=坡度，B=AO）；
 * - 确定性质量指标（法线能量、高度有效范围、零法线占比、ORM 区间、接缝一致性）。
 *
 * 不创建 Canvas/THREE/DOM；输出字节与指标均可在 Node 单测中复核。
 */

import { clamp01, toSRGB } from "./noise.js";
import {
  bakeMapPixels,
  bakeSurfaceSampleBuffers,
  bakeSurfaceSampleRows,
  bumpMidlevel,
  bumpSlopeScale,
  createSurfaceSampleBuffers,
  finalizeSurfaceNormals,
  type MetricBumpDecl,
  type SurfaceSample,
} from "./surface.js";

/** 通道开关：与配方 `channels` 声明对齐。 */
export interface SurfaceChannelsDecl {
  readonly albedo?: boolean;
  readonly normal?: boolean;
  readonly orm?: boolean;
  readonly depth?: boolean;
}

/** 烘焙产物：在旧三通道基础上可选 depth 灰度图；附带单遍采样已得到的高度范围统计（供质量指标免重采样复用）。 */
export interface BakedTexture extends ReturnType<typeof bakeMapPixels> {
  depth: Uint8ClampedArray | null;
  heightRange: number;
  heightMin: number;
  heightMax: number;
}

/** B2：从已烘产物直接计算的完整质量指标（0 额外采样；BakedTextureMetrics 取代审计侧重采样 + 自算循环）。 */
export interface BakedTextureMetrics extends TextureQualityReport {
  roughSpan: number;
  albedoMean: number;
  albedoRelStdPct: number;
  albedoRangePct: number;
  seamAlbedoDelta: number;
}

/** 贴图质量门禁指标。 */
export interface TextureQualityReport {
  /** 法线偏离 Z 轴的平均能量 0..1。 */
  normalEnergy: number;
  /** 高度有效范围 max-min；0 表示高度场为常数。 */
  heightRange: number;
  /** 近似平法线（nz≈1）像素占比 0..1。 */
  flatNormalRatio: number;
  /** 粗糙度均值。 */
  roughMean: number;
  /** 金属度均值。 */
  metalMean: number;
  /** AO 均值。 */
  aoMean: number;
  /** 平铺接缝左右/上下边界法线差（0..1，越小越无缝）。 */
  seamNormalDelta: number;
  /** 高度缓冲 min/max 供门禁告警。 */
  heightMin: number;
  heightMax: number;
  /**
   * albedo 亮度对比度 p95/p5（线性亮度 0.2126R+0.7152G+0.0722B）。
   * 各向同性干净表面 ≈ 1；越高越花。方向性表面软门禁 ≤ 1.5（grain-field 硬约束 ≤ 1.35）。
   */
  contrast: number;
  /**
   * albedo 亮度梯度结构张量的主特征值比 λ1/λ2（按贴图 u/v 轴，u = 沿纹方向）。
   * 各向同性 ≈ 1；木纹 / 拉丝金属等沿 u 拉长的表面应显著 > 1（软门禁 ≥ 3）。
   */
  anisotropy: number;
  /**
   * albedo 亮度粒度谱平坦度（32² 降采样后径向功率谱的几何均值 / 算术均值，0..1，剔除 DC）。
   * 接近 1 = 多尺度自然纹理；显著偏低 = 单一周期/等大斑点复读（如「等大圆点砾石」）。
   * 石材类软门禁下限见 Saltline `texture-quality-gate` 的 `GRAIN_FLATNESS_SOFT_MIN`。
   */
  grainFlatness: number;
  /** 亮斑连通域数量（64² 降采样、阈值 mean+0.5σ；等大圆点砾石会很多）。 */
  speckCount: number;
  /** 亮斑面积变异系数（标准差/均值；越接近 0 说明斑点越"等大复读"）。 */
  speckSizeCV: number;
}

const DEFAULT_CHANNELS: Required<SurfaceChannelsDecl> = {
  albedo: true,
  normal: true,
  orm: true,
  depth: false,
};

/** 解析通道开关；未声明项默认开启 albedo/normal/orm。 */
export function resolveChannels(channels: SurfaceChannelsDecl | undefined): Required<SurfaceChannelsDecl> {
  return {
    albedo: channels?.albedo ?? true,
    normal: channels?.normal ?? true,
    orm: channels?.orm ?? true,
    depth: channels?.depth ?? false,
  };
}

/** 采样高度缓冲；供深度通道与质量指标复用。 */
function sampleHeightBuffer(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
): { height: Float32Array; rough: Float32Array; metal: Float32Array; ao: Float32Array } {
  const count = size * size;
  const height = new Float32Array(count);
  const rough = new Float32Array(count);
  const metal = new Float32Array(count);
  const ao = new Float32Array(count);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const s = sample((x + 0.5) / size, 1 - (y + 0.5) / size);
      const i = y * size + x;
      height[i] = clamp01(s.height);
      rough[i] = clamp01(s.rough);
      metal[i] = clamp01(s.metal);
      ao[i] = clamp01(s.ao);
    }
  }
  return { height, rough, metal, ao };
}

/**
 * 深度/高度灰度通道：
 * R = height（0.5 中性面）；G = 坡度幅值（可选，供预览识别陡坡）；B = AO。
 * 分辨率与 albedo/normal 一致；不做 sRGB 编码（线性高度场）。
 */
export function bakeDepthPixels(
  size: number,
  height: Float32Array,
  ao: Float32Array,
  slopeScale: number,
): Uint8ClampedArray {
  const count = size * size;
  const depth = new Uint8ClampedArray(count * 4);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const xm = Math.max(0, x - 1);
      const xp = Math.min(size - 1, x + 1);
      const ym = Math.max(0, y - 1);
      const yp = Math.min(size - 1, y + 1);
      const dx = height[y * size + xp] - height[y * size + xm];
      const dy = height[yp * size + x] - height[ym * size + x];
      const slope = Math.min(1, Math.hypot(dx * slopeScale, dy * slopeScale));
      const i = y * size + x;
      depth[i * 4] = height[i] * 255;
      depth[i * 4 + 1] = slope * 255;
      depth[i * 4 + 2] = ao[i] * 255;
      depth[i * 4 + 3] = 255;
    }
  }
  return depth;
}

/** 采样 albedo 线性亮度缓冲（与 sampleHeightBuffer 同一像素中心/方向口径）。 */
function sampleAlbedoLumaBuffer(size: number, sample: (u: number, v: number) => SurfaceSample): Float32Array {
  const lum = new Float32Array(size * size);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const s = sample((x + 0.5) / size, 1 - (y + 0.5) / size);
      lum[y * size + x] = 0.2126 * s.r + 0.7152 * s.g + 0.0722 * s.b;
    }
  }
  return lum;
}

/**
 * 由亮度缓冲算对比度（p95/p5）与方向各向异性（结构张量 λ1/λ2）。
 * 常数 / 单色表面各回落到 1（中性值），不产生 NaN/Infinity。
 */
/**
 * 斑点（亮斑连通域）统计：等大圆点/砾石粒这类"复读斑点"会表现成斑点多 + 面积变异系数低。
 * 64² 下采样后按 mean + 0.5σ 阈值做周期连通域标记，返回 { count, sizeCV }。
 */
function speckleStats(size: number, lum: Float32Array): { count: number; sizeCV: number } {
  const N = 64;
  const grid = new Float64Array(N * N);
  let sum = 0;
  for (let y = 0; y < N; y++) {
    for (let x = 0; x < N; x++) {
      const sx = Math.min(size - 1, Math.floor(((x + 0.5) / N) * size));
      const sy = Math.min(size - 1, Math.floor(((y + 0.5) / N) * size));
      const v = lum[sy * size + sx] ?? 0;
      grid[y * N + x] = v;
      sum += v;
    }
  }
  const mean = sum / (N * N);
  let varSum = 0;
  for (let i = 0; i < N * N; i++) varSum += ((grid[i] as number) - mean) ** 2;
  const std = Math.sqrt(varSum / (N * N));
  if (std < 1e-6) return { count: 0, sizeCV: 0 };
  const threshold = mean + 0.5 * std;
  const visited = new Uint8Array(N * N);
  const areas: number[] = [];
  const stack: number[] = [];
  for (let start = 0; start < N * N; start++) {
    if (visited[start] === 1 || (grid[start] as number) <= threshold) continue;
    let area = 0;
    visited[start] = 1;
    stack.push(start);
    while (stack.length > 0) {
      const cur = stack.pop() as number;
      area++;
      const cx = cur % N;
      const cy = Math.floor(cur / N);
      const neighbors: Array<[number, number]> = [
        [(cx + 1) % N, cy],
        [(cx - 1 + N) % N, cy],
        [cx, (cy + 1) % N],
        [cx, (cy - 1 + N) % N],
      ];
      for (const [nx, ny] of neighbors) {
        const idx = ny * N + nx;
        if (visited[idx] === 1) continue;
        if ((grid[idx] as number) <= threshold) continue;
        visited[idx] = 1;
        stack.push(idx);
      }
    }
    areas.push(area);
  }
  if (areas.length === 0) return { count: 0, sizeCV: 0 };
  const meanArea = areas.reduce((a, b) => a + b, 0) / areas.length;
  const variance = areas.reduce((a, b) => a + (b - meanArea) ** 2, 0) / areas.length;
  const sizeCV = Math.sqrt(variance) / Math.max(1e-6, meanArea);
  return { count: areas.length, sizeCV: Number.isFinite(sizeCV) ? sizeCV : 0 };
}

/**
 * 粒度谱平坦度：32² 下采样 → 去均值 → 二维 DFT（可分离 1D 两次）→ 径向功率谱（1 ≤ r ≤ 12）
 * 的几何/算术均值比。周期性等大斑点会把能量集中到少数频点 → 平坦度低；多尺度噪声 → 高。
 */
function spectralFlatness(size: number, lum: Float32Array): number {
  const N = 32;
  const grid = new Float64Array(N * N);
  let mean = 0;
  for (let y = 0; y < N; y++) {
    for (let x = 0; x < N; x++) {
      const sx = Math.min(size - 1, Math.floor(((x + 0.5) / N) * size));
      const sy = Math.min(size - 1, Math.floor(((y + 0.5) / N) * size));
      const v = lum[sy * size + sx] ?? 0;
      grid[y * N + x] = v;
      mean += v;
    }
  }
  mean /= N * N;
  for (let i = 0; i < N * N; i++) grid[i] -= mean;
  const cosT = new Float64Array(N * N);
  const sinT = new Float64Array(N * N);
  for (let k = 0; k < N; k++) {
    for (let n = 0; n < N; n++) {
      const a = (-2 * Math.PI * k * n) / N;
      cosT[k * N + n] = Math.cos(a);
      sinT[k * N + n] = Math.sin(a);
    }
  }
  const re = new Float64Array(N * N);
  const im = new Float64Array(N * N);
  // 行方向 1D DFT：grid[y][x] → tmp[y][kx]
  const tmpRe = new Float64Array(N * N);
  const tmpIm = new Float64Array(N * N);
  for (let y = 0; y < N; y++) {
    for (let kx = 0; kx < N; kx++) {
      let sr = 0;
      let si = 0;
      const row = y * N;
      const cRow = kx * N;
      for (let x = 0; x < N; x++) {
        const g = grid[row + x] as number;
        sr += g * (cosT[cRow + x] as number);
        si += g * (sinT[cRow + x] as number);
      }
      tmpRe[row + kx] = sr;
      tmpIm[row + kx] = si;
    }
  }
  // 列方向 1D DFT：tmp[y][kx] → re[ky][kx]
  for (let kx = 0; kx < N; kx++) {
    for (let ky = 0; ky < N; ky++) {
      let sr = 0;
      let si = 0;
      const cRow = ky * N;
      for (let y = 0; y < N; y++) {
        const rr = tmpRe[y * N + kx] as number;
        const ri = tmpIm[y * N + kx] as number;
        const c = cosT[cRow + y] as number;
        const s = sinT[cRow + y] as number;
        sr += rr * c - ri * s;
        si += rr * s + ri * c;
      }
      re[ky * N + kx] = sr;
      im[ky * N + kx] = si;
    }
  }
  let logSum = 0;
  let powSum = 0;
  let bins = 0;
  for (let ky = 0; ky < N; ky++) {
    for (let kx = 0; kx < N; kx++) {
      const fx = kx <= N / 2 ? kx : kx - N;
      const fy = ky <= N / 2 ? ky : ky - N;
      const r = Math.hypot(fx, fy);
      if (r < 1 || r > 12) continue;
      const p = (re[ky * N + kx] as number) ** 2 + (im[ky * N + kx] as number) ** 2;
      logSum += Math.log(p + 1e-12);
      powSum += p;
      bins++;
    }
  }
  if (bins === 0 || powSum <= 1e-12) return 1;
  const geo = Math.exp(logSum / bins);
  const ari = powSum / bins;
  const flat = geo / Math.max(1e-12, ari);
  return Number.isFinite(flat) ? Math.min(1, Math.max(0, flat)) : 1;
}

function measureAlbedoStats(
  size: number,
  lum: Float32Array,
): { contrast: number; anisotropy: number; grainFlatness: number; speckCount: number; speckSizeCV: number } {
  const count = size * size;
  if (count === 0) return { contrast: 1, anisotropy: 1, grainFlatness: 1, speckCount: 0, speckSizeCV: 0 };
  const sorted = Array.from(lum).sort((a, b) => a - b);
  const p5 = sorted[Math.floor(count * 0.05)] ?? 0;
  const p95 = sorted[Math.min(count - 1, Math.floor(count * 0.95))] ?? 0;
  const contrast = p95 / Math.max(1e-6, p5);
  if (size < 3) return { contrast: Number.isFinite(contrast) ? Math.max(1, contrast) : 1, anisotropy: 1, grainFlatness: 1, speckCount: 0, speckSizeCV: 0 };
  let guu = 0;
  let gvv = 0;
  let guv = 0;
  let n = 0;
  for (let y = 1; y < size - 1; y++) {
    for (let x = 1; x < size - 1; x++) {
      const du = (lum[y * size + x + 1] - lum[y * size + x - 1]) * size;
      const dv = (lum[(y + 1) * size + x] - lum[(y - 1) * size + x]) * size;
      guu += du * du;
      gvv += dv * dv;
      guv += du * dv;
      n++;
    }
  }
  guu /= n;
  gvv /= n;
  guv /= n;
  const tr = guu + gvv;
  const det = guu * gvv - guv * guv;
  const disc = Math.sqrt(Math.max(0, (tr * tr) / 4 - det));
  const l1 = tr / 2 + disc;
  const l2 = Math.max(1e-12, tr / 2 - disc);
  const anisotropy = tr < 1e-12 ? 1 : l1 / l2;
  const speckle = speckleStats(size, lum);
  return {
    contrast: Number.isFinite(contrast) ? Math.max(1, contrast) : 1,
    anisotropy: Number.isFinite(anisotropy) ? anisotropy : 1,
    grainFlatness: spectralFlatness(size, lum),
    speckCount: speckle.count,
    speckSizeCV: speckle.sizeCV,
  };
}

/** 计算贴图质量指标；输入为烘焙前高度缓冲与法线像素。 */
export function measureTextureQuality(
  size: number,
  height: Float32Array,
  rough: Float32Array,
  metal: Float32Array,
  ao: Float32Array,
  normal: Uint8ClampedArray,
  wrapNormals: boolean,
  albedoLuma?: Float32Array | null,
): TextureQualityReport {
  const count = size * size;
  let normalEnergy = 0;
  let flat = 0;
  let roughSum = 0;
  let metalSum = 0;
  let aoSum = 0;
  let heightMin = 1;
  let heightMax = 0;

  for (let i = 0; i < count; i++) {
    const h = height[i];
    heightMin = Math.min(heightMin, h);
    heightMax = Math.max(heightMax, h);
    roughSum += rough[i];
    metalSum += metal[i];
    aoSum += ao[i];

    const nx = (normal[i * 4] / 255) * 2 - 1;
    const ny = (normal[i * 4 + 1] / 255) * 2 - 1;
    const nz = (normal[i * 4 + 2] / 255) * 2 - 1;
    normalEnergy += Math.hypot(nx, ny);
    if (nz > 0.999) flat += 1;
  }

  // 接缝一致性：左右/上下边界法线分量差均值。平铺材质应接近 0。
  let seamDelta = 0;
  let seamSamples = 0;
  if (size > 1) {
    for (let y = 0; y < size; y++) {
      const left = y * size;
      const right = y * size + size - 1;
      seamDelta += Math.abs(normal[left * 4] - normal[right * 4]);
      seamDelta += Math.abs(normal[left * 4 + 1] - normal[right * 4 + 1]);
      seamSamples += 2;
    }
    for (let x = 0; x < size; x++) {
      const top = x;
      const bottom = (size - 1) * size + x;
      seamDelta += Math.abs(normal[top * 4] - normal[bottom * 4]);
      seamDelta += Math.abs(normal[top * 4 + 1] - normal[bottom * 4 + 1]);
      seamSamples += 2;
    }
  }
  // 非平铺模式下边界 clamp 不要求无缝，接缝指标只在 wrapNormals 时纳入门禁告警。
  const seamNormalDelta = wrapNormals && seamSamples > 0 ? seamDelta / seamSamples / 255 : 0;

  const albedoStats = albedoLuma
    ? measureAlbedoStats(size, albedoLuma)
    : { contrast: 1, anisotropy: 1, grainFlatness: 1, speckCount: 0, speckSizeCV: 0 };

  return {
    normalEnergy: normalEnergy / count,
    heightRange: heightMax - heightMin,
    flatNormalRatio: flat / count,
    roughMean: roughSum / count,
    metalMean: metalSum / count,
    aoMean: aoSum / count,
    seamNormalDelta,
    heightMin,
    heightMax,
    contrast: albedoStats.contrast,
    anisotropy: albedoStats.anisotropy,
    grainFlatness: albedoStats.grainFlatness,
    speckCount: albedoStats.speckCount,
    speckSizeCV: albedoStats.speckSizeCV,
  };
}

/**
 * 统一贴图烘焙入口：按通道开关产出 albedo/normal/ORM/可选 depth。
 *
 * 单遍采样：主循环一次采样同时产出 albedo/normal/ORM 与 depth 需要的 clamp 缓冲
 * （`heightClamped` / `aoClamped`）；`channels.depth=false` 时不再执行第二遍全像素采样。
 * 字节输出与旧实现（`bakeMapPixels` + `sampleHeightBuffer` 二次采样）逐字节一致。
 *
 * 兼容旧 `bakeMapPixels` 调用：默认三通道不变；`channels.depth=true` 时附加灰度深度图。
 */
export function bakeTexture(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
  wrapNormals = false,
  normalStrength = 1,
  channels?: SurfaceChannelsDecl,
  bump?: MetricBumpDecl,
): BakedTexture {
  const active = resolveChannels(channels);
  const buffers = bakeSurfaceSampleBuffers(size, sample, wrapNormals, normalStrength, bump);

  let depth: Uint8ClampedArray | null = null;
  if (active.depth) {
    const slopeScale = bumpSlopeScale(size, normalStrength, bump);
    depth = bakeDepthPixels(size, buffers.heightClamped, buffers.aoClamped, slopeScale);
  }

  // 旧产物字段保持原名；未启用通道时调用方不得消费对应数组。
  const hs = heightStats(buffers.heightClamped);
  return { albedo: buffers.albedo, normal: buffers.normal, orm: buffers.orm, depth, ...hs };
}

/** 协作取消信号最小口径（不引 DOM lib，Worker / Node 均可直接给出）。 */
export interface BakeAbortSignal {
  readonly aborted: boolean;
}

/**
 * 协作分片上下文：由调度器 / 表面资源服务提供。
 * SceneFramework 只读取 `signal.aborted` 并在每片后经 `shouldYield / yieldIfNeeded` 让出主线程。
 */
export interface BakeChunkContext {
  readonly signal?: BakeAbortSignal;
  /** 当前帧预算是否已耗尽（同步 O(1)）。 */
  shouldYield(): boolean;
  /** 让出主线程；未超预算时实现可直接返回。 */
  yieldIfNeeded(): Promise<void> | void;
}

/** 协作分片每片处理的像素上限（约 12ms 帧预算下的保守切片）。 */
const COOPERATIVE_SLICE_PIXELS = 2048;

function bakeAbortedError(): Error {
  const error = new Error("surface-bake-aborted");
  error.name = "AbortError";
  return error;
}

/**
 * `bakeTexture` 的协作分片版本：采样主循环按行切片，每片后检查取消与帧预算
 * （超预算则 `await ctx.yieldIfNeeded()` 让出主线程）。
 *
 * 与同步 `bakeTexture` 共用 `bakeSurfaceSampleRows` / `finalizeSurfaceNormals` / `bakeDepthPixels`，
 * 产物逐字节一致；用于主线程回退路径与需要可中断的调用方（Worker 内直接走同步版）。
 */
export async function bakeTextureCooperative(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
  wrapNormals = false,
  normalStrength = 1,
  channels?: SurfaceChannelsDecl,
  bump?: MetricBumpDecl,
  ctx?: BakeChunkContext,
): Promise<BakedTexture> {
  const active = resolveChannels(channels);
  const buffers = createSurfaceSampleBuffers(size);
  const midlevel = bumpMidlevel(bump);
  const rowsPerSlice = Math.max(1, Math.floor(COOPERATIVE_SLICE_PIXELS / Math.max(1, size)));
  for (let start = 0; start < size; start += rowsPerSlice) {
    if (ctx?.signal?.aborted) throw bakeAbortedError();
    bakeSurfaceSampleRows(size, sample, buffers, start, Math.min(size, start + rowsPerSlice), midlevel);
    if (ctx) {
      if (ctx.shouldYield()) await ctx.yieldIfNeeded();
      if (ctx.signal?.aborted) throw bakeAbortedError();
    }
  }
  if (ctx?.signal?.aborted) throw bakeAbortedError();
  finalizeSurfaceNormals(size, buffers, wrapNormals, normalStrength, bump);

  let depth: Uint8ClampedArray | null = null;
  if (active.depth) {
    const slopeScale = bumpSlopeScale(size, normalStrength, bump);
    depth = bakeDepthPixels(size, buffers.heightClamped, buffers.aoClamped, slopeScale);
  }
  const hs = heightStats(buffers.heightClamped);
  return { albedo: buffers.albedo, normal: buffers.normal, orm: buffers.orm, depth, ...hs };
}

/** B2：单遍高度缓冲 → min/max/range（与旧 sampleHeightBuffer 的 clamp01(s.height) 同口径）。 */
function heightStats(heightClamped: Float32Array): { heightRange: number; heightMin: number; heightMax: number } {
  let lo = 1;
  let hi = 0;
  for (let i = 0; i < heightClamped.length; i++) {
    const h = heightClamped[i];
    if (h < lo) lo = h;
    if (h > hi) hi = h;
  }
  if (heightClamped.length === 0) {
    lo = 0;
    hi = 0;
  }
  return { heightRange: hi - lo, heightMin: lo, heightMax: hi };
}

function quantileOf(sorted: number[], q: number): number {
  if (sorted.length === 0) return 0;
  return sorted[Math.min(sorted.length - 1, Math.max(0, Math.floor((sorted.length - 1) * q)))]!;
}

/** B2：sRGB 编码字节亮度的统一口径（albedo 指标与 textureRepetition 共用）。 */
export function lumaOfSRGB(r: number, g: number, b: number): number {
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

/**
 * B2 统一质量指标：只读 bakeTexture 产物（albedo/normal/orm + 高度范围），不再二次采样。
 * 口径：
 * - 法线能量 / 平法线 / 接缝法线差：与 measureTextureQuality 逐位同式；
 * - 粗糙 / AO / 金属：ORM 字节 /255（与 3A 审计 roughSpan 同源，roughMean 由重采样浮点改为字节量化）；
 * - 固有色：sRGB 编码字节亮度（与 repetition 统一），同时给 relStd / P95−P5 / contrast 等；
 * - 接缝同时给 normalSeamDelta 与 albedoSeamDelta。
 */
export function measureBakedTexture(
  baked: Pick<BakedTexture, "albedo" | "normal" | "orm" | "heightRange" | "heightMin" | "heightMax">,
  size: number,
  wrapNormals = true,
): BakedTextureMetrics {
  const count = size * size;
  const lumas = new Float32Array(count);
  const roughs: number[] = [];
  const aos: number[] = [];
  let normalEnergy = 0;
  let flat = 0;
  let roughSum = 0;
  let metalSum = 0;
  let aoSum = 0;
  let lumaSum = 0;
  for (let i = 0; i < count; i++) {
    const orm = i * 4;
    const ao = baked.orm[orm]! / 255;
    const rough = baked.orm[orm + 1]! / 255;
    const metal = baked.orm[orm + 2]! / 255;
    roughSum += rough;
    metalSum += metal;
    aoSum += ao;
    roughs.push(rough);
    aos.push(ao);
    const al = i * 4;
    const lum = lumaOfSRGB(baked.albedo[al]!, baked.albedo[al + 1]!, baked.albedo[al + 2]!) / 255;
    lumas[i] = lum;
    lumaSum += lum;
    const nx = (baked.normal[i * 4]! / 255) * 2 - 1;
    const ny = (baked.normal[i * 4 + 1]! / 255) * 2 - 1;
    const nz = (baked.normal[i * 4 + 2]! / 255) * 2 - 1;
    normalEnergy += Math.hypot(nx, ny);
    if (nz > 0.999) flat += 1;
  }
  const lumaSorted = Array.from(lumas).sort((a, b) => a - b);
  roughs.sort((a, b) => a - b);
  aos.sort((a, b) => a - b);
  const lumaMean = lumaSum / count;
  let lumaVar = 0;
  for (let i = 0; i < count; i++) lumaVar += (lumas[i] - lumaMean) ** 2;
  const lumaStd = Math.sqrt(lumaVar / count);

  const seamOf = (px: Uint8ClampedArray): number => {
    if (size <= 1) return 0;
    let delta = 0;
    let samples = 0;
    for (let y = 0; y < size; y++) {
      const left = y * size;
      const right = y * size + size - 1;
      delta += Math.abs(px[left * 4]! - px[right * 4]!);
      delta += Math.abs(px[left * 4 + 1]! - px[right * 4 + 1]!);
      samples += 2;
    }
    for (let x = 0; x < size; x++) {
      const top = x;
      const bottom = (size - 1) * size + x;
      delta += Math.abs(px[top * 4]! - px[bottom * 4]!);
      delta += Math.abs(px[top * 4 + 1]! - px[bottom * 4 + 1]!);
      samples += 2;
    }
    return samples > 0 ? delta / samples / 255 : 0;
  };
  const seamNormalDelta = wrapNormals ? seamOf(baked.normal) : 0;
  let albedoSeam = 0;
  let albedoSeamSamples = 0;
  if (size > 1) {
    for (let y = 0; y < size; y++) {
      const l0 = lumas[y * size]!;
      const l1 = lumas[y * size + size - 1]!;
      albedoSeam += Math.abs(l0 - l1);
      albedoSeamSamples += 1;
    }
    for (let x = 0; x < size; x++) {
      const l0 = lumas[x]!;
      const l1 = lumas[(size - 1) * size + x]!;
      albedoSeam += Math.abs(l0 - l1);
      albedoSeamSamples += 1;
    }
  }
  const seamAlbedoDelta = albedoSeamSamples > 0 ? albedoSeam / albedoSeamSamples : 0;
  const albedoStats = measureAlbedoStats(size, lumas);
  return {
    normalEnergy: normalEnergy / count,
    heightRange: baked.heightRange,
    flatNormalRatio: flat / count,
    roughMean: roughSum / count,
    metalMean: metalSum / count,
    aoMean: aoSum / count,
    seamNormalDelta,
    heightMin: baked.heightMin,
    heightMax: baked.heightMax,
    contrast: albedoStats.contrast,
    anisotropy: albedoStats.anisotropy,
    grainFlatness: albedoStats.grainFlatness,
    speckCount: albedoStats.speckCount,
    speckSizeCV: albedoStats.speckSizeCV,
    roughSpan: quantileOf(roughs, 0.95) - quantileOf(roughs, 0.05),
    albedoMean: lumaMean * 255,
    albedoRelStdPct: lumaMean > 0 ? (lumaStd / lumaMean) * 100 : 0,
    albedoRangePct: lumaMean > 0 ? ((quantileOf(lumaSorted, 0.95) - quantileOf(lumaSorted, 0.05)) / lumaMean) * 100 : 0,
    seamAlbedoDelta,
  };
}

/** 便捷：从烘焙产物与采样缓冲算质量报告。 */
export function textureQuality(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
  normal: Uint8ClampedArray,
  wrapNormals: boolean,
): TextureQualityReport {
  const { height, rough, metal, ao } = sampleHeightBuffer(size, sample);
  const albedoLuma = sampleAlbedoLumaBuffer(size, sample);
  return measureTextureQuality(size, height, rough, metal, ao, normal, wrapNormals, albedoLuma);
}

// 保留 toSRGB 引用：后续 albedo 通道开关扩展时复用，避免未使用导入。
void toSRGB;

/* ───────────────────────── 贴图重复度度量（P0-2） ───────────────────────── */

/**
 * 贴图重复度读数（P0-2）：不进现有硬门禁，先随 `texture-quality-gate` 软记账并冻结基线。
 * 三个量都只看 albedo 亮度（sRGB 字节线性加权），范围 0..1：
 * - `halfShiftCorrelation`：与小半个 tile 平移后的归一化相关系数。平铺贴图在「半格」位置
 *   复读同一结构时显著 > 0（如 2×2 重复的花纹、成对复制的砾石/砖缝）；
 * - `blockSelfSimilarity`：把 tile 切 2×2 四象限，四块两两归一化相关系数绝对值的均值；
 *   越高说明一张图内部已经在复读自己，铺到世界坐标上周期感越强；
 * - `albedoSeamDelta`：左右 / 上下边界亮度差的均值（0..1），检查可平铺性是否被随机破坏。
 *
 * 口径与 `TextureQualityReport` 一致：纯 CPU、确定性、不依赖 THREE/DOM。
 */
export interface TextureRepetitionReport {
  readonly halfShiftCorrelation: number;
  readonly blockSelfSimilarity: number;
  readonly albedoSeamDelta: number;
}

function lumaBufferFromAlbedo(size: number, albedo: Uint8ClampedArray): Float32Array {
  const luma = new Float32Array(size * size);
  for (let i = 0; i < size * size; i++) {
    // 与 `sampleAlbedoLumaBuffer` 同一线性亮度权重（字节已含 sRGB 编码，只做相对比较）。
    luma[i] = (0.2126 * albedo[i * 4] + 0.7152 * albedo[i * 4 + 1] + 0.0722 * albedo[i * 4 + 2]) / 255;
  }
  return luma;
}

function pearson(a: Float32Array, b: Float32Array, count: number): number {
  let meanA = 0;
  let meanB = 0;
  for (let i = 0; i < count; i++) {
    meanA += a[i] as number;
    meanB += b[i] as number;
  }
  meanA /= count;
  meanB /= count;
  let cov = 0;
  let varA = 0;
  let varB = 0;
  for (let i = 0; i < count; i++) {
    const da = (a[i] as number) - meanA;
    const db = (b[i] as number) - meanB;
    cov += da * db;
    varA += da * da;
    varB += db * db;
  }
  const denom = Math.sqrt(varA * varB);
  return denom > 1e-12 ? cov / denom : 0;
}

/** 由已烘焙 albedo 字节算重复度读数。size 为贴图边长像素。 */
export function textureRepetition(albedo: Uint8ClampedArray, size: number): TextureRepetitionReport {
  if (!Number.isInteger(size) || size < 4) {
    return { halfShiftCorrelation: 0, blockSelfSimilarity: 0, albedoSeamDelta: 0 };
  }
  const count = size * size;
  const luma = lumaBufferFromAlbedo(size, albedo);

  // ① 半格平移相关：shift = floor(size/2)（奇数尺寸取整，仍同行数采样）。
  const half = Math.floor(size / 2);
  const shifted = new Float32Array(count);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      shifted[y * size + x] = luma[((y + half) % size) * size + ((x + half) % size)] as number;
    }
  }
  const halfShiftCorrelation = Math.abs(pearson(luma, shifted, count));

  // ② 2×2 象限两两相关（每块 size/2 × size/2；奇数尺寸丢最后一行/列）。
  const q = Math.floor(size / 2);
  const quads: Float32Array[] = [new Float32Array(q * q), new Float32Array(q * q), new Float32Array(q * q), new Float32Array(q * q)];
  for (let y = 0; y < q; y++) {
    for (let x = 0; x < q; x++) {
      quads[0]![y * q + x] = luma[y * size + x] as number;
      quads[1]![y * q + x] = luma[y * size + x + q] as number;
      quads[2]![y * q + x] = luma[(y + q) * size + x] as number;
      quads[3]![y * q + x] = luma[(y + q) * size + x + q] as number;
    }
  }
  let simSum = 0;
  let simCount = 0;
  for (let i = 0; i < 4; i++) {
    for (let j = i + 1; j < 4; j++) {
      simSum += Math.abs(pearson(quads[i]!, quads[j]!, q * q));
      simCount += 1;
    }
  }
  const blockSelfSimilarity = simCount > 0 ? simSum / simCount : 0;

  // ③ albedo 边界接缝亮度差（左右、上下），与 normal seamNormalDelta 同构。
  let seam = 0;
  let samples = 0;
  for (let y = 0; y < size; y++) {
    seam += Math.abs((luma[y * size] as number) - (luma[y * size + size - 1] as number));
    samples += 1;
  }
  for (let x = 0; x < size; x++) {
    seam += Math.abs((luma[x] as number) - (luma[(size - 1) * size + x] as number));
    samples += 1;
  }
  const albedoSeamDelta = samples > 0 ? seam / samples : 0;

  return {
    halfShiftCorrelation: Math.min(1, Math.max(0, halfShiftCorrelation)),
    blockSelfSimilarity: Math.min(1, Math.max(0, blockSelfSimilarity)),
    albedoSeamDelta: Math.min(1, Math.max(0, albedoSeamDelta)),
  };
}
