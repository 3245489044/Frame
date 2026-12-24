/**
 * 网格简化执行端（拓扑重写）—— 引擎无关纯计算。
 *
 * `geometry/simplify.ts` 只出「哪些边可塌、按什么代价排」的描述，没有执行端，于是 LOD 档位
 * 永远停在 `descriptor-only`。本模块把描述变成真几何：反复塌掉最便宜的合法边，直到三角数
 * 到目标为止，输出可直接写进 GLB 的 position/normal/uv/index。
 *
 * 三条纪律：
 * 1. **代价用二次误差（QEM）**：每顶点维护一个由相邻面片平面×面积累出来的 4×4 二次型，
 *    一条边的代价 = 两顶点二次型之和在候选塌点处的取值（取端点/中点里最小的那个）。
 *    纯按边长贪心会把圆柱塌成纺锤、把靴筒塌成尖刺；二次型先吃掉平坦区域，轮廓才守得住。
 * 2. **合法性优先于折减率**：塌边会翻面、会捅出非流形、会把 UV 接缝焊死——一律拒绝并计数，
 *    宁可停在目标之上，也不产一份带洞的低模。
 * 3. **拓扑用焊接视图，属性用原始视图**：位置焊接只用来建立邻接（否则扫掠管壁那条 UV 接缝
 *    会把整条管子判成「边界」而一塌不动）；输出的顶点仍按 UV 接缝拆开，贴图不会错位。
 *
 * 边界（v1 明确不做）：
 * - 不求解二次型的最优点（3×3 求逆在退化面上不稳），候选只在端点/中点里挑；
 * - 不做属性插值平均（UV 取存活端），接缝顶点列为受保护，不参与塌边；
 * - 不产 GLB、不碰 THREE、不读全局，同输入同输出。
 */

import { CROSS_ZERO_EPS, NORMALIZE_EPS } from "../math/num.js";
import { triArea3d } from "../math/vec3.js";
import { QUALITY_GATE } from "./quality.js";
import { edgeHigh, edgeKeyNumeric as edgeKey, edgeLow } from "./topology.js";

/** 待简化的原始网格（属性按顶点对齐）。 */
export interface SimplifyMeshSource {
  readonly positions: ArrayLike<number>;
  readonly indices: ArrayLike<number>;
  /** 可选 UV（每顶点 2 个）；有 UV 时接缝顶点受保护。 */
  readonly uvs?: ArrayLike<number> | null;
  /** 可选顶点色（每顶点 3 个，线性 albedo/AO）；塌边时按存活端继承，不做重心插值。 */
  readonly colors?: ArrayLike<number> | null;
  /**
   * 可选额外 vec2 顶点通道（每通道长度 = 顶点数 × 2，如纹向轴 `aGrain`）。
   * 通道语义常为离散码（轴码 / 符号），塌边时由存活端原样继承（不做混合），避免把轴码平均成非法值。
   */
  readonly vec2s?: Readonly<Record<string, ArrayLike<number>>> | null;
  /**
   * 可选额外 vec4 顶点通道（每通道长度 = 顶点数 × 4，如几何遮罩 `aGMask`）。
   * 与 vec2s 同规则：塌边时由存活端原样继承（不做混合），焊接节点取首顶点值。
   */
  readonly vec4s?: Readonly<Record<string, ArrayLike<number>>> | null;
  /**
   * 可选逐三角分组（材质槽 id，长度 = 源三角数，缺省全 0）。
   * 用于多材质槽网格的简化：输出 `triangleGroups` 按三角原样继承，供写端按槽重建 primitive。
   */
  readonly triangleGroups?: ArrayLike<number> | null;
}

/** 执行参数（全部可选，缺省取门禁口径）。 */
export interface SimplifyMeshOptions {
  /** 目标三角数（非负整数）。 */
  readonly targetTriangles: number;
  /** 位置焊接容差（米）：小于它的两个顶点视为同一个拓扑点（UV 不同则各自保留）。 */
  readonly weldEpsilon?: number;
  /** UV 焊接容差；同一位置但 UV 差超过它的顶点判为接缝，受保护不塌。 */
  readonly uvSeamEpsilon?: number;
  /** 塌边后任一存活三角与原法线的余弦下限，默认 0.2（≈78°）。 */
  readonly minNormalDot?: number;
  /** 退化三角面积阈值，默认 QUALITY_GATE.degenerateArea。 */
  readonly degenerateArea?: number;
  /** 塌点位置：true=边中点（默认），false=吸到 b 端。 */
  readonly midpoint?: boolean;
  /** 塌点相对边中点的位移上限（按边长倍数），默认 0.75；薄壳件靠它防止互穿。 */
  readonly maxDisplacementRatio?: number;
  /** 折痕角（度）：相邻面夹角小于它的才共用法线，默认 40（保折角，避免全域平滑）。 */
  readonly creaseDegrees?: number;
  /** 锁定折角超过 creaseDegrees 的特征边（默认 true）：保外形骨架，只压平坦区。 */
  readonly lockFeatureEdges?: boolean;
  /**
   * 保留材质边界（默认 true）：源带 `triangleGroups` 时，两个相邻三角分组不同的边
   * 是材质接缝，禁止塌掉——否则槽边界会随几何合并漂移（对应 3ds Max ProOptimizer 的 preserve material boundaries）。
   */
  readonly preserveMaterialBoundaries?: boolean;
  /**
   * 保留开放边界（默认 true = 历史行为：边界顶点不参与塌边）。
   * 置 false 允许边界顶点塌边（开放壳件可继续降面，但轮廓边会收）。
   */
  readonly preserveBoundary?: boolean;
  /** 塌边次数上限（防御性），默认 4 × 源三角数。 */
  readonly maxCollapses?: number;
}

/** 执行结果：可直接写 GLB 的新网格 + 对账量。 */
export interface SimplifyMeshResult {
  readonly positions: Float32Array;
  readonly normals: Float32Array;
  readonly uvs: Float32Array | null;
  /** 可选顶点色（每顶点 3 个）；源网格未给 colors 时为 null。 */
  readonly colors: Float32Array | null;
  /** 可选 vec2 顶点通道（按源通道名对应，每顶点 2 个）；源网格未给 vec2s 时为 null。 */
  readonly vec2s: Record<string, Float32Array> | null;
  /** 可选 vec4 顶点通道（按源通道名对应，每顶点 4 个）；源网格未给 vec4s 时为 null。 */
  readonly vec4s: Record<string, Float32Array> | null;
  /** 可选逐三角分组（按输出三角对齐）；源网格未给 triangleGroups 时为 null。 */
  readonly triangleGroups: Uint8Array | null;
  readonly indices: Uint32Array;
  readonly vertexCount: number;
  readonly triangleCount: number;
  readonly inputTriangleCount: number;
  /** 成功塌掉的边数。 */
  readonly collapsedEdges: number;
  /** 被合法性检查拒掉的塌边尝试数。 */
  readonly rejectedCollapses: number;
  /** 退化三角数（焊接重合 + 面积过小），不是「额外删一步」。 */
  readonly droppedTriangles: number;
  /** 是否达到目标三角数（false = 候选耗尽/全被拒，如实上报）。 */
  readonly reachedTarget: boolean;
}

interface ResolvedExecute {
  readonly targetTriangles: number;
  readonly weldEpsilon: number;
  readonly uvSeamEpsilon: number;
  readonly minNormalDot: number;
  readonly degenerateArea: number;
  readonly midpoint: boolean;
  readonly creaseDegrees: number;
  readonly creaseCos: number;
  readonly lockFeatureEdges: boolean;
  readonly preserveMaterialBoundaries: boolean;
  readonly preserveBoundary: boolean;
  readonly maxDisplacementRatio: number;
  readonly maxCollapses: number;
}

function resolveOptions(options: SimplifyMeshOptions): ResolvedExecute {
  const target = options.targetTriangles;
  if (!Number.isFinite(target) || target < 0) {
    throw new Error(`简化目标三角数必须是非负有限数: ${String(target)}`);
  }
  const weldEpsilon = options.weldEpsilon ?? QUALITY_GATE.weldEpsilon;
  const uvSeamEpsilon = options.uvSeamEpsilon ?? QUALITY_GATE.uvSeamEpsilon;
  const minNormalDot = options.minNormalDot ?? 0.35;
  const degenerateArea = options.degenerateArea ?? QUALITY_GATE.degenerateArea;
  const midpoint = options.midpoint ?? true;
  const creaseDegrees = options.creaseDegrees ?? 40;
  const maxDisplacementRatio = options.maxDisplacementRatio ?? 0.75;
  const lockFeatureEdges = options.lockFeatureEdges ?? true;
  const preserveMaterialBoundaries = options.preserveMaterialBoundaries ?? true;
  const preserveBoundary = options.preserveBoundary ?? true;
  const creaseCos = Math.cos((creaseDegrees * Math.PI) / 180);

  for (const [label, value] of [
    ["weldEpsilon", weldEpsilon],
    ["uvSeamEpsilon", uvSeamEpsilon],
    ["degenerateArea", degenerateArea],
  ] as const) {
    if (!Number.isFinite(value) || value < 0) {
      throw new Error(`简化参数 ${label} 必须是非负有限数: ${String(value)}`);
    }
  }
  if (!Number.isFinite(creaseDegrees) || creaseDegrees <= 0 || creaseDegrees >= 180) {
    throw new Error(`简化参数 creaseDegrees 必须落在 0..180: ${String(creaseDegrees)}`);
  }
  if (!Number.isFinite(minNormalDot) || minNormalDot < -1 || minNormalDot > 1) {
    throw new Error(`简化参数 minNormalDot 必须落在 -1..1: ${String(minNormalDot)}`);
  }

  return {
    targetTriangles: Math.round(target),
    weldEpsilon,
    uvSeamEpsilon,
    minNormalDot,
    degenerateArea,
    midpoint,
    creaseDegrees,
    creaseCos,
    lockFeatureEdges,
    preserveMaterialBoundaries,
    preserveBoundary,
    maxDisplacementRatio,
    maxCollapses: options.maxCollapses ?? 0,
  };
}

function vertexCountOf(positions: ArrayLike<number>): number {
  if (positions.length % 3 !== 0) {
    throw new Error(`positions 长度必须是 3 的倍数: ${positions.length}`);
  }
  return positions.length / 3;
}

/** 三角单位法线；退化返回 false（out 清零）。 */
function triangleNormal(
  positions: ArrayLike<number>,
  a: number,
  b: number,
  c: number,
  out: Float64Array,
): boolean {
  const ax = positions[a * 3] as number;
  const ay = positions[a * 3 + 1] as number;
  const az = positions[a * 3 + 2] as number;
  const ux = (positions[b * 3] as number) - ax;
  const uy = (positions[b * 3 + 1] as number) - ay;
  const uz = (positions[b * 3 + 2] as number) - az;
  const vx = (positions[c * 3] as number) - ax;
  const vy = (positions[c * 3 + 1] as number) - ay;
  const vz = (positions[c * 3 + 2] as number) - az;
  const nx = uy * vz - uz * vy;
  const ny = uz * vx - ux * vz;
  const nz = ux * vy - uy * vx;
  const len = Math.hypot(nx, ny, nz);
  if (len <= CROSS_ZERO_EPS) {
    out[0] = 0;
    out[1] = 0;
    out[2] = 0;
    return false;
  }
  out[0] = nx / len;
  out[1] = ny / len;
  out[2] = nz / len;
  return true;
}

/** 二次型分量数：对称 4×4 只需 10 个（xx,xy,xz,xd,yy,yz,yd,zz,zd,dd）。 */
const QUAD_STRIDE = 10;

/** 把一张面片的平面（单位法线 + 距离）× 面积累进顶点二次型。 */
function quadricAddFace(
  quadrics: Float64Array,
  node: number,
  nx: number,
  ny: number,
  nz: number,
  planeDistance: number,
  weight: number,
): void {
  const base = node * QUAD_STRIDE;
  quadrics[base] += weight * nx * nx;
  quadrics[base + 1] += weight * nx * ny;
  quadrics[base + 2] += weight * nx * nz;
  quadrics[base + 3] += weight * nx * planeDistance;
  quadrics[base + 4] += weight * ny * ny;
  quadrics[base + 5] += weight * ny * nz;
  quadrics[base + 6] += weight * ny * planeDistance;
  quadrics[base + 7] += weight * nz * nz;
  quadrics[base + 8] += weight * nz * planeDistance;
  quadrics[base + 9] += weight * planeDistance * planeDistance;
}

/** 单顶点二次型在点 v 处的取值 vᵀQv。 */
function quadricErrorAt(quadrics: Float64Array, node: number, x: number, y: number, z: number): number {
  const base = node * QUAD_STRIDE;
  return (
    (quadrics[base] as number) * x * x +
    2 * (quadrics[base + 1] as number) * x * y +
    2 * (quadrics[base + 2] as number) * x * z +
    2 * (quadrics[base + 3] as number) * x +
    (quadrics[base + 4] as number) * y * y +
    2 * (quadrics[base + 5] as number) * y * z +
    2 * (quadrics[base + 6] as number) * y +
    (quadrics[base + 7] as number) * z * z +
    2 * (quadrics[base + 8] as number) * z +
    (quadrics[base + 9] as number)
  );
}

/** 最小堆：按代价升序，同代价按入堆顺序（确定性）。 */
class MinHeap {
  private readonly keys: number[] = [];
  private readonly values: number[] = [];

  get size(): number {
    return this.keys.length;
  }

  push(key: number, value: number): void {
    this.keys.push(key);
    this.values.push(value);
    let at = this.keys.length - 1;
    while (at > 0) {
      const parent = (at - 1) >> 1;
      if ((this.keys[parent] as number) <= (this.keys[at] as number)) break;
      this.swap(at, parent);
      at = parent;
    }
  }

  pop(): { key: number; value: number } | null {
    if (this.keys.length === 0) return null;
    const key = this.keys[0] as number;
    const value = this.values[0] as number;
    const lastKey = this.keys.pop() as number;
    const lastValue = this.values.pop() as number;
    if (this.keys.length > 0) {
      this.keys[0] = lastKey;
      this.values[0] = lastValue;
      let at = 0;
      for (;;) {
        const left = at * 2 + 1;
        const right = left + 1;
        let best = at;
        if (left < this.keys.length && (this.keys[left] as number) < (this.keys[best] as number)) best = left;
        if (right < this.keys.length && (this.keys[right] as number) < (this.keys[best] as number)) best = right;
        if (best === at) break;
        this.swap(at, best);
        at = best;
      }
    }
    return { key, value };
  }

  private swap(x: number, y: number): void {
    const k = this.keys[x] as number;
    this.keys[x] = this.keys[y] as number;
    this.keys[y] = k;
    const v = this.values[x] as number;
    this.values[x] = this.values[y] as number;
    this.values[y] = v;
  }
}

/**
 * 执行塌边折减。
 *
 * 流程：位置+UV 焊接建拓扑 → 焊接后退化的三角直接丢 → 按 `edgeCollapseCost` 升序反复塌最便宜
 * 的合法边 → 输出（位置取存活节点、法线按面积加权重算、UV 取存活端）。
 *
 * @param source  原始网格（positions/indices/可选 uvs）。
 * @param options 目标三角数与门禁参数。
 */
export function simplifyMesh(source: SimplifyMeshSource, options: SimplifyMeshOptions): SimplifyMeshResult {
  const params = resolveOptions(options);
  const inputVertexCount = vertexCountOf(source.positions);
  const indices = source.indices;
  if (indices.length % 3 !== 0) {
    throw new Error(`indices 长度必须是 3 的倍数: ${indices.length}`);
  }
  const inputTriangleCount = indices.length / 3;
  const uvs = source.uvs ?? null;
  if (uvs && uvs.length !== inputVertexCount * 2) {
    throw new Error(`uvs 长度必须等于顶点数 × 2: ${uvs.length} vs ${inputVertexCount * 2}`);
  }
  const colors = source.colors ?? null;
  if (colors && colors.length !== inputVertexCount * 3) {
    throw new Error(`colors 长度必须等于顶点数 × 3: ${colors.length} vs ${inputVertexCount * 3}`);
  }
  const vec2s = source.vec2s ?? null;
  const vec2Names = vec2s ? Object.keys(vec2s) : [];
  if (vec2s) {
    for (const name of vec2Names) {
      const channel = vec2s[name];
      if (!channel || channel.length !== inputVertexCount * 2) {
        throw new Error(`vec2s[${name}] 长度必须等于顶点数 × 2: ${channel?.length ?? 0} vs ${inputVertexCount * 2}`);
      }
    }
  }
  const vec4s = source.vec4s ?? null;
  const vec4Names = vec4s ? Object.keys(vec4s) : [];
  if (vec4s) {
    for (const name of vec4Names) {
      const channel = vec4s[name];
      if (!channel || channel.length !== inputVertexCount * 4) {
        throw new Error(`vec4s[${name}] 长度必须等于顶点数 × 4: ${channel?.length ?? 0} vs ${inputVertexCount * 4}`);
      }
    }
  }
  const triangleGroups = source.triangleGroups ?? null;
  if (triangleGroups && triangleGroups.length !== inputTriangleCount) {
    throw new Error(`triangleGroups 长度必须等于源三角数: ${triangleGroups.length} vs ${inputTriangleCount}`);
  }
  if (inputTriangleCount <= params.targetTriangles) {
    // 已经达标：原样返回（不重建顶点，避免无意义的重排改变身份）。
    const normals = new Float32Array(inputVertexCount * 3);
    return {
      positions: Float32Array.from(source.positions),
      normals,
      uvs: uvs ? Float32Array.from(uvs) : null,
      colors: colors ? Float32Array.from(colors) : null,
      vec2s: vec2s ? Object.fromEntries(vec2Names.map((name) => [name, Float32Array.from(vec2s[name] as ArrayLike<number>)])) : null,
      vec4s: vec4s ? Object.fromEntries(vec4Names.map((name) => [name, Float32Array.from(vec4s[name] as ArrayLike<number>)])) : null,
      triangleGroups: triangleGroups ? Uint8Array.from(triangleGroups) : null,
      indices: Uint32Array.from(indices),
      vertexCount: inputVertexCount,
      triangleCount: inputTriangleCount,
      inputTriangleCount,
      collapsedEdges: 0,
      rejectedCollapses: 0,
      droppedTriangles: 0,
      reachedTarget: true,
    };
  }

  // ── 焊接建拓扑 ────────────────────────────────────────────────
  // 键含位置 + UV：同位置但 UV 不同的顶点必须是两个节点，否则接缝会被焊死、贴图错位。
  const posQuant = params.weldEpsilon > 0 ? params.weldEpsilon : QUALITY_GATE.quantFallback;
  const uvQuant = params.uvSeamEpsilon > 0 ? params.uvSeamEpsilon : QUALITY_GATE.quantFallback;
  const weldMap = new Map<string, number>();
  const nodeOf = new Int32Array(inputVertexCount);
  const nodeX: number[] = [];
  const nodeY: number[] = [];
  const nodeZ: number[] = [];
  const nodeU: number[] = [];
  const nodeV: number[] = [];
  // 顶点色按节点聚合：焊接到同一节点的多个顶点，颜色取首个非空值（接缝顶点本就分开）。
  const nodeColorR: number[] = [];
  const nodeColorG: number[] = [];
  const nodeColorB: number[] = [];
  // 额外 vec2 通道按节点存一份（塌边时存活端原样保留，不做混合）。
  const nodeVec2s: Record<string, number[]> = {};
  for (const name of vec2Names) nodeVec2s[name] = [];
  const nodeVec4s: Record<string, number[]> = {};
  for (const name of vec4Names) nodeVec4s[name] = [];

  for (let vertex = 0; vertex < inputVertexCount; vertex++) {
    const x = source.positions[vertex * 3] as number;
    const y = source.positions[vertex * 3 + 1] as number;
    const z = source.positions[vertex * 3 + 2] as number;
    const u = uvs ? (uvs[vertex * 2] as number) : 0;
    const v = uvs ? (uvs[vertex * 2 + 1] as number) : 0;
    const positionKey = `${Math.round(x / posQuant)},${Math.round(y / posQuant)},${Math.round(z / posQuant)}`;
    const key = uvs ? `${positionKey}|${Math.round(u / uvQuant)},${Math.round(v / uvQuant)}` : positionKey;
    let node = weldMap.get(key);
    if (node === undefined) {
      node = nodeX.length;
      nodeX.push(x);
      nodeY.push(y);
      nodeZ.push(z);
      nodeU.push(u);
      nodeV.push(v);
      if (colors) {
        nodeColorR.push(colors[vertex * 3] as number);
        nodeColorG.push(colors[vertex * 3 + 1] as number);
        nodeColorB.push(colors[vertex * 3 + 2] as number);
      }
      if (vec2s) {
        for (const name of vec2Names) {
          const channel = vec2s[name] as ArrayLike<number>;
          (nodeVec2s[name] as number[]).push(channel[vertex * 2] as number, channel[vertex * 2 + 1] as number);
        }
      }
      if (vec4s) {
        for (const name of vec4Names) {
          const channel = vec4s[name] as ArrayLike<number>;
          (nodeVec4s[name] as number[]).push(
            channel[vertex * 4] as number,
            channel[vertex * 4 + 1] as number,
            channel[vertex * 4 + 2] as number,
            channel[vertex * 4 + 3] as number,
          );
        }
      }
      weldMap.set(key, node);
    }
    nodeOf[vertex] = node;
  }

  const nodeCount = nodeX.length;
  const nodeAlive = new Uint8Array(nodeCount).fill(1);
  /** 同一位置但 UV 不同的节点 = 接缝：塌掉会把两侧贴图焊在一起，永不参与。 */
  const seamNodes = new Uint8Array(nodeCount);
  if (uvs) {
    const byPosition = new Map<string, number>();
    for (let node = 0; node < nodeCount; node++) {
      const key = `${Math.round((nodeX[node] as number) / posQuant)},${Math.round((nodeY[node] as number) / posQuant)},${Math.round((nodeZ[node] as number) / posQuant)}`;
      const other = byPosition.get(key);
      if (other === undefined) byPosition.set(key, node);
      else {
        seamNodes[node] = 1;
        seamNodes[other] = 1;
      }
    }
  }

  // 位置扁平镜像（塌边后随时更新；代价函数与面积/法线都读它）。
  const flat = new Float64Array(nodeCount * 3);
  for (let node = 0; node < nodeCount; node++) {
    flat[node * 3] = nodeX[node] as number;
    flat[node * 3 + 1] = nodeY[node] as number;
    flat[node * 3 + 2] = nodeZ[node] as number;
  }

  // ── 三角表 ────────────────────────────────────────────────────
  const triA: number[] = [];
  const triB: number[] = [];
  const triC: number[] = [];
  /** 逐三角分组（材质槽 id）；塌边不改变存活三角的归属。 */
  const triGroup: number[] = [];
  let weldedDegenerate = 0;
  for (let tri = 0; tri < inputTriangleCount; tri++) {
    const a = nodeOf[indices[tri * 3] as number] as number;
    const b = nodeOf[indices[tri * 3 + 1] as number] as number;
    const c = nodeOf[indices[tri * 3 + 2] as number] as number;
    if (a === b || b === c || c === a) {
      weldedDegenerate++;
      continue;
    }
    triA.push(a);
    triB.push(b);
    triC.push(c);
    triGroup.push(triangleGroups ? Number(triangleGroups[tri] ?? 0) : 0);
  }

  const triCount = triA.length;
  const triAlive = new Uint8Array(triCount).fill(1);
  const triNormal = new Float64Array(triCount * 3);
  const triArea = new Float64Array(triCount);
  const incident: Array<Set<number>> = new Array(nodeCount);
  for (let node = 0; node < nodeCount; node++) incident[node] = new Set<number>();

  const scratch = new Float64Array(3);
  const quadrics = new Float64Array(nodeCount * QUAD_STRIDE);
  for (let tri = 0; tri < triCount; tri++) {
    const a = triA[tri] as number;
    const b = triB[tri] as number;
    const c = triC[tri] as number;
    (incident[a] as Set<number>).add(tri);
    (incident[b] as Set<number>).add(tri);
    (incident[c] as Set<number>).add(tri);
    triArea[tri] = triArea3d(flat, a, b, c);
    triangleNormal(flat, a, b, c, scratch);
    const nx = scratch[0] as number;
    const ny = scratch[1] as number;
    const nz = scratch[2] as number;
    triNormal[tri * 3] = nx;
    triNormal[tri * 3 + 1] = ny;
    triNormal[tri * 3 + 2] = nz;
    // 平面距离以「三角重心」为参考点：顶点焊过的三角没有唯一原点，重心最稳。
    const cx = ((flat[a * 3] as number) + (flat[b * 3] as number) + (flat[c * 3] as number)) / 3;
    const cy = ((flat[a * 3 + 1] as number) + (flat[b * 3 + 1] as number) + (flat[c * 3 + 1] as number)) / 3;
    const cz = ((flat[a * 3 + 2] as number) + (flat[b * 3 + 2] as number) + (flat[c * 3 + 2] as number)) / 3;
    const planeDistance = -(nx * cx + ny * cy + nz * cz);
    const weight = triArea[tri] as number;
    if (weight > 0) {
      for (const node of [a, b, c]) {
        quadricAddFace(quadrics, node, nx, ny, nz, planeDistance, weight);
      }
    }
  }
  /** 一条边在候选塌点处的二次误差（两顶点二次型相加）；顺带给出该点。 */
  const edgeError = (
    a: number,
    b: number,
  ): { cost: number; x: number; y: number; z: number } => {
    const candidates: Array<[number, number, number]> = [
      [((flat[a * 3] as number) + (flat[b * 3] as number)) * 0.5, ((flat[a * 3 + 1] as number) + (flat[b * 3 + 1] as number)) * 0.5, ((flat[a * 3 + 2] as number) + (flat[b * 3 + 2] as number)) * 0.5],
      [flat[a * 3] as number, flat[a * 3 + 1] as number, flat[a * 3 + 2] as number],
      [flat[b * 3] as number, flat[b * 3 + 1] as number, flat[b * 3 + 2] as number],
    ];
    let best = { cost: Number.POSITIVE_INFINITY, x: candidates[0]?.[0] ?? 0, y: candidates[0]?.[1] ?? 0, z: candidates[0]?.[2] ?? 0 };
    for (const [x, y, z] of candidates) {
      const cost = quadricErrorAt(quadrics, a, x, y, z) + quadricErrorAt(quadrics, b, x, y, z);
      if (cost < best.cost) best = { cost, x, y, z };
    }
    return best;
  };

  let liveTriangles = triCount;
  const target = params.targetTriangles;
  const maxCollapses = params.maxCollapses > 0 ? params.maxCollapses : inputTriangleCount * 4;

  /** 节点是否在网格边界上（存在只被一个三角使用的边）。 */
  const isBoundary = (node: number): boolean => {
    const counts = new Map<number, number>();
    for (const tri of incident[node] as Set<number>) {
      if (triAlive[tri] === 0) continue;
      const a = triA[tri] as number;
      const b = triB[tri] as number;
      const c = triC[tri] as number;
      const pairs: Array<[number, number]> =
        a === node
          ? [[node, b], [node, c], [b, c]]
          : b === node
            ? [[node, a], [node, c], [a, c]]
            : [[node, a], [node, b], [a, b]];
      for (const [x, y] of pairs) {
        if (x !== node && y !== node) continue;
        const other = x === node ? y : x;
        const key = edgeKey(node, other);
        counts.set(key, (counts.get(key) ?? 0) + 1);
      }
    }
    for (const count of counts.values()) if (count === 1) return true;
    return false;
  };

  /** 两节点共享的三角：必须恰好 2 个才是可塌的流形内部边。 */
  const sharedTriangles = (a: number, b: number): number[] => {
    const out: number[] = [];
    const small = (incident[a] as Set<number>).size <= (incident[b] as Set<number>).size ? a : b;
    const other = small === a ? b : a;
    for (const tri of incident[small] as Set<number>) {
      if (triAlive[tri] === 0) continue;
      const a0 = triA[tri] as number;
      const b0 = triB[tri] as number;
      const c0 = triC[tri] as number;
      if (a0 === other || b0 === other || c0 === other) out.push(tri);
    }
    return out;
  };

  /** 三角单位法线（未归一化容错：退化面返回零向量）。 */
  const faceNormalOf = (tri: number): readonly [number, number, number] => {
    const a = (triA[tri] as number) * 3;
    const b = (triB[tri] as number) * 3;
    const c = (triC[tri] as number) * 3;
    const ux = (flat[b] as number) - (flat[a] as number);
    const uy = (flat[b + 1] as number) - (flat[a + 1] as number);
    const uz = (flat[b + 2] as number) - (flat[a + 2] as number);
    const vx = (flat[c] as number) - (flat[a] as number);
    const vy = (flat[c + 1] as number) - (flat[a + 1] as number);
    const vz = (flat[c + 2] as number) - (flat[a + 2] as number);
    const nx = uy * vz - uz * vy;
    const ny = uz * vx - ux * vz;
    const nz = ux * vy - uy * vx;
    const length = Math.hypot(nx, ny, nz);
    if (length < NORMALIZE_EPS) return [0, 0, 0];
    return [nx / length, ny / length, nz / length];
  };

  const heap = new MinHeap();
  const queued = new Set<number>();
  /** 边 → 入堆时定下的塌点（二次误差最小候选）。 */
  const placement = new Map<number, readonly [number, number, number]>();

  const pushEdge = (a: number, b: number): void => {
    if (a === b) return;
    if (nodeAlive[a] === 0 || nodeAlive[b] === 0) return;
    if (seamNodes[a] === 1 || seamNodes[b] === 1) return;
    // 特征边锁定：折角超过阈值的边是外形骨架（裙褶棱、盒角、护板边沿）。
    // 塌掉它外形就平了，而 QEM 代价几乎不涨，所以这里直接禁塌。
    if (params.lockFeatureEdges || (params.preserveMaterialBoundaries && triangleGroups)) {
      const shared = sharedTriangles(a, b);
      if (shared.length === 2) {
        // 材质边界保留（ProOptimizer preserve material boundaries 语义）：
        // 两侧三角属于不同材质槽的边是槽接缝，塌掉会让槽边界漂移、primitive 重排。
        if (
          params.preserveMaterialBoundaries &&
          triangleGroups &&
          (triGroup[shared[0] as number] ?? 0) !== (triGroup[shared[1] as number] ?? 0)
        ) {
          return;
        }
        if (params.lockFeatureEdges) {
          const n0 = faceNormalOf(shared[0] as number);
          const n1 = faceNormalOf(shared[1] as number);
          if (Math.abs(n0[0] * n1[0] + n0[1] * n1[1] + n0[2] * n1[2]) < params.creaseCos) return;
        }
      }
    }
    const key = edgeKey(a, b);
    if (queued.has(key)) return;
    queued.add(key);
    const err = edgeError(a, b);
    const cost = err.cost;
    let x = err.x;
    let y = err.y;
    let z = err.z;
    // 位移护栏：最优点可能为了压误差跳到很远，薄壳件（裙褶/护板）一挪就互相穿。
    // 只接受离边中点不超过 maxDisplacementRatio × 边长 的落点。
    const ex = (flat[a * 3] as number) - (flat[b * 3] as number);
    const ey = (flat[a * 3 + 1] as number) - (flat[b * 3 + 1] as number);
    const ez = (flat[a * 3 + 2] as number) - (flat[b * 3 + 2] as number);
    const edgeLength = Math.hypot(ex, ey, ez);
    const midX = ((flat[a * 3] as number) + (flat[b * 3] as number)) * 0.5;
    const midY = ((flat[a * 3 + 1] as number) + (flat[b * 3 + 1] as number)) * 0.5;
    const midZ = ((flat[a * 3 + 2] as number) + (flat[b * 3 + 2] as number)) * 0.5;
    const drift = Math.hypot(x - midX, y - midY, z - midZ);
    if (drift > params.maxDisplacementRatio * edgeLength) {
      x = midX; y = midY; z = midZ;
    }
    // 塌点跟着代价一起入堆：弹出来时直接用它，避免重算（代价只跟二次型有关，塌边后必然变，跳过重算可以接受）。
    heap.push(cost, key);
    placement.set(key, [x, y, z]);
  };

  const seenEdge = new Set<number>();
  for (let tri = 0; tri < triCount; tri++) {
    const a = triA[tri] as number;
    const b = triB[tri] as number;
    const c = triC[tri] as number;
    for (const [x, y] of [
      [a, b],
      [b, c],
      [c, a],
    ] as const) {
      const key = edgeKey(x, y);
      if (seenEdge.has(key)) continue;
      seenEdge.add(key);
      pushEdge(x, y);
    }
  }

  let collapsedEdges = 0;
  let rejectedCollapses = 0;

  while (liveTriangles > target && collapsedEdges < maxCollapses) {
    const item = heap.pop();
    if (!item) break;
    queued.delete(item.value);
    const a = edgeLow(item.value);
    const b = edgeHigh(item.value);
    if (nodeAlive[a] === 0 || nodeAlive[b] === 0) continue;

    const shared = sharedTriangles(a, b);
    if (shared.length !== 2) continue; // 边已消失或非流形：拓扑在变，静默跳过。
    if (params.preserveBoundary && (isBoundary(a) || isBoundary(b))) {
      rejectedCollapses++;
      continue;
    }

    // 塌点：二次误差最小的候选（端点或中点）；`midpoint=false` 时强制吸到 b 端。
    const placed = placement.get(item.value);
    const midX = ((flat[a * 3] as number) + (flat[b * 3] as number)) * 0.5;
    const midY = ((flat[a * 3 + 1] as number) + (flat[b * 3 + 1] as number)) * 0.5;
    const midZ = ((flat[a * 3 + 2] as number) + (flat[b * 3 + 2] as number)) * 0.5;
    const tx = params.midpoint ? (placed?.[0] ?? midX) : (flat[b * 3] as number);
    const ty = params.midpoint ? (placed?.[1] ?? midY) : (flat[b * 3 + 1] as number);
    const tz = params.midpoint ? (placed?.[2] ?? midZ) : (flat[b * 3 + 2] as number);

    const ax = flat[a * 3] as number;
    const ay = flat[a * 3 + 1] as number;
    const az = flat[a * 3 + 2] as number;
    const bx = flat[b * 3] as number;
    const by = flat[b * 3 + 1] as number;
    const bz = flat[b * 3 + 2] as number;
    const sharedA = shared[0] as number;
    const sharedB = shared[1] as number;

    // 就地探针：把 a/b 挪到塌点算存活三角的新法线，判完立刻复原（不分配临时数组）。
    flat[a * 3] = tx;
    flat[a * 3 + 1] = ty;
    flat[a * 3 + 2] = tz;
    flat[b * 3] = tx;
    flat[b * 3 + 1] = ty;
    flat[b * 3 + 2] = tz;

    let legal = true;
    for (const tri of incident[a] as Set<number>) {
      if (triAlive[tri] === 0 || tri === sharedA || tri === sharedB) continue;
      const na = triA[tri] === a ? b : (triA[tri] as number);
      const nb = triB[tri] === a ? b : (triB[tri] as number);
      const nc = triC[tri] === a ? b : (triC[tri] as number);
      if (na === nb || nb === nc || nc === na) continue; // 塌成一个点：按退化处理。
      if (triArea3d(flat, na, nb, nc) < params.degenerateArea) continue;
      triangleNormal(flat, na, nb, nc, scratch);
      const dot =
        (scratch[0] as number) * (triNormal[tri * 3] as number) +
        (scratch[1] as number) * (triNormal[tri * 3 + 1] as number) +
        (scratch[2] as number) * (triNormal[tri * 3 + 2] as number);
      if (dot < params.minNormalDot) {
        legal = false;
        break;
      }
    }

    if (!legal) {
      flat[a * 3] = ax;
      flat[a * 3 + 1] = ay;
      flat[a * 3 + 2] = az;
      flat[b * 3] = bx;
      flat[b * 3 + 1] = by;
      flat[b * 3 + 2] = bz;
      rejectedCollapses++;
      continue;
    }

    // ── 执行塌边 a → b ──────────────────────────────────────────
    for (const tri of [...(incident[a] as Set<number>)]) {
      if (triAlive[tri] === 0) {
        (incident[a] as Set<number>).delete(tri);
        continue;
      }
      const a0 = triA[tri] as number;
      const b0 = triB[tri] as number;
      const c0 = triC[tri] as number;
      const dies = tri === sharedA || tri === sharedB || a0 === b || b0 === b || c0 === b;
      if (dies) {
        triAlive[tri] = 0;
        liveTriangles--;
        (incident[a0] as Set<number>).delete(tri);
        (incident[b0] as Set<number>).delete(tri);
        (incident[c0] as Set<number>).delete(tri);
        continue;
      }
      if (a0 === a) triA[tri] = b;
      if (b0 === a) triB[tri] = b;
      if (c0 === a) triC[tri] = b;
      (incident[b] as Set<number>).add(tri);
      (incident[a] as Set<number>).delete(tri);
      const na = triA[tri] as number;
      const nb = triB[tri] as number;
      const nc = triC[tri] as number;
      triArea[tri] = triArea3d(flat, na, nb, nc);
      triangleNormal(flat, na, nb, nc, scratch);
      triNormal[tri * 3] = scratch[0] as number;
      triNormal[tri * 3 + 1] = scratch[1] as number;
      triNormal[tri * 3 + 2] = scratch[2] as number;
    }
    nodeAlive[a] = 0;
    (incident[a] as Set<number>).clear();
    collapsedEdges++;
    // 二次型并入存活端：塌边后 a 的误差责任转移到 b 上，后续边的代价才继续反映累计误差。
    for (let k = 0; k < QUAD_STRIDE; k++) {
      quadrics[b * QUAD_STRIDE + k] = (quadrics[b * QUAD_STRIDE + k] as number) + (quadrics[a * QUAD_STRIDE + k] as number);
    }
    // 顶点色并入存活端：按 a/b 各自在塌边前的存活三角面积加权混合，塌边处 AO/基色不跳变。
    if (colors) {
      let areaA = 0;
      let areaB = 0;
      for (const tri of incident[a] as Set<number>) if (triAlive[tri] !== 0) areaA += triArea[tri] as number;
      for (const tri of incident[b] as Set<number>) if (triAlive[tri] !== 0) areaB += triArea[tri] as number;
      const w = areaA / Math.max(1e-9, areaA + areaB);
      nodeColorR[b] = (nodeColorR[b] as number) * (1 - w) + (nodeColorR[a] as number) * w;
      nodeColorG[b] = (nodeColorG[b] as number) * (1 - w) + (nodeColorG[a] as number) * w;
      nodeColorB[b] = (nodeColorB[b] as number) * (1 - w) + (nodeColorB[a] as number) * w;
    }

    for (const tri of [...(incident[b] as Set<number>)]) {
      if (triAlive[tri] === 0) continue;
      const a0 = triA[tri] as number;
      const b0 = triB[tri] as number;
      const c0 = triC[tri] as number;
      for (const [x, y] of [
        [a0, b0],
        [b0, c0],
        [c0, a0],
      ] as const) {
        if (x === b) pushEdge(b, y);
        else if (y === b) pushEdge(b, x);
      }
    }
  }

  // ── 输出 ─────────────────────────────────────────────────────
  const emitMap = new Map<string, number>();
  const outPositions: number[] = [];
  const outNormals: number[] = [];
  const outUvs: number[] = [];
  const outColors: number[] = [];
  const outVec2s: Record<string, number[]> = {};
  for (const name of vec2Names) outVec2s[name] = [];
  const outVec4s: Record<string, number[]> = {};
  for (const name of vec4Names) outVec4s[name] = [];
  const outIndices: number[] = [];
  const outGroups: number[] = [];

  // 折痕感知法线：只在夹角小于 creaseDegrees 的相邻面之间平均。
  // 全网平均会把裙褶、靴筒口这类硬边抹成一条灰带（LOD1 裙面上那圈暗条纹），
  // 折痕内平均才既平滑又不丢折角。折角两侧因此各出一份顶点（标准 smoothing groups）。
  const cosCrease = Math.cos((params.creaseDegrees * Math.PI) / 180);
  const cornerNormal = (node: number, tri: number, out: Float64Array): void => {
    const nx0 = triNormal[tri * 3] as number;
    const ny0 = triNormal[tri * 3 + 1] as number;
    const nz0 = triNormal[tri * 3 + 2] as number;
    let sx = 0;
    let sy = 0;
    let sz = 0;
    for (const other of incident[node] as Set<number>) {
      if (triAlive[other] === 0) continue;
      const nx = triNormal[other * 3] as number;
      const ny = triNormal[other * 3 + 1] as number;
      const nz = triNormal[other * 3 + 2] as number;
      if (nx * nx0 + ny * ny0 + nz * nz0 < cosCrease) continue;
      const weight = triArea[other] as number;
      sx += nx * weight;
      sy += ny * weight;
      sz += nz * weight;
    }
    const len = Math.hypot(sx, sy, sz);
    if (len > CROSS_ZERO_EPS) {
      out[0] = sx / len;
      out[1] = sy / len;
      out[2] = sz / len;
    } else {
      out[0] = nx0;
      out[1] = ny0;
      out[2] = nz0;
    }
  };

  const emit = (node: number, tri: number): number => {
    cornerNormal(node, tri, scratch);
    const nx = scratch[0] as number;
    const ny = scratch[1] as number;
    const nz = scratch[2] as number;
    // 同一节点在同一折痕侧只出一份顶点：键 = 节点 + 量化法线。
    const key = `${node}|${Math.round(nx * 512)},${Math.round(ny * 512)},${Math.round(nz * 512)}`;
    const found = emitMap.get(key);
    if (found !== undefined) return found;
    const id = outPositions.length / 3;
    outPositions.push(flat[node * 3] as number, flat[node * 3 + 1] as number, flat[node * 3 + 2] as number);
    outNormals.push(nx, ny, nz);
    if (uvs) outUvs.push(nodeU[node] as number, nodeV[node] as number);
    if (colors) outColors.push(nodeColorR[node] as number, nodeColorG[node] as number, nodeColorB[node] as number);
    if (vec2s) {
      for (const name of vec2Names) {
        const nodeChannel = nodeVec2s[name] as number[];
        (outVec2s[name] as number[]).push(nodeChannel[node * 2] ?? 0, nodeChannel[node * 2 + 1] ?? 0);
      }
    }
    if (vec4s) {
      for (const name of vec4Names) {
        const nodeChannel = nodeVec4s[name] as number[];
        (outVec4s[name] as number[]).push(
          nodeChannel[node * 4] ?? 0,
          nodeChannel[node * 4 + 1] ?? 0,
          nodeChannel[node * 4 + 2] ?? 0,
          nodeChannel[node * 4 + 3] ?? 0,
        );
      }
    }
    emitMap.set(key, id);
    return id;
  };

  let outputTriangles = 0;
  let areaDegenerate = 0;
  for (let tri = 0; tri < triCount; tri++) {
    if (triAlive[tri] === 0) continue;
    const a = triA[tri] as number;
    const b = triB[tri] as number;
    const c = triC[tri] as number;
    if (a === b || b === c || c === a) {
      areaDegenerate++;
      continue;
    }
    if (triArea3d(flat, a, b, c) < params.degenerateArea) {
      areaDegenerate++;
      continue;
    }
    outIndices.push(emit(a, tri), emit(b, tri), emit(c, tri));
    outGroups.push(triGroup[tri] ?? 0);
    outputTriangles++;
  }

  return {
    positions: Float32Array.from(outPositions),
    normals: Float32Array.from(outNormals),
    uvs: uvs ? Float32Array.from(outUvs) : null,
    colors: colors ? Float32Array.from(outColors) : null,
    vec2s: vec2s
      ? Object.fromEntries(vec2Names.map((name) => [name, Float32Array.from(outVec2s[name] as number[])]))
      : null,
    vec4s: vec4s
      ? Object.fromEntries(vec4Names.map((name) => [name, Float32Array.from(outVec4s[name] as number[])]))
      : null,
    triangleGroups: triangleGroups ? Uint8Array.from(outGroups) : null,
    indices: Uint32Array.from(outIndices),
    vertexCount: outPositions.length / 3,
    triangleCount: outputTriangles,
    inputTriangleCount,
    collapsedEdges,
    rejectedCollapses,
    droppedTriangles: weldedDegenerate + areaDegenerate,
    reachedTarget: outputTriangles <= target,
  };
}
