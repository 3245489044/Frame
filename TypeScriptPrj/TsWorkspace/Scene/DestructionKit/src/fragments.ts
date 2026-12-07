import { cellRef, vec3, type AabbM, type CellRef, type Vec3 } from './types.js';

export interface FragmentCluster {
  readonly cells: readonly CellRef[];
  readonly min: CellRef;
  readonly max: CellRef;
  readonly cellCount: number;
  /** 相对质量：Σ 密度（密度=1 时即格数）。 */
  readonly mass: number;
  /** 局部米坐标下的质量中心。 */
  readonly centerM: Vec3;
  /** 局部米坐标下的包围盒。 */
  readonly boundsM: AabbM;
}

export interface ClusterOptions {
  readonly cellM: number;
  readonly originM: Vec3;
  readonly maxFragments: number;
  readonly densityOf?: (cell: CellRef) => number;
}

/**
 * 连通切块：把被挖掉的格按 6 邻接聚类，每簇 = 一个碎片刚体。
 * 簇数超过上限时，把尾部簇合并成一个（与 C# `FragmentPlan` 的尾部合并一致）。
 */
export function clusterize(cells: readonly CellRef[], options: ClusterOptions): FragmentCluster[] {
  const { maxFragments } = options;
  const densityOf = options.densityOf ?? (() => 1);
  if (cells.length === 0) return [];

  let minI = Infinity;
  let minJ = Infinity;
  let minK = Infinity;
  let maxI = -Infinity;
  let maxJ = -Infinity;
  let maxK = -Infinity;
  for (const c of cells) {
    if (c.i < minI) minI = c.i;
    if (c.j < minJ) minJ = c.j;
    if (c.k < minK) minK = c.k;
    if (c.i > maxI) maxI = c.i;
    if (c.j > maxJ) maxJ = c.j;
    if (c.k > maxK) maxK = c.k;
  }

  const nx = maxI - minI + 1;
  const ny = maxJ - minJ + 1;
  const nz = maxK - minK + 1;
  const stride = (i: number, j: number, k: number): number =>
    i - minI + (j - minJ) * nx + (k - minK) * nx * ny;

  const present = new Uint8Array(nx * ny * nz);
  for (const c of cells) present[stride(c.i, c.j, c.k)] = 1;

  const visited = new Uint8Array(present.length);
  const offsets: readonly [number, number, number][] = [
    [1, 0, 0],
    [-1, 0, 0],
    [0, 1, 0],
    [0, -1, 0],
    [0, 0, 1],
    [0, 0, -1],
  ];

  const clusters: FragmentCluster[] = [];
  for (let k = minK; k <= maxK; k++) {
    for (let j = minJ; j <= maxJ; j++) {
      for (let i = minI; i <= maxI; i++) {
        const start = stride(i, j, k);
        if (!present[start] || visited[start]) continue;

        const members: CellRef[] = [];
        const queue: CellRef[] = [cellRef(i, j, k)];
        visited[start] = 1;
        let head = 0;
        while (head < queue.length) {
          const c = queue[head++]!;
          members.push(c);
          for (const [di, dj, dk] of offsets) {
            const ni = c.i + di;
            const nj = c.j + dj;
            const nk = c.k + dk;
            if (ni < minI || ni > maxI || nj < minJ || nj > maxJ || nk < minK || nk > maxK) continue;
            const nid = stride(ni, nj, nk);
            if (!present[nid] || visited[nid]) continue;
            visited[nid] = 1;
            queue.push(cellRef(ni, nj, nk));
          }
        }
        clusters.push(buildCluster(members, options, densityOf));
      }
    }
  }

  if (clusters.length > maxFragments) {
    const keep = Math.max(0, maxFragments - 1);
    const mergedCells: CellRef[] = [];
    for (let index = keep; index < clusters.length; index++) {
      for (const c of clusters[index]!.cells) mergedCells.push(c);
    }
    const merged = buildCluster(mergedCells, options, densityOf);
    clusters.length = keep;
    clusters.push(merged);
  }

  // 统一按质量降序，便于上层按预算投放。
  clusters.sort((a, b) => b.mass - a.mass);
  return clusters;
}

function buildCluster(
  members: CellRef[],
  options: ClusterOptions,
  densityOf: (cell: CellRef) => number,
): FragmentCluster {
  let minI = Infinity;
  let minJ = Infinity;
  let minK = Infinity;
  let maxI = -Infinity;
  let maxJ = -Infinity;
  let maxK = -Infinity;
  let mass = 0;
  let sx = 0;
  let sy = 0;
  let sz = 0;
  const { cellM, originM } = options;
  for (const c of members) {
    if (c.i < minI) minI = c.i;
    if (c.j < minJ) minJ = c.j;
    if (c.k < minK) minK = c.k;
    if (c.i > maxI) maxI = c.i;
    if (c.j > maxJ) maxJ = c.j;
    if (c.k > maxK) maxK = c.k;
    const density = densityOf(c);
    mass += density;
    const cx = originM.x + (c.i + 0.5) * cellM;
    const cy = originM.y + (c.j + 0.5) * cellM;
    const cz = originM.z + (c.k + 0.5) * cellM;
    sx += cx * density;
    sy += cy * density;
    sz += cz * density;
  }
  const weight = mass > 0 ? mass : members.length;
  return {
    cells: members,
    min: cellRef(minI, minJ, minK),
    max: cellRef(maxI, maxJ, maxK),
    cellCount: members.length,
    mass,
    centerM: vec3(sx / weight, sy / weight, sz / weight),
    boundsM: {
      min: vec3(originM.x + minI * cellM, originM.y + minJ * cellM, originM.z + minK * cellM),
      max: vec3(originM.x + (maxI + 1) * cellM, originM.y + (maxJ + 1) * cellM, originM.z + (maxK + 1) * cellM),
    },
  };
}

/** 确定性 PRNG（mulberry32）：碎片与切块只用它，杜绝 Math.random。 */
export function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/**
 * L0 程序化切块：对包围盒递归切最长轴，切面位置落在 [0.25, 0.75]，产 count 块。
 * 返回的盒体体积之和等于原盒体积（只做轴对齐切分，不做凸包）。
 */
export function sliceProceduralBoxes(box: AabbM, count: number, seed: number): AabbM[] {
  const wanted = Math.max(1, Math.floor(count));
  const random = mulberry32(seed);
  const boxes: AabbM[] = [box];

  while (boxes.length < wanted) {
    let targetIndex = 0;
    let targetVolume = -1;
    for (let index = 0; index < boxes.length; index++) {
      const b = boxes[index]!;
      const volume =
        (b.max.x - b.min.x) * (b.max.y - b.min.y) * (b.max.z - b.min.z);
      if (volume > targetVolume) {
        targetVolume = volume;
        targetIndex = index;
      }
    }
    const target = boxes[targetIndex]!;
    const extents = [target.max.x - target.min.x, target.max.y - target.min.y, target.max.z - target.min.z];
    let axis = 0;
    if (extents[1]! > extents[0]!) axis = 1;
    if (extents[2]! > extents[axis]!) axis = 2;
    if (extents[axis]! <= 1e-6) break;

    const t = 0.25 + random() * 0.5;
    const cut = target.min[axis === 0 ? 'x' : axis === 1 ? 'y' : 'z'] + extents[axis]! * t;
    let a: AabbM;
    let b: AabbM;
    if (axis === 0) {
      a = { min: target.min, max: vec3(cut, target.max.y, target.max.z) };
      b = { min: vec3(cut, target.min.y, target.min.z), max: target.max };
    } else if (axis === 1) {
      a = { min: target.min, max: vec3(target.max.x, cut, target.max.z) };
      b = { min: vec3(target.min.x, cut, target.min.z), max: target.max };
    } else {
      a = { min: target.min, max: vec3(target.max.x, target.max.y, cut) };
      b = { min: vec3(target.min.x, target.min.y, cut), max: target.max };
    }
    boxes.splice(targetIndex, 1, a, b);
  }
  return boxes;
}
