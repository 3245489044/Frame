/**
 * 通用实体布尔与实体组合内核（geometry）。
 *
 * 以闭合三角汤为输入，用 BSP 平面分割实现 union / subtract / intersect 三种三维实体布尔：
 * - 输入可为索引或非索引几何，不就地修改入参；
 * - 所有非 position / normal 顶点属性（uv / color / aSurf / aZone / …）在分割与裁切时按线性
 *   插值随面携带，切面继承来源面的属性；缺省属性按语义默认值补齐；
 * - 输出为非索引三角汤，按 crease 角重算折痕法线并更新包围体；
 * - 声明式组合：`evaluateSolidExpression` 消费 `SolidExpression` 树（任意嵌套 union / subtract /
 *   intersect），`runSolidProgram` 消费「基体 + 步骤表」的线性声明；步骤/节点可带刚体矩阵；
 * - 不识别主体 / 玩法 / 槽位语义，仅依赖 three 与同目录 `creaseNormals`。
 */

import * as THREE from "three";
import { creaseNormals } from "./solid.js";

export type SolidBooleanOp = "union" | "subtract" | "intersect";

export interface SolidBooleanOptions {
  /** 平面分类容差（米）。默认 1e-6。 */
  readonly epsilon?: number;
  /** T 型接点修复容差（米）。缺省 max(2×epsilon, 1e-5)。 */
  readonly tjunctionTolerance?: number;
  /** 输出折痕法线角度（度）。默认 50。 */
  readonly crease?: number;
  /** 输出是否重算折痕法线。默认 true。 */
  readonly recomputeNormals?: boolean;
}

export interface RepairTJunctionsOptions {
  /** 顶点落在边内的判定容差（米）。默认 1e-6。 */
  readonly tolerance?: number;
}

/** 实体组合表达式叶子：几何 + 可选刚体/仿射矩阵（先生效再参与布尔）。 */
export interface SolidExpressionLeaf {
  readonly kind: "solid";
  readonly geometry: THREE.BufferGeometry;
  readonly matrix?: THREE.Matrix4;
}

/** 实体组合表达式节点：union 至少 2 个子节点；subtract / intersect 恰好 2 个。 */
export interface SolidExpressionBoolean {
  readonly kind: "boolean";
  readonly op: SolidBooleanOp;
  readonly children: readonly SolidExpression[];
}

export type SolidExpression = SolidExpressionLeaf | SolidExpressionBoolean;

/** 线性实体程序的一步：把 `solid`（可带矩阵）以 op 并入当前基体。 */
export interface SolidProgramStep {
  readonly op: SolidBooleanOp;
  readonly solid: THREE.BufferGeometry;
  readonly matrix?: THREE.Matrix4;
}

/** 线性实体程序：基体 + 有序布尔步骤表。 */
export interface SolidProgramSpec {
  readonly base: THREE.BufferGeometry;
  readonly baseMatrix?: THREE.Matrix4;
  readonly steps: readonly SolidProgramStep[];
}

type Triplet = [number, number, number];

interface CsgVertex {
  readonly p: Triplet;
  readonly attrs: Record<string, number[]>;
}

/** 通过并查表统一属性缺省：与 mergeSolids(union) 的语义默认口径一致。 */
const ATTRIBUTE_DEFAULTS: Readonly<Record<string, readonly number[]>> = {
  uv: [0, 0],
  color: [1, 1, 1],
  aSurf: [0, 0, 0, 0],
  aZone: [0, 0],
};

function defaultComponents(name: string, itemSize: number): number[] {
  const preset = ATTRIBUTE_DEFAULTS[name];
  if (preset && preset.length === itemSize) return [...preset];
  return new Array<number>(itemSize).fill(0);
}

function cloneComponents(value: readonly number[]): number[] {
  return value.slice();
}

class CsgPlane {
  constructor(
    public normal: Triplet,
    public w: number,
  ) {}

  clone(): CsgPlane {
    return new CsgPlane([this.normal[0], this.normal[1], this.normal[2]], this.w);
  }

  flip(): void {
    this.normal[0] = -this.normal[0];
    this.normal[1] = -this.normal[1];
    this.normal[2] = -this.normal[2];
    this.w = -this.w;
  }
}

class CsgPolygon {
  constructor(
    public vertices: CsgVertex[],
    public plane: CsgPlane,
  ) {}

  clone(): CsgPolygon {
    return new CsgPolygon(this.vertices.map(cloneVertex), this.plane.clone());
  }

  flip(): void {
    this.vertices.reverse();
    this.plane.flip();
  }
}

function cloneVertex(vertex: CsgVertex): CsgVertex {
  const attrs: Record<string, number[]> = {};
  for (const name of Object.keys(vertex.attrs)) {
    attrs[name] = cloneComponents(vertex.attrs[name] as number[]);
  }
  return { p: [vertex.p[0], vertex.p[1], vertex.p[2]], attrs };
}

function interpolateVertex(a: CsgVertex, b: CsgVertex, t: number): CsgVertex {
  const attrs: Record<string, number[]> = {};
  for (const name of Object.keys(a.attrs)) {
    const va = a.attrs[name] as number[];
    const vb = b.attrs[name] ?? va;
    const out = new Array<number>(va.length);
    for (let i = 0; i < va.length; i++) {
      out[i] = (va[i] as number) + ((vb[i] ?? (va[i] as number)) - (va[i] as number)) * t;
    }
    attrs[name] = out;
  }
  return {
    p: [
      a.p[0] + (b.p[0] - a.p[0]) * t,
      a.p[1] + (b.p[1] - a.p[1]) * t,
      a.p[2] + (b.p[2] - a.p[2]) * t,
    ],
    attrs,
  };
}

function readComponent(
  attribute: THREE.BufferAttribute | THREE.InterleavedBufferAttribute,
  index: number,
  component: number,
): number {
  switch (component) {
    case 0:
      return attribute.getX(index);
    case 1:
      return attribute.getY(index);
    case 2:
      return attribute.getZ(index);
    case 3:
      return attribute.getW(index);
    default: {
      const raw = attribute.array as ArrayLike<number>;
      const stride = (attribute as THREE.BufferAttribute).itemSize;
      return raw[index * stride + component] ?? 0;
    }
  }
}

interface CarriedAttribute {
  readonly name: string;
  readonly attribute: THREE.BufferAttribute | THREE.InterleavedBufferAttribute;
}

/** 收集参与布尔的非 position / normal 属性（保持两操作数并集与稳定顺序）。 */
function collectCarried(geometries: readonly THREE.BufferGeometry[]): {
  names: string[];
  itemSizes: Record<string, number>;
} {
  const names: string[] = [];
  const itemSizes: Record<string, number> = {};
  for (const geometry of geometries) {
    for (const [name, attribute] of Object.entries(geometry.attributes)) {
      if (name === "position" || name === "normal") continue;
      if (itemSizes[name] === undefined) {
        names.push(name);
        itemSizes[name] = (attribute as THREE.BufferAttribute).itemSize;
      }
    }
  }
  return { names, itemSizes };
}

function geometryToPolygons(geometry: THREE.BufferGeometry, epsilon: number): CsgPolygon[] {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | THREE.InterleavedBufferAttribute | undefined;
  if (!position || position.count < 3) return [];
  const index = geometry.getIndex();
  const carried: CarriedAttribute[] = [];
  for (const [name, attribute] of Object.entries(geometry.attributes)) {
    if (name === "position" || name === "normal") continue;
    carried.push({
      name,
      attribute: attribute as THREE.BufferAttribute | THREE.InterleavedBufferAttribute,
    });
  }
  const vertexAt = (offset: number): number => (index ? index.getX(offset) : offset);
  const triangleCount = Math.floor((index ? index.count : position.count) / 3);
  const polygons: CsgPolygon[] = [];
  const minArea = Math.max(1e-14, epsilon * epsilon);

  for (let t = 0; t < triangleCount; t++) {
    const i0 = vertexAt(t * 3);
    const i1 = vertexAt(t * 3 + 1);
    const i2 = vertexAt(t * 3 + 2);
    const ax = readComponent(position, i0, 0);
    const ay = readComponent(position, i0, 1);
    const az = readComponent(position, i0, 2);
    const bx = readComponent(position, i1, 0);
    const by = readComponent(position, i1, 1);
    const bz = readComponent(position, i1, 2);
    const cx = readComponent(position, i2, 0);
    const cy = readComponent(position, i2, 1);
    const cz = readComponent(position, i2, 2);
    const e1x = bx - ax;
    const e1y = by - ay;
    const e1z = bz - az;
    const e2x = cx - ax;
    const e2y = cy - ay;
    const e2z = cz - az;
    const nx = e1y * e2z - e1z * e2y;
    const ny = e1z * e2x - e1x * e2z;
    const nz = e1x * e2y - e1y * e2x;
    const len = Math.hypot(nx, ny, nz);
    if (!(len > minArea)) continue;
    const un = (1 / len);
    const normal: Triplet = [nx * un, ny * un, nz * un];
    const plane = new CsgPlane(normal, normal[0] * ax + normal[1] * ay + normal[2] * az);
    const makeVertex = (i: number): CsgVertex => {
      const attrs: Record<string, number[]> = {};
      for (const entry of carried) {
        const size = entry.attribute.itemSize;
        const values = new Array<number>(size);
        for (let c = 0; c < size; c++) values[c] = readComponent(entry.attribute, i, c);
        attrs[entry.name] = values;
      }
      return {
        p: [
          readComponent(position, i, 0),
          readComponent(position, i, 1),
          readComponent(position, i, 2),
        ],
        attrs,
      };
    };
    polygons.push(new CsgPolygon([makeVertex(i0), makeVertex(i1), makeVertex(i2)], plane));
  }
  return polygons;
}

const COPLANAR = 0;
const FRONT = 1;
const BACK = 2;
const SPANNING = 3;

function splitPolygon(
  plane: CsgPlane,
  polygon: CsgPolygon,
  coplanarFront: CsgPolygon[],
  coplanarBack: CsgPolygon[],
  front: CsgPolygon[],
  back: CsgPolygon[],
  epsilon: number,
): void {
  let polygonType = 0;
  const types: number[] = [];
  for (const vertex of polygon.vertices) {
    const t = plane.normal[0] * vertex.p[0] + plane.normal[1] * vertex.p[1] + plane.normal[2] * vertex.p[2] - plane.w;
    const type = t < -epsilon ? BACK : t > epsilon ? FRONT : COPLANAR;
    polygonType |= type;
    types.push(type);
  }
  switch (polygonType) {
    case COPLANAR: {
      const dot =
        plane.normal[0] * polygon.plane.normal[0] +
        plane.normal[1] * polygon.plane.normal[1] +
        plane.normal[2] * polygon.plane.normal[2];
      (dot > 0 ? coplanarFront : coplanarBack).push(polygon);
      break;
    }
    case FRONT:
      front.push(polygon);
      break;
    case BACK:
      back.push(polygon);
      break;
    default: {
      const f: CsgVertex[] = [];
      const b: CsgVertex[] = [];
      const count = polygon.vertices.length;
      for (let i = 0; i < count; i++) {
        const j = (i + 1) % count;
        const ti = types[i] as number;
        const tj = types[j] as number;
        const vi = polygon.vertices[i] as CsgVertex;
        const vj = polygon.vertices[j] as CsgVertex;
        if (ti !== BACK) f.push(vi);
        if (ti !== FRONT) b.push(ti === BACK ? vi : cloneVertex(vi));
        if ((ti | tj) === SPANNING) {
          const dvx = vj.p[0] - vi.p[0];
          const dvy = vj.p[1] - vi.p[1];
          const dvz = vj.p[2] - vi.p[2];
          const denom = plane.normal[0] * dvx + plane.normal[1] * dvy + plane.normal[2] * dvz;
          const t = Math.abs(denom) > 1e-18
            ? (plane.w - (plane.normal[0] * vi.p[0] + plane.normal[1] * vi.p[1] + plane.normal[2] * vi.p[2])) / denom
            : 0.5;
          const clamped = Math.max(0, Math.min(1, t));
          const v = interpolateVertex(vi, vj, clamped);
          f.push(v);
          b.push(cloneVertex(v));
        }
      }
      if (f.length >= 3) front.push(new CsgPolygon(f, polygon.plane.clone()));
      if (b.length >= 3) back.push(new CsgPolygon(b, polygon.plane.clone()));
      break;
    }
  }
}

class BspNode {
  plane: CsgPlane | null = null;
  front: BspNode | null = null;
  back: BspNode | null = null;
  polygons: CsgPolygon[] = [];

  constructor(
    private readonly epsilon: number,
    polygons?: readonly CsgPolygon[],
  ) {
    if (polygons && polygons.length > 0) this.build(polygons);
  }

  clone(): BspNode {
    const node = new BspNode(this.epsilon);
    node.plane = this.plane ? this.plane.clone() : null;
    node.front = this.front ? this.front.clone() : null;
    node.back = this.back ? this.back.clone() : null;
    node.polygons = this.polygons.map((p) => p.clone());
    return node;
  }

  invert(): void {
    for (const polygon of this.polygons) polygon.flip();
    if (this.plane) this.plane.flip();
    if (this.front) this.front.invert();
    if (this.back) this.back.invert();
    const temp = this.front;
    this.front = this.back;
    this.back = temp;
  }

  clipPolygons(polygons: readonly CsgPolygon[]): CsgPolygon[] {
    if (!this.plane) return polygons.slice();
    let front: CsgPolygon[] = [];
    let back: CsgPolygon[] = [];
    for (const polygon of polygons) {
      splitPolygon(this.plane, polygon, front, back, front, back, this.epsilon);
    }
    if (this.front) front = this.front.clipPolygons(front);
    if (this.back) back = this.back.clipPolygons(back);
    else back = [];
    return front.concat(back);
  }

  clipTo(other: BspNode): void {
    this.polygons = other.clipPolygons(this.polygons);
    if (this.front) this.front.clipTo(other);
    if (this.back) this.back.clipTo(other);
  }

  allPolygons(): CsgPolygon[] {
    let out: CsgPolygon[] = this.polygons.slice();
    if (this.front) out = out.concat(this.front.allPolygons());
    if (this.back) out = out.concat(this.back.allPolygons());
    return out;
  }

  build(polygons: readonly CsgPolygon[]): void {
    if (polygons.length === 0) return;
    if (!this.plane) this.plane = polygons[0]!.plane.clone();
    const front: CsgPolygon[] = [];
    const back: CsgPolygon[] = [];
    for (const polygon of polygons) {
      splitPolygon(this.plane, polygon, this.polygons, this.polygons, front, back, this.epsilon);
    }
    if (front.length > 0) {
      if (!this.front) this.front = new BspNode(this.epsilon);
      this.front.build(front);
    }
    if (back.length > 0) {
      if (!this.back) this.back = new BspNode(this.epsilon);
      this.back.build(back);
    }
  }
}

function combinePolygons(a: CsgPolygon[], b: CsgPolygon[], op: SolidBooleanOp, epsilon: number): CsgPolygon[] {
  const nodeA = new BspNode(epsilon, a);
  const nodeB = new BspNode(epsilon, b);
  switch (op) {
    case "union": {
      nodeA.clipTo(nodeB);
      nodeB.clipTo(nodeA);
      nodeB.invert();
      nodeB.clipTo(nodeA);
      nodeB.invert();
      nodeA.build(nodeB.allPolygons());
      return nodeA.allPolygons();
    }
    case "subtract": {
      nodeA.invert();
      nodeA.clipTo(nodeB);
      nodeB.clipTo(nodeA);
      nodeB.invert();
      nodeB.clipTo(nodeA);
      nodeB.invert();
      nodeA.build(nodeB.allPolygons());
      nodeA.invert();
      return nodeA.allPolygons();
    }
    case "intersect": {
      nodeA.invert();
      nodeB.clipTo(nodeA);
      nodeB.invert();
      nodeA.clipTo(nodeB);
      nodeB.clipTo(nodeA);
      nodeA.build(nodeB.allPolygons());
      nodeA.invert();
      return nodeA.allPolygons();
    }
    default: {
      const exhaust: never = op;
      throw new Error(`[geometry/boolean] 未登记的布尔算子: ${String(exhaust)}`);
    }
  }
}

interface LoopSample {
  readonly x: number;
  readonly y: number;
  readonly z: number;
  /** 非 position / normal 属性分量（顺序同其他属性表；normal 不参与修复插值）。 */
  readonly values: readonly (readonly number[])[];
}

function readAttrValues(
  attribute: THREE.BufferAttribute | THREE.InterleavedBufferAttribute,
  index: number,
): number[] {
  const size = attribute.itemSize;
  const out = new Array<number>(size);
  for (let c = 0; c < size; c++) out[c] = readComponent(attribute, index, c);
  return out;
}

/**
 * 修复 T 型接点（T-junction）。
 *
 * BSP 布尔在共面 / 交线处会让一侧三角的边被插入新顶点而另一侧仍是整边，拓扑审计会把它计成
 * 开放边（非流形边）。本函数扫描全部三角边，把落在边内的全局顶点插回边链，并在三角形所在
 * 平面内按弱凸多边形耳切重三角化，保证同一位置顶点的边完全对齐。
 *
 * 输入为三角汤（索引几何会先展开），不修改入参；所有非 position / normal 属性按边参数线性插值。
 */
export function repairTJunctions(
  input: THREE.BufferGeometry,
  options: RepairTJunctionsOptions = {},
): THREE.BufferGeometry {
  if (!input || typeof input !== "object") throw new Error("[geometry/boolean] repairTJunctions 输入为空");
  const source = input.getIndex() ? input.toNonIndexed() : input;
  const position = source.getAttribute("position") as
    | THREE.BufferAttribute
    | THREE.InterleavedBufferAttribute
    | undefined;
  if (!position) throw new Error("[geometry/boolean] repairTJunctions 缺少 position 属性");
  const triangleCount = Math.floor(position.count / 3);
  if (triangleCount === 0) return source.clone();
  const tolerance = options.tolerance ?? 1e-6;
  if (!(tolerance > 0)) throw new Error("[geometry/boolean] repairTJunctions tolerance 必须 > 0");

  const carried: { name: string; attribute: THREE.BufferAttribute | THREE.InterleavedBufferAttribute }[] = [];
  for (const [name, attribute] of Object.entries(source.attributes)) {
    if (name === "position" || name === "normal") continue;
    carried.push({
      name,
      attribute: attribute as THREE.BufferAttribute | THREE.InterleavedBufferAttribute,
    });
  }

  let minX = Infinity;
  let minY = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  let maxZ = -Infinity;
  for (let i = 0; i < position.count; i++) {
    const x = readComponent(position, i, 0);
    const y = readComponent(position, i, 1);
    const z = readComponent(position, i, 2);
    if (x < minX) minX = x;
    if (y < minY) minY = y;
    if (z < minZ) minZ = z;
    if (x > maxX) maxX = x;
    if (y > maxY) maxY = y;
    if (z > maxZ) maxZ = z;
  }
  const diagonal = Math.hypot(maxX - minX, maxY - minY, maxZ - minZ);

  // 1) 位置聚类：容差内视为同一几何顶点。
  const clusters: { x: number; y: number; z: number }[] = [];
  const clusterCells = new Map<string, number[]>();
  const clusterIdAt = (x: number, y: number, z: number): number => {
    const cx = Math.floor(x / tolerance);
    const cy = Math.floor(y / tolerance);
    const cz = Math.floor(z / tolerance);
    for (let dx = -1; dx <= 1; dx++) {
      for (let dy = -1; dy <= 1; dy++) {
        for (let dz = -1; dz <= 1; dz++) {
          const list = clusterCells.get(`${cx + dx},${cy + dy},${cz + dz}`);
          if (!list) continue;
          for (const id of list) {
            const c = clusters[id] as { x: number; y: number; z: number };
            const ddx = c.x - x;
            const ddy = c.y - y;
            const ddz = c.z - z;
            if (ddx * ddx + ddy * ddy + ddz * ddz <= tolerance * tolerance) {
              return id;
            }
          }
        }
      }
    }
    const id = clusters.length;
    clusters.push({ x, y, z });
    const key = `${cx},${cy},${cz}`;
    const bucket = clusterCells.get(key);
    if (bucket) bucket.push(id);
    else clusterCells.set(key, [id]);
    return id;
  };
  const vertexCluster = new Int32Array(position.count);
  for (let i = 0; i < position.count; i++) {
    vertexCluster[i] = clusterIdAt(
      readComponent(position, i, 0),
      readComponent(position, i, 1),
      readComponent(position, i, 2),
    );
  }

  // 2) 查询网格：只用来快速找线段附近的候选顶点。
  const gridCell = Math.max(tolerance * 8, diagonal / 48, 1e-9);
  const grid = new Map<string, number[]>();
  for (let id = 0; id < clusters.length; id++) {
    const c = clusters[id] as { x: number; y: number; z: number };
    const key = `${Math.floor(c.x / gridCell)},${Math.floor(c.y / gridCell)},${Math.floor(c.z / gridCell)}`;
    const bucket = grid.get(key);
    if (bucket) bucket.push(id);
    else grid.set(key, [id]);
  }

  interface EdgePoint {
    readonly t: number;
    readonly id: number;
  }
  const pointsOnEdge: EdgePoint[] = [];
  const collectEdgePoints = (ax: number, ay: number, az: number, bx: number, by: number, bz: number): EdgePoint[] => {
    pointsOnEdge.length = 0;
    const abx = bx - ax;
    const aby = by - ay;
    const abz = bz - az;
    const len2 = abx * abx + aby * aby + abz * abz;
    if (len2 <= tolerance * tolerance * 4) return pointsOnEdge;
    const ix0 = Math.floor((Math.min(ax, bx) - tolerance) / gridCell);
    const ix1 = Math.floor((Math.max(ax, bx) + tolerance) / gridCell);
    const iy0 = Math.floor((Math.min(ay, by) - tolerance) / gridCell);
    const iy1 = Math.floor((Math.max(ay, by) + tolerance) / gridCell);
    const iz0 = Math.floor((Math.min(az, bz) - tolerance) / gridCell);
    const iz1 = Math.floor((Math.max(az, bz) + tolerance) / gridCell);
    for (let ix = ix0; ix <= ix1; ix++) {
      for (let iy = iy0; iy <= iy1; iy++) {
        for (let iz = iz0; iz <= iz1; iz++) {
          const list = grid.get(`${ix},${iy},${iz}`);
          if (!list) continue;
          for (const id of list) {
            const c = clusters[id] as { x: number; y: number; z: number };
            const vx = c.x - ax;
            const vy = c.y - ay;
            const vz = c.z - az;
            const proj = vx * abx + vy * aby + vz * abz;
            const length = Math.sqrt(len2);
            if (proj <= tolerance * length || proj >= len2 - tolerance * length) continue;
            const t = proj / len2;
            const qx = ax + abx * t;
            const qy = ay + aby * t;
            const qz = az + abz * t;
            const dist = Math.hypot(c.x - qx, c.y - qy, c.z - qz);
            if (dist <= tolerance) pointsOnEdge.push({ t, id });
          }
        }
      }
    }
    pointsOnEdge.sort((u, v) => u.t - v.t);
    // 去重（同一位置簇只保留一次）。
    let write = 0;
    for (let i = 0; i < pointsOnEdge.length; i++) {
      const p = pointsOnEdge[i] as EdgePoint;
      if (write > 0 && (pointsOnEdge[write - 1] as EdgePoint).id === p.id) continue;
      pointsOnEdge[write++] = p;
    }
    pointsOnEdge.length = write;
    return pointsOnEdge;
  };

  const dotNormal = (
    nx: number, ny: number, nz: number,
    ax: number, ay: number, az: number,
    bx: number, by: number, bz: number,
    cx: number, cy: number, cz: number,
  ): number => {
    const ux = bx - ax;
    const uy = by - ay;
    const uz = bz - az;
    const vx = cx - ax;
    const vy = cy - ay;
    const vz = cz - az;
    return nx * (uy * vz - uz * vy) + ny * (uz * vx - ux * vz) + nz * (ux * vy - uy * vx);
  };

  /** 判断点 p 是否阻碍耳切：严格落在三角形内，或落在三角形边界线段上（含容差）。 */
  const blocksEar = (
    px: number, py: number, pz: number,
    ax: number, ay: number, az: number,
    bx: number, by: number, bz: number,
    cx: number, cy: number, cz: number,
    nx: number, ny: number, nz: number,
  ): boolean => {
    const lenBC = Math.hypot(cx - bx, cy - by, cz - bz);
    const lenCA = Math.hypot(ax - cx, ay - cy, az - cz);
    const lenAB = Math.hypot(bx - ax, by - ay, bz - az);
    if (lenBC <= tolerance || lenCA <= tolerance || lenAB <= tolerance) return false;
    const dA = dotNormal(nx, ny, nz, bx, by, bz, cx, cy, cz, px, py, pz) / lenBC;
    if (dA < -tolerance) return false;
    const dB = dotNormal(nx, ny, nz, cx, cy, cz, ax, ay, az, px, py, pz) / lenCA;
    if (dB < -tolerance) return false;
    const dC = dotNormal(nx, ny, nz, ax, ay, az, bx, by, bz, px, py, pz) / lenAB;
    if (dC < -tolerance) return false;
    if (dA > tolerance && dB > tolerance && dC > tolerance) return true;
    // 贴近某条边：只有投影落在线段内（含容差）才算"压在边界上"，越过端点的点不阻挡耳切。
    const onSegment = (
      ex: number, ey: number, ez: number,
      fx: number, fy: number, fz: number,
      length: number,
      distance: number,
    ): boolean => {
      if (Math.abs(distance) > tolerance) return false;
      const ux = fx - ex;
      const uy = fy - ey;
      const uz = fz - ez;
      const len2 = length * length;
      const proj = (px - ex) * ux + (py - ey) * uy + (pz - ez) * uz;
      return proj >= -tolerance * length && proj <= len2 + tolerance * length;
    };
    if (onSegment(bx, by, bz, cx, cy, cz, lenBC, dA)) return true;
    if (onSegment(cx, cy, cz, ax, ay, az, lenCA, dB)) return true;
    if (onSegment(ax, ay, az, bx, by, bz, lenAB, dC)) return true;
    return false;
  };

  const earClip = (loop: readonly LoopSample[], nx: number, ny: number, nz: number): LoopSample[][] => {
    const n = loop.length;
    const ids: number[] = [];
    for (let i = 0; i < n; i++) ids.push(i);
    const triangleOut: LoopSample[][] = [];
    const areaEps = 1e-16;
    let guard = 0;
    while (ids.length > 3 && guard++ < n * n + 16) {
      let clipped = false;
      for (let k = 0; k < ids.length; k++) {
        const ia = ids[(k - 1 + ids.length) % ids.length] as number;
        const ib = ids[k] as number;
        const ic = ids[(k + 1) % ids.length] as number;
        const a = loop[ia] as LoopSample;
        const b = loop[ib] as LoopSample;
        const c = loop[ic] as LoopSample;
        if (dotNormal(nx, ny, nz, a.x, a.y, a.z, b.x, b.y, b.z, c.x, c.y, c.z) <= areaEps) continue;
        let contains = false;
        for (const j of ids) {
          if (j === ia || j === ib || j === ic) continue;
          const p = loop[j] as LoopSample;
          if (blocksEar(p.x, p.y, p.z, a.x, a.y, a.z, b.x, b.y, b.z, c.x, c.y, c.z, nx, ny, nz)) {
            contains = true;
            break;
          }
        }
        if (contains) continue;
        triangleOut.push([a, b, c]);
        ids.splice(k, 1);
        clipped = true;
        break;
      }
      if (!clipped) break;
    }
    if (ids.length === 3) {
      triangleOut.push([loop[ids[0] as number] as LoopSample, loop[ids[1] as number] as LoopSample, loop[ids[2] as number] as LoopSample]);
    } else if (ids.length > 3) {
      // 兜底：退化输入下按扇形输出（后续仍会按零面积过滤）。
      const first = loop[ids[0] as number] as LoopSample;
      for (let i = 1; i + 1 < ids.length; i++) {
        triangleOut.push([first, loop[ids[i] as number] as LoopSample, loop[ids[i + 1] as number] as LoopSample]);
      }
    }
    return triangleOut;
  };

  // 3) 逐三角插入边内顶点并重三角化。
  const outPositions: number[] = [];
  const outValues: number[][][] = carried.map(() => [] as number[][]);
  const pushSample = (sample: LoopSample): void => {
    outPositions.push(sample.x, sample.y, sample.z);
    for (let a = 0; a < carried.length; a++) {
      const attrOut = outValues[a] as number[][];
      attrOut.push((sample.values[a] as number[]).slice());
    }
  };

  const emitTriangle = (a: LoopSample, b: LoopSample, c: LoopSample): void => {
    const ux = b.x - a.x;
    const uy = b.y - a.y;
    const uz = b.z - a.z;
    const vx = c.x - a.x;
    const vy = c.y - a.y;
    const vz = c.z - a.z;
    const cx = uy * vz - uz * vy;
    const cy = uz * vx - ux * vz;
    const cz = ux * vy - uy * vx;
    if (cx * cx + cy * cy + cz * cz < 4e-20) return;
    pushSample(a);
    pushSample(b);
    pushSample(c);
  };

  for (let t = 0; t < triangleCount; t++) {
    const base = t * 3;
    const px = [0, 1, 2].map((c) => readComponent(position, base + c, 0));
    const py = [0, 1, 2].map((c) => readComponent(position, base + c, 1));
    const pz = [0, 1, 2].map((c) => readComponent(position, base + c, 2));
    const cornerValues: number[][][] = [0, 1, 2].map((c) =>
      carried.map((entry) => readAttrValues(entry.attribute, base + c)),
    );
    const cornerSample = (c: number): LoopSample => {
      const cluster = clusters[vertexCluster[base + c] as number] as { x: number; y: number; z: number };
      return {
        x: cluster.x,
        y: cluster.y,
        z: cluster.z,
        values: cornerValues[c] as number[][],
      };
    };

    const loop: LoopSample[] = [];
    for (let c = 0; c < 3; c++) {
      loop.push(cornerSample(c));
      const next = (c + 1) % 3;
      const pts = collectEdgePoints(
        px[c] as number, py[c] as number, pz[c] as number,
        px[next] as number, py[next] as number, pz[next] as number,
      );
      for (const pt of pts) {
        const cluster = clusters[pt.id] as { x: number; y: number; z: number };
        const values = carried.map((_, a) => {
          const va = (cornerValues[c] as number[][])[a] as number[];
          const vb = (cornerValues[next] as number[][])[a] as number[];
          const out = new Array<number>(va.length);
          for (let k = 0; k < va.length; k++) {
            out[k] = (va[k] as number) + ((vb[k] as number) - (va[k] as number)) * pt.t;
          }
          return out;
        });
        loop.push({ x: cluster.x, y: cluster.y, z: cluster.z, values });
      }
    }

    if (loop.length === 3) {
      emitTriangle(loop[0] as LoopSample, loop[1] as LoopSample, loop[2] as LoopSample);
      continue;
    }
    const e1x = (px[1] as number) - (px[0] as number);
    const e1y = (py[1] as number) - (py[0] as number);
    const e1z = (pz[1] as number) - (pz[0] as number);
    const e2x = (px[2] as number) - (px[0] as number);
    const e2y = (py[2] as number) - (py[0] as number);
    const e2z = (pz[2] as number) - (pz[0] as number);
    let nx = e1y * e2z - e1z * e2y;
    let ny = e1z * e2x - e1x * e2z;
    let nz = e1x * e2y - e1y * e2x;
    const nlen = Math.hypot(nx, ny, nz);
    if (!(nlen > 0)) continue;
    nx /= nlen;
    ny /= nlen;
    nz /= nlen;
    const pieces = earClip(loop, nx, ny, nz);
    for (const piece of pieces) {
      emitTriangle(piece[0] as LoopSample, piece[1] as LoopSample, piece[2] as LoopSample);
    }
  }

  const out = new THREE.BufferGeometry();
  out.setAttribute("position", new THREE.Float32BufferAttribute(outPositions, 3));
  for (let a = 0; a < carried.length; a++) {
    const entry = carried[a] as { name: string; attribute: { itemSize: number } };
    const flat: number[] = [];
    for (const row of outValues[a] as number[][]) for (const v of row) flat.push(v);
    out.setAttribute(entry.name, new THREE.Float32BufferAttribute(flat, entry.attribute.itemSize));
  }
  out.computeBoundingBox();
  out.computeBoundingSphere();
  return out;
}

/**
 * 清理 BSP 共面退化产物：顶点位置集合完全相同的重复三角形。
 * - 同一组内同时出现正反绕向 → 互相抵消，整组移除（零体积夹层）；
 * - 同一组内只有同向重复 → 只保留第一个。
 * 输入按三角汤处理，不修改入参。
 */
function cancelCoincidentTriangles(
  geometry: THREE.BufferGeometry,
  tolerance: number,
): THREE.BufferGeometry {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return geometry;
  const triangleCount = Math.floor(position.count / 3);
  if (triangleCount === 0) return geometry;
  const attributeNames = Object.keys(geometry.attributes);
  const vertexKey = (i: number): string =>
    `${Math.round(position.getX(i) / tolerance)},${Math.round(position.getY(i) / tolerance)},${Math.round(position.getZ(i) / tolerance)}`;
  interface Group {
    parityMask: number;
    triangles: number[];
    first: number;
  }
  const groups = new Map<string, Group>();
  for (let t = 0; t < triangleCount; t++) {
    const keys = [vertexKey(t * 3), vertexKey(t * 3 + 1), vertexKey(t * 3 + 2)];
    const order = [0, 1, 2].sort((u, v) => ((keys[u] as string) < (keys[v] as string) ? -1 : (keys[u] as string) > (keys[v] as string) ? 1 : 0));
    // 计算排序置换的奇偶性：逆序数为偶 → 与原绕向同向（parity 0），为奇 → 反向（parity 1）。
    let inversions = 0;
    for (let i = 0; i < 3; i++) {
      for (let j = i + 1; j < 3; j++) {
        if ((order[i] as number) > (order[j] as number)) inversions += 1;
      }
    }
    const parity = inversions % 2;
    const groupKey = order.map((i) => keys[i] as string).join("|");
    const group = groups.get(groupKey);
    if (group) {
      group.parityMask |= parity === 0 ? 1 : 2;
      group.triangles.push(t);
    } else {
      groups.set(groupKey, { parityMask: parity === 0 ? 1 : 2, triangles: [t], first: t });
    }
  }
  const removed = new Set<number>();
  for (const group of groups.values()) {
    if (group.parityMask === 3) {
      for (const t of group.triangles) removed.add(t);
    } else {
      for (let i = 1; i < group.triangles.length; i++) removed.add(group.triangles[i] as number);
    }
  }
  if (removed.size === 0) return geometry;
  const next = new THREE.BufferGeometry();
  for (const name of attributeNames) {
    const attr = geometry.getAttribute(name) as THREE.BufferAttribute;
    const size = attr.itemSize;
    const out = new Float32Array((triangleCount - removed.size) * 3 * size);
    let cursor = 0;
    for (let t = 0; t < triangleCount; t++) {
      if (removed.has(t)) continue;
      for (let corner = 0; corner < 3; corner++) {
        const vi = t * 3 + corner;
        for (let k = 0; k < size; k++) out[cursor++] = readComponent(attr, vi, k);
      }
    }
    next.setAttribute(name, new THREE.BufferAttribute(out, size, attr.normalized));
  }
  return next;
}

function polygonsToGeometry(
  polygons: readonly CsgPolygon[],
  names: readonly string[],
  itemSizes: Readonly<Record<string, number>>,
  options: SolidBooleanOptions,
  epsilon: number,
): THREE.BufferGeometry {
  const positions: number[] = [];
  const values: Record<string, number[]> = {};
  for (const name of names) values[name] = [];
  const defaults: Record<string, number[]> = {};
  for (const name of names) defaults[name] = defaultComponents(name, itemSizes[name] as number);

  const pushVertex = (vertex: CsgVertex): void => {
    positions.push(vertex.p[0], vertex.p[1], vertex.p[2]);
    for (const name of names) {
      const target = values[name] as number[];
      const source = vertex.attrs[name];
      if (source && source.length === itemSizes[name]) {
        for (let c = 0; c < source.length; c++) target.push(source[c] as number);
      } else {
        const fallback = defaults[name] as number[];
        for (let c = 0; c < fallback.length; c++) target.push(fallback[c] as number);
      }
    }
  };

  for (const polygon of polygons) {
    if (polygon.vertices.length < 3) continue;
    const v0 = polygon.vertices[0] as CsgVertex;
    for (let i = 1; i + 1 < polygon.vertices.length; i++) {
      const v1 = polygon.vertices[i] as CsgVertex;
      const v2 = polygon.vertices[i + 1] as CsgVertex;
      // 与 stripDegenerateTriangles 同口径剔除零面积三角形（|cross|² ≥ 4e-20）。
      const e1x = v1.p[0] - v0.p[0];
      const e1y = v1.p[1] - v0.p[1];
      const e1z = v1.p[2] - v0.p[2];
      const e2x = v2.p[0] - v0.p[0];
      const e2y = v2.p[1] - v0.p[1];
      const e2z = v2.p[2] - v0.p[2];
      const cx = e1y * e2z - e1z * e2y;
      const cy = e1z * e2x - e1x * e2z;
      const cz = e1x * e2y - e1y * e2x;
      if (cx * cx + cy * cy + cz * cz < 4e-20) continue;
      pushVertex(v0);
      pushVertex(v1);
      pushVertex(v2);
    }
  }

  const raw = new THREE.BufferGeometry();
  raw.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  for (const name of names) {
    raw.setAttribute(name, new THREE.Float32BufferAttribute(values[name] as number[], itemSizes[name] as number));
  }
  let geometry = raw;
  if (positions.length >= 9) {
    const tolerance = options.tjunctionTolerance ?? Math.max(epsilon * 2, 1e-5);
    const pruned = cancelCoincidentTriangles(raw, tolerance);
    if (pruned !== raw) raw.dispose();
    if (pruned.getAttribute("position").count >= 3) {
      const repaired = repairTJunctions(pruned, { tolerance });
      if (pruned !== repaired) pruned.dispose();
      // 重三角化/cluster 吸附后可能让两组近邻三角重合：出口再消一次共面退化产物。
      const finalized = cancelCoincidentTriangles(repaired, tolerance);
      if (finalized !== repaired) repaired.dispose();
      geometry = finalized;
    } else {
      geometry = pruned;
    }
  }
  const vertexCount = (geometry.getAttribute("position") as THREE.BufferAttribute).count;
  if (vertexCount >= 3 && options.recomputeNormals !== false) {
    creaseNormals(geometry, options.crease ?? 50);
  } else {
    geometry.setAttribute("normal", new THREE.Float32BufferAttribute(new Float32Array(vertexCount * 3), 3));
  }
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

/**
 * 对两个闭合实体做三维布尔：`a op b`。入参不被修改，属性随面携带并按并集输出。
 */
export function booleanSolids(
  a: THREE.BufferGeometry,
  b: THREE.BufferGeometry,
  op: SolidBooleanOp,
  options: SolidBooleanOptions = {},
): THREE.BufferGeometry {
  if (a === undefined || a === null || b === undefined || b === null) {
    throw new Error("[geometry/boolean] booleanSolids 缺少操作数几何");
  }
  const epsilon = options.epsilon ?? 1e-6;
  if (!(epsilon > 0)) throw new Error("[geometry/boolean] epsilon 必须 > 0");
  const carried = collectCarried([a, b]);
  const polygonsA = geometryToPolygons(a, epsilon);
  const polygonsB = geometryToPolygons(b, epsilon);
  if (polygonsA.length === 0 && op !== "union") {
    // 空操作数按空实体处理（subtract 基体为空 → 空；intersect 任一为空 → 空）。
    return polygonsToGeometry([], carried.names, carried.itemSizes, options, epsilon);
  }
  if (polygonsB.length === 0) {
    // 空工具实体：union/subtract 恒等返回 a；intersect 返回空。
    const identity = op === "intersect" ? [] : polygonsA;
    return polygonsToGeometry(identity, carried.names, carried.itemSizes, options, epsilon);
  }
  const result = combinePolygons(polygonsA, polygonsB, op, epsilon);
  return polygonsToGeometry(result, carried.names, carried.itemSizes, options, epsilon);
}

/** 并集：a ∪ b。 */
export function unionSolids(a: THREE.BufferGeometry, b: THREE.BufferGeometry, options?: SolidBooleanOptions): THREE.BufferGeometry {
  return booleanSolids(a, b, "union", options);
}

/** 差集：a − b。 */
export function subtractSolid(a: THREE.BufferGeometry, b: THREE.BufferGeometry, options?: SolidBooleanOptions): THREE.BufferGeometry {
  return booleanSolids(a, b, "subtract", options);
}

/** 交集：a ∩ b。 */
export function intersectSolids(a: THREE.BufferGeometry, b: THREE.BufferGeometry, options?: SolidBooleanOptions): THREE.BufferGeometry {
  return booleanSolids(a, b, "intersect", options);
}

function cloneWithMatrix(geometry: THREE.BufferGeometry, matrix: THREE.Matrix4 | undefined): THREE.BufferGeometry {
  const clone = geometry.clone();
  if (matrix) clone.applyMatrix4(matrix);
  return clone;
}

/**
 * 求值声明式实体组合表达式。
 * - 叶子返回克隆（带矩阵时先施加矩阵）；
 * - union 至少 2 个子节点，按顺序左结合合并；subtract / intersect 必须恰好 2 个子节点。
 */
export function evaluateSolidExpression(
  node: SolidExpression,
  options: SolidBooleanOptions = {},
): THREE.BufferGeometry {
  if (!node || typeof node !== "object") throw new Error("[geometry/boolean] 实体表达式节点为空");
  if (node.kind === "solid") {
    return cloneWithMatrix(node.geometry, node.matrix);
  }
  if (node.kind !== "boolean") {
    throw new Error(`[geometry/boolean] 未登记的表达式节点 kind: ${String((node as { kind?: unknown }).kind)}`);
  }
  const children = node.children;
  if (!Array.isArray(children) || children.length === 0) {
    throw new Error(`[geometry/boolean] ${node.op} 节点缺少子节点`);
  }
  switch (node.op) {
    case "union": {
      if (children.length < 2) {
        throw new Error(`[geometry/boolean] union 至少需要 2 个子节点，实际 ${children.length}`);
      }
      let acc = evaluateSolidExpression(children[0] as SolidExpression, options);
      for (let i = 1; i < children.length; i++) {
        const next = evaluateSolidExpression(children[i] as SolidExpression, options);
        const merged = booleanSolids(acc, next, "union", options);
        acc.dispose();
        next.dispose();
        acc = merged;
      }
      return acc;
    }
    case "subtract":
    case "intersect": {
      if (children.length !== 2) {
        throw new Error(`[geometry/boolean] ${node.op} 需要恰好 2 个子节点，实际 ${children.length}`);
      }
      const left = evaluateSolidExpression(children[0] as SolidExpression, options);
      const right = evaluateSolidExpression(children[1] as SolidExpression, options);
      const result = booleanSolids(left, right, node.op, options);
      left.dispose();
      right.dispose();
      return result;
    }
    default: {
      const exhaust: never = node.op;
      throw new Error(`[geometry/boolean] 未登记的布尔算子: ${String(exhaust)}`);
    }
  }
}

/**
 * 执行线性实体程序：按步骤顺序把工具实体以 op 并入基体。
 * 基体与工具几何不被修改；中间结果仅保留最终件。
 */
export function runSolidProgram(spec: SolidProgramSpec, options: SolidBooleanOptions = {}): THREE.BufferGeometry {
  if (!spec || !spec.base) throw new Error("[geometry/boolean] 实体程序缺少 base");
  if (!Array.isArray(spec.steps)) throw new Error("[geometry/boolean] 实体程序缺少 steps 数组");
  let acc = cloneWithMatrix(spec.base, spec.baseMatrix);
  for (let i = 0; i < spec.steps.length; i++) {
    const step = spec.steps[i] as SolidProgramStep;
    if (!step || !step.solid) throw new Error(`[geometry/boolean] 实体程序第 ${i} 步缺少 solid 几何`);
    const tool = cloneWithMatrix(step.solid, step.matrix);
    const next = booleanSolids(acc, tool, step.op, options);
    acc.dispose();
    tool.dispose();
    acc = next;
  }
  return acc;
}