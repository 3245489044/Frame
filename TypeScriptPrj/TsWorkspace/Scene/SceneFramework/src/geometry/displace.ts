/**
 * 高度场置换 —— 引擎无关纯计算层。
 *
 * 把一张标量高度场（0..1，按 u/v 采样）转成顶点沿法线的位移向量；
 * 适配器拿到位移向量后落到 BufferGeometry 并重算法线。纯计算层只做「采样 + 衰减 + 钳制」，
 * 不创建 THREE 对象、不读写属性，保证可在 Node 单测里直接断言。
 *
 * 与 ripple 的分工：ripple 是周期正弦褶子（表达式驱动）；本算子承接压痕、格栅、肋纹、
 * 瓦楞这类「由高度图决定起伏」的几何化细节，细节进几何而不是只靠 normalMap。
 */

/** 高度图采样器：给定归一化 (u, v)，返回 0..1 的高度。 */
export type HeightSampler = (u: number, v: number) => number;

export interface DisplaceOptions {
  /** 位移幅度（米）：峰谷总位移为 2×amplitude。 */
  readonly amplitude: number;
  /** 高度场偏移（0..1 的基线，低于它的谷被压到 0）。 */
  readonly offset?: number;
  /** 边界衰减宽度（0..1 的 UV 距离比例）：边缘一圈位移平滑收到 0，避免切口翘边。 */
  readonly edgeFade?: number;
  /** 采样密度：沿 U/V 每单位长度的步数（纯计算层只记录，密度由适配器网格本身决定）。 */
  readonly density?: number;
  /** 位移硬上限（米）：绝对值超过该值的位移被钳到上限，防止高度图尖刺把网格拉穿。 */
  readonly maxDisplacement?: number;
}

export interface DisplaceResult {
  /** 每个顶点沿法线的标量位移（米，带符号）；与输入顶点一一对应。 */
  readonly displacements: Float32Array;
  /** 采样的顶点数。 */
  readonly vertexCount: number;
}

const EPS = 1e-9;

function clamp(value: number, lo: number, hi: number): number {
  return value < lo ? lo : value > hi ? hi : value;
}

/** 单边线性衰减：距离边缘小于 fade 时按比例收至 0。 */
function edgeFactor(u: number, v: number, fade: number): number {
  if (fade <= EPS) return 1;
  const du = Math.min(u, 1 - u);
  const dv = Math.min(v, 1 - v);
  const d = Math.min(du, dv);
  return clamp(d / fade, 0, 1);
}

/**
 * 计算逐顶点位移。
 *
 * @param positions 顶点坐标（每顶点 3 分量）；用于在缺 UV 时退化为按位置归一化采样。
 * @param normals   法线（每顶点 3 分量）；位移方向已在适配器层应用，这里只出标量。
 * @param uvs       UV（每顶点 2 分量）；缺省时用位置包围盒投影到 [0,1] 兜底。
 * @param sampler   高度图采样器。
 * @param options   幅度/偏移/边界衰减/上限。
 */
export function computeDisplacement(
  positions: ArrayLike<number>,
  normals: ArrayLike<number> | null,
  uvs: ArrayLike<number> | null,
  sampler: HeightSampler,
  options: DisplaceOptions,
): DisplaceResult {
  const vertexCount = positions.length / 3;
  const amplitude = options.amplitude;
  const offset = clamp(options.offset ?? 0, 0, 1);
  const fade = clamp(options.edgeFade ?? 0, 0, 0.5);
  const maxDisp = options.maxDisplacement;

  // 缺 UV 时按包围盒归一化，作为确定性兜底（不引入随机）。
  let minX = Number.POSITIVE_INFINITY;
  let minY = Number.POSITIVE_INFINITY;
  let minZ = Number.POSITIVE_INFINITY;
  let maxX = Number.NEGATIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;
  let maxZ = Number.NEGATIVE_INFINITY;
  if (!uvs) {
    for (let i = 0; i < vertexCount; i++) {
      const x = positions[i * 3];
      const y = positions[i * 3 + 1];
      const z = positions[i * 3 + 2];
      minX = Math.min(minX, x); maxY = Math.min(minY, y); minZ = Math.min(minZ, z);
      maxX = Math.max(maxX, x); maxY = Math.max(maxY, y); maxZ = Math.max(maxZ, z);
    }
  }
  const spanX = Math.max(maxX - minX, EPS);
  const spanY = Math.max(maxY - minY, EPS);

  const displacements = new Float32Array(vertexCount);
  for (let i = 0; i < vertexCount; i++) {
    let u: number;
    let v: number;
    if (uvs && uvs.length >= vertexCount * 2) {
      u = uvs[i * 2];
      v = uvs[i * 2 + 1];
    } else {
      u = (positions[i * 3] - minX) / spanX;
      v = (positions[i * 3 + 1] - minY) / spanY;
    }
    const h = clamp(sampler(clamp(u, 0, 1), clamp(v, 0, 1)), 0, 1);
    const relief = clamp(h - offset, 0, 1) / Math.max(1 - offset, EPS);
    const edge = edgeFactor(clamp(u, 0, 1), clamp(v, 0, 1), fade);
    let disp = (relief - 0.5) * 2 * amplitude * edge;
    if (maxDisp !== undefined) disp = clamp(disp, -maxDisp, maxDisp);
    displacements[i] = disp;
  }
  void normals;
  return { displacements, vertexCount };
}
