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
import { SceneBakeError } from "../errors.js";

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
}

/** 收集「只被一个三角形用到」的边，保留它在该三角形里的走向（a→b）。 */
function collectBoundaryEdges(indices: readonly number[], vertexCount: number): BoundaryEdge[] {
  const seen = new Map<string, { a: number; b: number; count: number }>();
  for (let index = 0; index < indices.length; index += 3) {
    const trio = [indices[index], indices[index + 1], indices[index + 2]];
    for (let corner = 0; corner < 3; corner++) {
      const a = trio[corner];
      const b = trio[(corner + 1) % 3];
      if (a === b) continue;
      const key = a < b ? `${a}_${b}` : `${b}_${a}`;
      const entry = seen.get(key);
      if (entry) {
        entry.count += 1;
      } else {
        seen.set(key, { a, b, count: 1 });
      }
    }
  }

  const boundary: BoundaryEdge[] = [];
  for (const entry of seen.values()) {
    if (entry.count === 1) boundary.push({ a: entry.a, b: entry.b });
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

  const boundary = collectBoundaryEdges(Array.from(source as ArrayLike<number>), vertexCount);

  // 环带法线的朝向判据：远离壳心。凸长条（四肢/甲片）的开口环带自然指向端部外侧。
  let centerX = 0;
  let centerY = 0;
  let centerZ = 0;
  for (let index = 0; index < vertexCount; index++) {
    centerX += positionAttr.getX(index);
    centerY += positionAttr.getY(index);
    centerZ += positionAttr.getZ(index);
  }
  centerX /= vertexCount;
  centerY /= vertexCount;
  centerZ /= vertexCount;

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

    // rim 法线 = 边方向 × 表面法线，再按「远离壳心」定向。
    let mx = ey * nz - ez * ny;
    let my = ez * nx - ex * nz;
    let mz = ex * ny - ey * nx;
    const midX = (ax + bx) / 2 - centerX;
    const midY = (ay + by) / 2 - centerY;
    const midZ = (az + bz) / 2 - centerZ;
    if (mx * midX + my * midY + mz * midZ < 0) {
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
      uvs.push(uvAttr ? uvAttr.getX(edge.a) : 0, 0);
    }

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

/** 按 uv.y 区间切出子网格（保留原顶点共享关系，所以切口的边才是真正的边界边）。 */
function sliceBand(
  position: THREE.BufferAttribute,
  normal: THREE.BufferAttribute,
  uv: THREE.BufferAttribute,
  indices: ArrayLike<number>,
  vLo: number,
  vHi: number,
  outward: number,
): THREE.BufferGeometry | undefined {
  const remap = new Map<number, number>();
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const bandIndices: number[] = [];

  const local = (source: number): number => {
    const existing = remap.get(source);
    if (existing !== undefined) return existing;
    const index = positions.length / 3;
    let nx = normal.getX(source);
    let ny = normal.getY(source);
    let nz = normal.getZ(source);
    const length = Math.hypot(nx, ny, nz) || 1;
    nx /= length;
    ny /= length;
    nz /= length;
    positions.push(
      position.getX(source) + nx * outward,
      position.getY(source) + ny * outward,
      position.getZ(source) + nz * outward,
    );
    normals.push(nx, ny, nz);
    uvs.push(uv.getX(source), uv.getY(source));
    remap.set(source, index);
    return index;
  };

  for (let index = 0; index < indices.length; index += 3) {
    const a = indices[index];
    const b = indices[index + 1];
    const c = indices[index + 2];
    const vAvg = (uv.getY(a) + uv.getY(b) + uv.getY(c)) / 3;
    if (vAvg < vLo || vAvg > vHi) continue;
    bandIndices.push(local(a), local(b), local(c));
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
  if (options.plates) {
    result = applyPlates(result, options.plates);
  } else if (options.thickness && options.thickness > 0) {
    result = applyShell(result, { thickness: options.thickness });
  }
  return result;
}
