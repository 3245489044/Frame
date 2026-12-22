/**
 * 曲面后处理层（surface post-processing）。
 *
 * 为什么要有这一层：此前每个 kind 都自己拼 BufferGeometry，于是「有厚度的甲片」「沿布面
 * 起伏的褶皱」这类需求只能靠「再拼几个原语」来糊——原语数量爆炸，而形体依旧不对。
 * 造形（profile/spine/radii）与表面处理（位移、成壳、法线重算）本来就是两件事，
 * 这里把它们拆开：任何 kind 产出几何后，都走同一条后处理链。
 *
 * 两个算子：
 * - `applyRipple`：沿**顶点法线**做正弦位移，相位取 `uv.x`（U 方向）。这是布料褶皱、
 *   压痕、瓦楞的最小模型——位移是位置的函数，不需要新增几何。
 * - `applyShell`：把**开放曲面**变成有厚度的闭合壳（外表面 + 内表面 + 边缘环带）。
 *   边缘环带的法线单独给定，所以棱线是硬的（这正是甲片需要的边缘高光）；曲面部分保留
 *   解析法线，不会被平滑掉。
 *
 * 约束（写成错误码，不做钳制）：
 * - `applyRipple` 需要 `position/normal/uv` 三个属性（U 从 uv.x 取）。
 * - `applyShell` 需要索引网格。闭合网格（无边界边）也能跑，但内表面完全被外表面遮住，
 *   属于纯浪费——配方层应只在 `capStart/capEnd = false` 的曲面上开 `thickness`。
 */

import * as THREE from "three";
import { SamplerError, computeDisplacement, type HeightSampler } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { resolveSurfaceSampler } from "./samplers.js";
import { readSurfaceMesh, type SurfaceMesh } from "../topology/surfaceMesh.js";

export interface RippleOptions {
  /** 位移幅度（米）：峰到谷的位移是 2×amplitude。 */
  readonly amplitude: number;
  /** 沿 U 方向的正弦周期数（1–48）。 */
  readonly cycles: number;
  /** 相位（0–1 的周期比例），同参数多件错开时用。 */
  readonly phase?: number;
}

export interface ShellOptions {
  /** 壳厚（米）：沿法线 ±thickness/2 双向偏移。 */
  readonly thickness: number;
}

/**
 * 分片甲参数：沿 V（脊线/母线方向）把曲面切成 `bands` 片，每片独立成壳。
 *
 * 这是「叠甲」的最小实现：一整片壳读作铁桶，切成 4 片、片与片之间留缝、下方那片
 * 略微外扩压在上一片上，才读作札甲。切分按 uv.y 的区间做，所以对 `sweep`（脊线长度）
 * 与 `lathe`（母线长度）都成立。
 */
export interface PlateOptions {
  /** 片数（2–24）。 */
  readonly bands: number;
  /** 每片壳厚（米）。 */
  readonly thickness: number;
  /** 每片沿 V 两端各让出的比例（0–0.2），制造可见缝隙；缝隙靠丢掉边界处的三角实现。 */
  readonly inset?: number;
  /** 第 k 片沿法线的额外外扩（米/片），让下层压住上层。 */
  readonly step?: number;
}

export interface SurfaceOptions {
  readonly ripple?: RippleOptions;
  readonly thickness?: number;
  readonly plates?: PlateOptions;
  readonly displace?: DisplacePresetOptions;
}

/** 位移参数附带高度场预设名（配方只携带可 JSON 往返的字符串，不内联函数）。 */
export interface DisplacePresetOptions extends DisplaceOptions {
  /** 高度场采样器类型名（内置 corrugation/grille/dimple，或注册表里的 bitmap 等）。 */
  readonly source: string;
  /** 采样器参数表（`bitmap` 的像素/尺寸/wrap）；内置三种不需要参数。 */
  readonly params?: Record<string, unknown>;
}

/**
 * 高度场置换参数：采样器由配方侧提供（预设高度函数），这里只收几何相关的幅度/衰减/上限。
 * `source` 为预设名时由适配器查表取采样器；配方也可内联一个高度函数（运行期纯函数）。
 */
export interface DisplaceOptions {
  /** 位移幅度（米）：峰谷总位移 2×amplitude。 */
  readonly amplitude: number;
  /** 高度基线（0..1）：低于它的谷被压到 0。 */
  readonly offset?: number;
  /** 边界衰减宽度（UV 比例 0..0.5）。 */
  readonly edgeFade?: number;
  /** 位移硬上限（米），防止尖刺拉穿网格。 */
  readonly maxDisplacement?: number;
}

/** 沿顶点法线做正弦位移，U 取 uv.x；位移后必须重算法线，否则明暗不会跟着褶皱走。 */
export function applyRipple(
  geometry: THREE.BufferGeometry,
  options: RippleOptions,
): THREE.BufferGeometry {
  const amplitude = options.amplitude;
  if (!(amplitude > 0)) return geometry;
  const cycles = Math.max(0.5, Math.min(options.cycles, 48));
  const phase = options.phase ?? 0;

  const normal = geometry.getAttribute("normal");
  const uv = geometry.getAttribute("uv");
  if (!normal || !uv) {
    throw new SceneBakeError("surface/ripple-input", "ripple 需要 normal 与 uv 属性（U 取自 uv.x）");
  }

  const clone = geometry.clone();
  const position = clone.getAttribute("position") as THREE.BufferAttribute;
  const normalAttr = clone.getAttribute("normal") as THREE.BufferAttribute;
  const uvAttr = clone.getAttribute("uv") as THREE.BufferAttribute;

  for (let index = 0; index < position.count; index++) {
    const u = uvAttr.getX(index);
    const offset = Math.sin((u * cycles + phase) * Math.PI * 2) * amplitude;
    position.setXYZ(
      index,
      position.getX(index) + normalAttr.getX(index) * offset,
      position.getY(index) + normalAttr.getY(index) * offset,
      position.getZ(index) + normalAttr.getZ(index) * offset,
    );
  }
  position.needsUpdate = true;

  // 位移改变了曲率，解析法线不再成立：按新位置重算法线（按索引平滑，接缝不裂）。
  clone.computeVertexNormals();
  clone.computeBoundingBox();
  clone.computeBoundingSphere();
  return clone;
}

interface BoundaryEdge {
  readonly a: number;
  readonly b: number;
  /** 该边所属三角形里不在边上的第三个顶点——用来判「环带该朝哪侧外翻」。 */
  readonly opposite: number;
}

/**
 * 收集真实边界边（只被一个面用到），保留它在该面里的走向（a→b）与对顶点。
 *
 * 走 `readSurfaceMesh` 的**焊接拓扑**而不是原始索引边：生成器在 UV 接缝 / 硬边 / 封口环处
 * 会把同一位置拆成多个顶点（索引不同），按原始索引数边会把整条接缝误判成边界，
 * 成壳时沿接缝再长一圈环带。焊接（position 容差 1e-6×包围盒）后接缝两侧共享同一个拓扑点，
 * 只有真正的开放边（面数 = 1）才会被收进来。
 */
function collectBoundaryEdges(mesh: SurfaceMesh): BoundaryEdge[] {
  const boundary: BoundaryEdge[] = [];
  for (const entry of mesh.edges.values()) {
    if (entry.faces.length !== 1) continue;
    const poly = mesh.polys[entry.faces[0]!]!;
    const n = poly.verts.length;
    let a = entry.a;
    let b = entry.b;
    let opposite = -1;
    for (let i = 0; i < n; i += 1) {
      const u = poly.verts[i]!;
      const v = poly.verts[(i + 1) % n]!;
      if ((u === entry.a && v === entry.b) || (u === entry.b && v === entry.a)) {
        a = u;
        b = v;
      }
    }
    for (const v of poly.verts) {
      if (v !== a && v !== b) { opposite = v; break; }
    }
    if (opposite < 0) continue; // 退化面（没有第三个顶点），没有环带可长
    boundary.push({
      a: mesh.sourceVertex[a]!,
      b: mesh.sourceVertex[b]!,
      opposite: mesh.sourceVertex[opposite]!,
    });
  }
  return boundary;
}

/**
 * 开放曲面 → 有厚度的闭合壳。
 *
 * 顶点布局：`[0, N)` 外表面（+t/2），`[N, 2N)` 内表面（−t/2，绕序反转），
 * 之后每条边界边 4 个顶点做环带。环带顶点不复用，所以边缘是硬棱——甲片的可读性
 * 全靠这圈硬棱。
 */
export function applyShell(geometry: THREE.BufferGeometry, options: ShellOptions): THREE.BufferGeometry {
  const thickness = options.thickness;
  if (!(thickness > 0)) return geometry;

  const positionAttr = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  const normalAttr = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  const uvAttr = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const sourceIndex = geometry.getIndex();
  if (!positionAttr || !normalAttr || !sourceIndex) {
    throw new SceneBakeError("surface/shell-input", "shell 需要索引网格且带 position/normal 属性");
  }

  const vertexCount = positionAttr.count;
  const half = thickness / 2;
  const positions: number[] = new Array(vertexCount * 6 + 12);
  const normals: number[] = new Array(vertexCount * 6 + 12);
  const uvs: number[] = new Array(vertexCount * 4 + 8);
  positions.length = 0;
  normals.length = 0;
  uvs.length = 0;

  for (let index = 0; index < vertexCount; index++) {
    const nx = normalAttr.getX(index);
    const ny = normalAttr.getY(index);
    const nz = normalAttr.getZ(index);
    positions.push(
      positionAttr.getX(index) + nx * half,
      positionAttr.getY(index) + ny * half,
      positionAttr.getZ(index) + nz * half,
    );
    normals.push(nx, ny, nz);
    uvs.push(uvAttr ? uvAttr.getX(index) : 0, uvAttr ? uvAttr.getY(index) : 0);
  }
  for (let index = 0; index < vertexCount; index++) {
    const nx = normalAttr.getX(index);
    const ny = normalAttr.getY(index);
    const nz = normalAttr.getZ(index);
    positions.push(
      positionAttr.getX(index) - nx * half,
      positionAttr.getY(index) - ny * half,
      positionAttr.getZ(index) - nz * half,
    );
    normals.push(-nx, -ny, -nz);
    uvs.push(uvAttr ? uvAttr.getX(index) : 0, uvAttr ? uvAttr.getY(index) : 0);
  }

  const indices: number[] = [];
  const source = sourceIndex.array;
  for (let index = 0; index < source.length; index += 3) {
    indices.push(source[index], source[index + 1], source[index + 2]);
  }
  for (let index = 0; index < source.length; index += 3) {
    indices.push(
      vertexCount + source[index + 2],
      vertexCount + source[index + 1],
      vertexCount + source[index],
    );
  }

  const surfaceMesh = readSurfaceMesh(geometry, { errorCode: "surface/shell-input", prefix: "surface/shell" });
  const boundary = collectBoundaryEdges(surfaceMesh);

  for (const edge of boundary) {
    const ax = positionAttr.getX(edge.a);
    const ay = positionAttr.getY(edge.a);
    const az = positionAttr.getZ(edge.a);
    const bx = positionAttr.getX(edge.b);
    const by = positionAttr.getY(edge.b);
    const bz = positionAttr.getZ(edge.b);
    const ex = bx - ax;
    const ey = by - ay;
    const ez = bz - az;
    const nx = (normalAttr.getX(edge.a) + normalAttr.getX(edge.b)) / 2;
    const ny = (normalAttr.getY(edge.a) + normalAttr.getY(edge.b)) / 2;
    const nz = (normalAttr.getZ(edge.a) + normalAttr.getZ(edge.b)) / 2;

    // rim 法线 = 边方向 × 表面法线，再朝「该三角形的对顶点」的反方向翻出去。
    // 用对顶点而不是「远离壳心」判朝向：壳心判据在曲率平缓的环带上（穹顶、胴甲）
    // 逐边符号会来回翻，环带明暗就成锯齿；对顶点是同一侧的内点，方向稳定。
    let mx = ey * nz - ez * ny;
    let my = ez * nx - ex * nz;
    let mz = ex * ny - ey * nx;
    const inwardX = positionAttr.getX(edge.opposite) - (ax + bx) / 2;
    const inwardY = positionAttr.getY(edge.opposite) - (ay + by) / 2;
    const inwardZ = positionAttr.getZ(edge.opposite) - (az + bz) / 2;
    if (mx * inwardX + my * inwardY + mz * inwardZ > 0) {
      mx = -mx;
      my = -my;
      mz = -mz;
    }
    // 环带法线必须单位化：叉积模长 = |边|·sin(夹角)，短边会得到接近 0 的法线，
    // 直接写进 GLB 会让 int8 量化后的法线退化（明暗与 AO 都会跟着错）。
    const mLength = Math.hypot(mx, my, mz);
    if (mLength < 1e-9) {
      // 退化边（长度趋 0）：退回该处表面法线，至少不平。
      const nLength = Math.hypot(nx, ny, nz) || 1;
      mx = nx / nLength;
      my = ny / nLength;
      mz = nz / nLength;
    } else {
      mx /= mLength;
      my /= mLength;
      mz /= mLength;
    }

    const base = positions.length / 3;
    // v0 = 外 a，v1 = 内 a，v2 = 外 b，v3 = 内 b
    positions.push(
      ax + nx * half, ay + ny * half, az + nz * half,
      ax - nx * half, ay - ny * half, az - nz * half,
      bx + nx * half, by + ny * half, bz + nz * half,
      bx - nx * half, by - ny * half, bz - nz * half,
    );
    for (let corner = 0; corner < 4; corner++) {
      normals.push(mx, my, mz);
    }
    // 环带 UV 四个角必须互不相同，否则整条棱环的 UV 面积恒为 0，
    // 会按「每条边界边 2 个」计入 check/uv-degenerate。
    // U 走边方向（a → b）、V 跨厚度（外 → 内），就是一张正常矩形。
    const ua = uvAttr ? uvAttr.getX(edge.a) : 0;
    const ub = uvAttr ? uvAttr.getX(edge.b) : 1;
    uvs.push(ua, 0, ua, 1, ub, 0, ub, 1);

    // 环带绕序与 m 同向：(外a,内a,内b) 与 (外a,内b,外b) 的叉积都是 +m。
    indices.push(base, base + 1, base + 3, base, base + 3, base + 2);
  }

  const shell = new THREE.BufferGeometry();
  shell.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  shell.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  shell.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  shell.setIndex(indices);
  shell.computeBoundingBox();
  shell.computeBoundingSphere();
  return shell;
}

/**
 * 按 uv.y 区间切出子网格：在边界上**真正裁剪三角**，而不是丢掉整块三角。
 *
 * 丢整块的做法要求每片至少含一圈完整环，否则该片会空掉——配方写「4 片」结果出来 2 片
 * 甚至 0 片，而且没有任何报错。裁剪把跨越边界的三角切成多边形再扇形三角化，切口落在
 * 精确的 v 值上：片边是直的，且与网格密度无关。
 */
interface BandVertex {
  readonly x: number;
  readonly y: number;
  readonly z: number;
  readonly nx: number;
  readonly ny: number;
  readonly nz: number;
  readonly u: number;
  readonly v: number;
}

function bandVertex(
  position: THREE.BufferAttribute,
  normal: THREE.BufferAttribute,
  uv: THREE.BufferAttribute,
  index: number,
): BandVertex {
  let nx = normal.getX(index);
  let ny = normal.getY(index);
  let nz = normal.getZ(index);
  const length = Math.hypot(nx, ny, nz) || 1;
  nx /= length;
  ny /= length;
  nz /= length;
  return {
    x: position.getX(index),
    y: position.getY(index),
    z: position.getZ(index),
    nx,
    ny,
    nz,
    u: uv.getX(index),
    v: uv.getY(index),
  };
}

function interpolateBandVertex(a: BandVertex, b: BandVertex, t: number, v: number): BandVertex {
  return {
    x: a.x + (b.x - a.x) * t,
    y: a.y + (b.y - a.y) * t,
    z: a.z + (b.z - a.z) * t,
    nx: a.nx + (b.nx - a.nx) * t,
    ny: a.ny + (b.ny - a.ny) * t,
    nz: a.nz + (b.nz - a.nz) * t,
    u: a.u + (b.u - a.u) * t,
    v,
  };
}

/** 多边形按 v 半空间裁剪（Sutherland–Hodgman 的一维版本）。 */
function clipBand(polygon: readonly BandVertex[], bound: number, keepGreater: boolean): BandVertex[] {
  const output: BandVertex[] = [];
  for (let index = 0; index < polygon.length; index++) {
    const current = polygon[index];
    const next = polygon[(index + 1) % polygon.length];
    const currentIn = keepGreater ? current.v >= bound : current.v <= bound;
    const nextIn = keepGreater ? next.v >= bound : next.v <= bound;
    if (currentIn) output.push(current);
    if (currentIn !== nextIn) {
      const denominator = next.v - current.v;
      if (Math.abs(denominator) < 1e-12) continue;
      const t = (bound - current.v) / denominator;
      output.push(interpolateBandVertex(current, next, t, bound));
    }
  }
  return output;
}

function sliceBand(
  position: THREE.BufferAttribute,
  normal: THREE.BufferAttribute,
  uv: THREE.BufferAttribute,
  indices: ArrayLike<number>,
  vLo: number,
  vHi: number,
  outward: number,
): THREE.BufferGeometry | undefined {
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const bandIndices: number[] = [];
  const remap = new Map<string, number>();

  const local = (vertex: BandVertex): number => {
    // 相邻三角裁出来的同一个切口点必须合并，否则切口内部会被当成边界边、补出一圈假环带。
    const key = `${vertex.x.toFixed(6)},${vertex.y.toFixed(6)},${vertex.z.toFixed(6)}|${vertex.u.toFixed(5)},${vertex.v.toFixed(5)}`;
    const existing = remap.get(key);
    if (existing !== undefined) return existing;
    const index = positions.length / 3;
    positions.push(
      vertex.x + vertex.nx * outward,
      vertex.y + vertex.ny * outward,
      vertex.z + vertex.nz * outward,
    );
    normals.push(vertex.nx, vertex.ny, vertex.nz);
    uvs.push(vertex.u, vertex.v);
    remap.set(key, index);
    return index;
  };

  for (let index = 0; index < indices.length; index += 3) {
    const triangle = [
      bandVertex(position, normal, uv, indices[index]),
      bandVertex(position, normal, uv, indices[index + 1]),
      bandVertex(position, normal, uv, indices[index + 2]),
    ];
    let polygon = clipBand(triangle, vLo, true);
    if (polygon.length < 3) continue;
    polygon = clipBand(polygon, vHi, false);
    if (polygon.length < 3) continue;
    for (let corner = 1; corner < polygon.length - 1; corner++) {
      bandIndices.push(local(polygon[0]), local(polygon[corner]), local(polygon[corner + 1]));
    }
  }

  if (bandIndices.length === 0) return undefined;
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(bandIndices);
  return geometry;
}
/**
 * 分片甲：沿 V 切 `bands` 片，每片独立 `applyShell`，第 k 片沿法线外扩 `k * step`。
 *
 * 为什么要丢边界处的三角做缝隙：片与片如果严丝合缝，成壳之后两条环带会互相贴死，
 * 在 512 px 上根本看不见分片。按 `inset` 让出的那一圈去掉后，缝是真空的，AO 会把缝压暗。
 */
export function applyPlates(geometry: THREE.BufferGeometry, options: PlateOptions): THREE.BufferGeometry {
  const bands = Math.max(2, Math.min(24, Math.round(options.bands)));
  const thickness = options.thickness;
  if (!(thickness > 0)) {
    throw new SceneBakeError("surface/plates-input", `plates.thickness 必须 > 0，实际: ${String(thickness)}`);
  }
  const inset = options.inset ?? 0.02;
  const step = options.step ?? 0;

  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  const normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  const uv = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const sourceIndex = geometry.getIndex();
  if (!position || !normal || !uv || !sourceIndex) {
    throw new SceneBakeError("surface/plates-input", "plates 需要索引网格且带 position/normal/uv 属性（V 取自 uv.y）");
  }

  const mergedPositions: number[] = [];
  const mergedNormals: number[] = [];
  const mergedUvs: number[] = [];
  const mergedIndices: number[] = [];

  for (let band = 0; band < bands; band++) {
    const vLo = band / bands + inset;
    const vHi = (band + 1) / bands - inset;
    if (vHi <= vLo) {
      throw new SceneBakeError("surface/plates-input", `plates.inset=${inset} 对 ${bands} 片过大，该片没有剩余区间`);
    }
    const slice = sliceBand(position, normal, uv, sourceIndex.array as ArrayLike<number>, vLo, vHi, band * step);
    if (!slice) continue;
    const shell = applyShell(slice, { thickness });
    const base = mergedPositions.length / 3;
    const shellPositions = shell.getAttribute("position");
    const shellNormals = shell.getAttribute("normal");
    const shellUvs = shell.getAttribute("uv");
    for (let index = 0; index < shellPositions.count; index++) {
      mergedPositions.push(shellPositions.getX(index), shellPositions.getY(index), shellPositions.getZ(index));
      mergedNormals.push(shellNormals.getX(index), shellNormals.getY(index), shellNormals.getZ(index));
      mergedUvs.push(shellUvs.getX(index), shellUvs.getY(index));
    }
    const shellIndex = shell.getIndex()!;
    for (let index = 0; index < shellIndex.count; index++) mergedIndices.push(base + shellIndex.getX(index));
    slice.dispose();
    shell.dispose();
  }

  if (mergedIndices.length === 0) {
    throw new SceneBakeError("surface/plates-input", `plates 切分后没有剩下任何三角（inset=${inset} 可能过大）`);
  }

  const result = new THREE.BufferGeometry();
  result.setAttribute("position", new THREE.Float32BufferAttribute(mergedPositions, 3));
  result.setAttribute("normal", new THREE.Float32BufferAttribute(mergedNormals, 3));
  result.setAttribute("uv", new THREE.Float32BufferAttribute(mergedUvs, 2));
  result.setIndex(mergedIndices);
  result.computeBoundingBox();
  result.computeBoundingSphere();
  return result;
}

/**
 * 高度场置换：沿顶点法线按高度场位移，位移后重算法线。
 *
 * 采样器由调用方（配方/预设）注入；本算子只负责把纯计算层算出的标量位移落到位置上，
 * 与 ripple/shell/plates 同属一条后处理链，排在位移类算子之后、成壳/分片之前。
 */
export function applyDisplace(
  geometry: THREE.BufferGeometry,
  sampler: HeightSampler,
  options: DisplaceOptions,
): THREE.BufferGeometry {
  if (!(options.amplitude > 0)) return geometry;

  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  const normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  if (!position || !normal) {
    throw new SceneBakeError("surface/displace-input", "displace 需要 position 与 normal 属性");
  }
  const uv = (geometry.getAttribute("uv") as THREE.BufferAttribute | undefined) ?? null;

  const result = computeDisplacement(
    position.array as ArrayLike<number>,
    normal.array as ArrayLike<number>,
    uv ? (uv.array as ArrayLike<number>) : null,
    sampler,
    options,
  );

  const clone = geometry.clone();
  const posAttr = clone.getAttribute("position") as THREE.BufferAttribute;
  const nrmAttr = clone.getAttribute("normal") as THREE.BufferAttribute;
  for (let index = 0; index < result.vertexCount; index++) {
    const d = result.displacements[index];
    posAttr.setXYZ(
      index,
      posAttr.getX(index) + nrmAttr.getX(index) * d,
      posAttr.getY(index) + nrmAttr.getY(index) * d,
      posAttr.getZ(index) + nrmAttr.getZ(index) * d,
    );
  }
  posAttr.needsUpdate = true;
  clone.computeVertexNormals();
  clone.computeBoundingBox();
  clone.computeBoundingSphere();
  return clone;
}

/**
 * 内置采样器表已迁到注册表（`bake/samplers.ts`），本文件只保留算子。
 * 采样器符号的唯一出口是 `samplers.ts`，不再从本文件二次导出。
 */

/**
 * 按描述符取采样器：注册表错误统一收敛成 `SceneBakeError`（code 原样保留），
 * 这样调用方只需认一种异常类型，又能按 `sampler/*` 归类。
 */
export function samplerFor(source: string, params?: Record<string, unknown>): HeightSampler {
  try {
    return resolveSurfaceSampler(source, params);
  } catch (error) {
    if (error instanceof SamplerError) {
      throw new SceneBakeError(error.code, error.message, error.detail);
    }
    throw error;
  }
}

/** 统一后处理入口：先位移（需要原法线），再成壳/分片（需要位移后的法线）。 */
export function applySurface(
  geometry: THREE.BufferGeometry,
  options: SurfaceOptions | undefined,
): THREE.BufferGeometry {
  if (!options) return geometry;
  let result = geometry;
  if (options.ripple && options.ripple.amplitude > 0) {
    result = applyRipple(result, options.ripple);
  }
  if (options.displace && options.displace.amplitude > 0) {
    const displace = options.displace as DisplacePresetOptions;
    const sampler = samplerFor(displace.source, displace.params);
    result = applyDisplace(result, sampler, displace);
  }
  if (options.plates) {
    result = applyPlates(result, options.plates);
  } else if (options.thickness && options.thickness > 0) {
    result = applyShell(result, { thickness: options.thickness });
  }
  return result;
}
