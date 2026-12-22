/**
 * 参数域拓扑：在平的 (u,v) 域里铺栅格、挖孔、收内孔。
 *
 * 本模块只操作 u/v 与顶点索引，不决定截面形状；形状由映射函数（`maps.ts`）给出。
 *
 * 孔的处理分两段，都在参数域里做：
 * 1. **外塌**：孔矩形的每条边按**径向**（相对矩形中心）投到内切椭圆上。
 *    径向是一一对应且单调的，所以不会像「按边逐点匹配」那样在角上拽出帐篷脊。
 * 2. **碗**：椭圆再收到内孔（椭圆或杏仁），沿线按 smoothstep 推深度，形成真凹陷。
 *    内孔内部不铺面——那是孔。
 */

import * as THREE from "three";
import { declareSurfaceFaces } from "../../topology/surfaceMesh.js";
import type {
  ParamGridResult,
  ParamGridSpec,
  ParamHoleSpec,
  ParamPoint,
} from "./types.js";

/**
 * 顶点合并容差（米）。
 *
 * 孔边界有两条到达路径（矩形边直取 vs 值 / 椭圆环由 atan2 反算），同一个物理点会差
 * 1–3 µm——那是 `atan2 → sin` 往返的舍入，不是形状。1 µm 的容差兜不住，留在网格里
 * 就是几个 1e-10 的近退化三角（门禁按零面积拒）。50 µm 远小于任何可见特征
 * （眼裂尖端相邻点仍有 0.3 mm 间距），既能吞掉舍入又不误合真点。
 */
const WELD = 1e-5;

function uniqueSorted(values: readonly number[], tol = 1e-6): number[] {
  const sorted = [...values].sort((a, b) => a - b);
  const out: number[] = [];
  for (const value of sorted) {
    if (out.length === 0 || value - out[out.length - 1]! > tol) out.push(value);
  }
  return out;
}

/** smoothstep：两端导数归零，碗沿与皮面相切。 */
function smoothstep(t: number): number {
  const x = Math.min(1, Math.max(0, t));
  return x * x * (3 - 2 * x);
}

function depthAt(depth: number | readonly [number, number] | undefined, t: number): number {
  if (depth === undefined) return 0.0045 * smoothstep(t);
  if (typeof depth === "number") return depth * smoothstep(t);
  const [from, to] = depth;
  return from + (to - from) * smoothstep(t);
}

function indexOfLine(lines: readonly number[], value: number): number {
  let best = 0;
  let bestDelta = Infinity;
  for (let i = 0; i < lines.length; i++) {
    const delta = Math.abs(lines[i]! - value);
    if (delta < bestDelta) {
      bestDelta = delta;
      best = i;
    }
  }
  return best;
}

/**
 * 展开 `mirrorOf`：把镜像孔的 vRange 解成源孔关于 v=0.5 的镜像。
 *
 * 在**取线之前**做，所以镜像孔和手写孔最终落到的 v 线与格子完全一致；
 * 源孔必须排在前面（同一份配方里的阅读顺序 = 数据依赖顺序，不做事后重排）。
 */
function resolveMirroredHoles(
  holes: readonly ParamHoleSpec[],
): readonly (ParamHoleSpec & { vRange: readonly [number, number] })[] {
  const out: (ParamHoleSpec & { vRange: readonly [number, number] })[] = [];
  const byId = new Map<string, ParamHoleSpec & { vRange: readonly [number, number] }>();
  for (const hole of holes) {
    const source = hole.mirrorOf !== undefined ? byId.get(hole.mirrorOf) : undefined;
    if (hole.mirrorOf !== undefined && !source) {
      throw new Error(
        `paramGrid: holes 的 ${hole.id}.mirrorOf="${hole.mirrorOf}" 必须指向**排在它前面**的孔`,
      );
    }
    const vRange = source !== undefined
      ? ([0.5 - source.vRange[1], 0.5 - source.vRange[0]] as const)
      : hole.vRange;
    if (!vRange) throw new Error(`paramGrid: holes 的 ${hole.id} 缺少 vRange（非镜像孔必须显式给）`);
    const resolved = { ...hole, vRange } as ParamHoleSpec & { vRange: readonly [number, number] };
    out.push(resolved);
    byId.set(resolved.id, resolved);
  }
  return out;
}

/** 铺一张覆盖型网格。 */
export function buildParamGrid(spec: ParamGridSpec): ParamGridResult {
  const holes = resolveMirroredHoles(spec.holes ?? []);

  // ── 参数线：孔的边界必须成为线，否则孔边对不上格子 ──
  const uSeed: number[] = [];
  const vSeed: number[] = [];
  if (spec.uLines) uSeed.push(...spec.uLines);
  else {
    const n = Math.max(2, Math.round(spec.nu ?? 24));
    for (let i = 0; i <= n; i++) uSeed.push(i / n);
  }
  if (spec.vLines) vSeed.push(...spec.vLines);
  else {
    const n = Math.max(2, Math.round(spec.nv ?? 24));
    for (let i = 0; i <= n; i++) vSeed.push(i / n);
  }
  for (const hole of holes) {
    uSeed.push(hole.uRange[0], hole.uRange[1]);
    vSeed.push(hole.vRange[0], hole.vRange[1]);
  }
  const us = uniqueSorted(uSeed);
  const vs = uniqueSorted(vSeed);

  // ── 顶点池：位置去重。孔边与外部格子用同一 uv 采样，位置相同则索引相同 ──
  //
  // 去重键不能是「取整格」，否则落在格子分界上的两个同一点会被分到相邻格
  // （实测：椭圆点 y=−8937.5 µm，一段路径取成 −8937、另一段 −8938，于是零点面上
  // 留了 8 个 2.5e-11 的近退化三角）。这里改成查 3×3×3 邻域、按真实距离判等。
  const positions: number[] = [];
  const uvs: number[] = [];
  const weldGrid = new Map<string, number[]>();
  const cellOf = (value: number): number => Math.round(value / WELD);
  const addVertex = (point: ParamPoint, u: number, v: number): number => {
    const cx = cellOf(point[0]);
    const cy = cellOf(point[1]);
    const cz = cellOf(point[2]);
    for (let dx = -1; dx <= 1; dx++) {
      for (let dy = -1; dy <= 1; dy++) {
        for (let dz = -1; dz <= 1; dz++) {
          const list = weldGrid.get(`${cx + dx},${cy + dy},${cz + dz}`);
          if (!list) continue;
          for (const index of list) {
            const ddx = positions[index * 3]! - point[0];
            const ddy = positions[index * 3 + 1]! - point[1];
            const ddz = positions[index * 3 + 2]! - point[2];
            if (ddx * ddx + ddy * ddy + ddz * ddz <= WELD * WELD) return index;
          }
        }
      }
    }
    const index = positions.length / 3;
    positions.push(point[0], point[1], point[2]);
    uvs.push(u, v);
    const key = `${cx},${cy},${cz}`;
    const bucket = weldGrid.get(key);
    if (bucket) bucket.push(index);
    else weldGrid.set(key, [index]);
    return index;
  };

  const indices: number[] = [];
  const faces: number[][] = [];
  // 逐三角校验：任何一个顶点重合都直接丢——包含**对角**重合（a===c / b===d）。
  // 只判相邻边的话会漏掉「四边形塌成一条线」的情况，输出 `(a,b,a)` 这种零面积三角。
  const pushTri = (a: number, b: number, c: number): void => {
    if (a !== b && b !== c && c !== a) indices.push(a, b, c);
  };
  const pushQuad = (a: number, b: number, c: number, d: number): void => {
    const before = indices.length;
    pushTri(a, b, c);
    pushTri(a, c, d);
    // 只有完整四角不重合时才声明为四边形面（退化角点按三角面声明）。
    if (indices.length - before === 6 && a !== b && b !== c && c !== d && d !== a) {
      faces.push([a, b, c, d]);
    } else {
      const tris = indices.slice(before);
      for (let t = 0; t < tris.length; t += 3) faces.push([tris[t]!, tris[t + 1]!, tris[t + 2]!]);
    }
  };

  const holeSpans = holes.map((hole) => ({
    hole,
    i0: indexOfLine(us, hole.uRange[0]),
    i1: indexOfLine(us, hole.uRange[1]),
    j0: indexOfLine(vs, hole.vRange[0]),
    j1: indexOfLine(vs, hole.vRange[1]),
  }));

  const coveredCells = new Set<string>();
  for (const span of holeSpans) {
    for (let i = span.i0; i < span.i1; i++) {
      for (let j = span.j0; j < span.j1; j++) coveredCells.add(`${i},${j}`);
    }
  }

  // ── 常规格子 ──
  let cellCount = 0;
  for (let i = 0; i < us.length - 1; i++) {
    for (let j = 0; j < vs.length - 1; j++) {
      cellCount++;
      if (coveredCells.has(`${i},${j}`)) continue;
      const u0 = us[i]!;
      const u1 = us[i + 1]!;
      const v0 = vs[j]!;
      const v1 = vs[j + 1]!;
      const a = addVertex(spec.map(u0, v0).point, u0, v0);
      const b = addVertex(spec.map(u1, v0).point, u1, v0);
      const c = addVertex(spec.map(u1, v1).point, u1, v1);
      const d = addVertex(spec.map(u0, v1).point, u0, v1);
      pushQuad(a, b, c, d);
    }
  }

  // ── 孔：外塌 + 碗 ──
  let minDepth = 0;
  let holeBoundaryEdges = 0;
  for (const span of holeSpans) {
    const { hole, i0, i1, j0, j1 } = span;
    const uc = (us[i0]! + us[i1]!) / 2;
    const vc = (vs[j0]! + vs[j1]!) / 2;
    const au = (us[i1]! - us[i0]!) / 2;
    const av = (vs[j1]! - vs[j0]!) / 2;
    if (au <= 0 || av <= 0) continue;

    // 矩形边界（沿四条边，逆时针，角点不重复）
    const ring: Array<readonly [number, number]> = [];
    for (let i = i0; i < i1; i++) ring.push([us[i]!, vs[j0]!]);
    for (let j = j0; j < j1; j++) ring.push([us[i1]!, vs[j]!]);
    for (let i = i1; i > i0; i--) ring.push([us[i]!, vs[j1]!]);
    for (let j = j1; j > j0; j--) ring.push([us[i0]!, vs[j]!]);
    const n = ring.length;

    const [sx, sy] = hole.innerScale ?? [0.78, 0.55];
    const taper = hole.taper ?? 0.42;
    const rings = Math.max(1, Math.round(hole.rings ?? 5));
    const almond = hole.shape === "almond";

    // 每个边界点的「径向角」——相对矩形中心，在椭圆度量下
    const angles: number[] = [];
    for (const [u, v] of ring) {
      angles.push(Math.atan2((v - vc) / av, (u - uc) / au));
    }

    const ellipseUv = (k: number): readonly [number, number] => [
      uc + au * Math.cos(angles[k]!),
      vc + av * Math.sin(angles[k]!),
    ];
    const innerUv = (k: number): readonly [number, number] => {
      const phi = angles[k]!;
      let cos = Math.cos(phi);
      const sin = Math.sin(phi);
      // 杏仁收尖：`u` 方向（脸面上是「眼睛高度」）在水平两端收到 0，眼角才是尖的。
      if (almond) cos *= 1 - taper * Math.pow(Math.abs(sin), 1.6);
      return [uc + au * sx * cos, vc + av * sy * sin];
    };

    // 外塌：矩形边 → 椭圆，按径向逐点连
    const cols = Math.max(1, Math.round((rings * 2) / 3));
    const outerGrid: number[][] = [];
    const innerGrid: number[][] = [];
    for (let c = 0; c <= cols; c++) {
      const t = c / cols;
      const row: number[] = [];
      for (let k = 0; k < n; k++) {
        const [ru, rv] = ring[k]!;
        const [eu, ev] = ellipseUv(k);
        const u = ru + (eu - ru) * t;
        const v = rv + (ev - rv) * t;
        row.push(addVertex(spec.map(u, v).point, u, v));
      }
      outerGrid.push(row);
    }
    for (let c = 0; c < cols; c++) {
      for (let k = 0; k < n; k++) {
        const k2 = (k + 1) % n;
        pushQuad(outerGrid[c]![k]!, outerGrid[c]![k2]!, outerGrid[c + 1]![k2]!, outerGrid[c + 1]![k]!);
      }
    }

    // 碗：椭圆 → 内孔，沿法线反向推深度
    const bowl: number[][] = [];
    for (let r = 0; r <= rings; r++) {
      const t = r / rings;
      const drop = depthAt(hole.depth, t);
      if (drop > minDepth) minDepth = drop;
      const row: number[] = [];
      for (let k = 0; k < n; k++) {
        const [eu, ev] = ellipseUv(k);
        const [iu, iv] = innerUv(k);
        const u = eu + (iu - eu) * t;
        const v = ev + (iv - ev) * t;
        const sample = spec.map(u, v);
        const point: ParamPoint = [
          sample.point[0] - sample.normal[0] * drop,
          sample.point[1] - sample.normal[1] * drop,
          sample.point[2] - sample.normal[2] * drop,
        ];
        row.push(addVertex(point, u, v));
      }
      bowl.push(row);
    }
    for (let r = 0; r < rings; r++) {
      for (let k = 0; k < n; k++) {
        const k2 = (k + 1) % n;
        pushQuad(bowl[r]![k]!, bowl[r]![k2]!, bowl[r + 1]![k2]!, bowl[r + 1]![k]!);
      }
    }
    holeBoundaryEdges += n;
  }

  // ── 朝向：以第一个三角形为准，和映射法线同向 ──
  const probeA = positions.slice(0, 3) as [number, number, number];
  const probeB = positions.slice(3, 6) as [number, number, number];
  const probeC = positions.slice(6, 9) as [number, number, number];
  const ex = probeB[0] - probeA[0];
  const ey = probeB[1] - probeA[1];
  const ez = probeB[2] - probeA[2];
  const fx = probeC[0] - probeA[0];
  const fy = probeC[1] - probeA[1];
  const fz = probeC[2] - probeA[2];
  const gx = ey * fz - ez * fy;
  const gy = ez * fx - ex * fz;
  const gz = ex * fy - ey * fx;
  const mapNormal = spec.map(uvs[0]!, uvs[1]!).normal;
  const flip = gx * mapNormal[0] + gy * mapNormal[1] + gz * mapNormal[2] < 0;
  if (flip) {
    for (let i = 0; i < indices.length; i += 3) {
      const tmp = indices[i + 1]!;
      indices[i + 1] = indices[i + 2]!;
      indices[i + 2] = tmp;
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();
  declareSurfaceFaces(geometry, faces);

  // ── 统计 ──
  const edgeUse = new Map<string, number>();
  for (let i = 0; i < indices.length; i += 3) {
    const tri = [indices[i]!, indices[i + 1]!, indices[i + 2]!];
    for (let e = 0; e < 3; e++) {
      const a = tri[e]!;
      const b = tri[(e + 1) % 3]!;
      const key = a < b ? `${a}:${b}` : `${b}:${a}`;
      edgeUse.set(key, (edgeUse.get(key) ?? 0) + 1);
    }
  }
  let openBoundaryEdges = 0;
  let nonManifoldEdges = 0;
  for (const count of edgeUse.values()) {
    if (count === 1) openBoundaryEdges++;
    else if (count > 2) nonManifoldEdges++;
  }

  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();

  return {
    geometry,
    stats: {
      vertexCount: positions.length / 3,
      triangleCount: indices.length / 3,
      quadCount: indices.length / 6,
      cellCount,
      holeCount: holes.length,
      holeBoundaryEdges,
      openBoundaryEdges,
      nonManifoldEdges,
      minDepth,
    },
  };
}
