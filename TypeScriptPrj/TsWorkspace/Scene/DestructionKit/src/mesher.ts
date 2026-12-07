import type { Vec3 } from './types.js';

export interface MeshInput {
  readonly size: readonly [number, number, number];
  readonly cellM: number;
  readonly originM: Vec3;
  readonly solid: (i: number, j: number, k: number) => boolean;
  readonly node: (i: number, j: number, k: number) => number;
  readonly colorOf: (node: number) => number;
  /** true：岛外视为实心，只生成「新暴露的表面」（开洞壳层用）。 */
  readonly boundarySolid?: boolean;
}

export interface MeshData {
  readonly positions: number[];
  readonly normals: number[];
  readonly colors: number[];
  readonly indices: number[];
  readonly quadCount: number;
}

/** sRGB 0xRRGGBB → 线性 rgb（three 顶点色按线性解释）。 */
function toLinear(hex: number): [number, number, number] {
  const convert = (v: number): number => (v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4));
  return [
    convert(((hex >> 16) & 0xff) / 255),
    convert(((hex >> 8) & 0xff) / 255),
    convert((hex & 0xff) / 255),
  ];
}

const AXES: readonly Vec3[] = [
  { x: 1, y: 0, z: 0 },
  { x: 0, y: 1, z: 0 },
  { x: 0, y: 0, z: 1 },
];

/**
 * 贪心网格：三轴 × 两向逐层做 2D 矩形合并，同材质才合并。
 * 输出 positions/normals/colors/indices（number[]），由上层转 TypedArray 上传。
 */
export function buildGreedyMesh(input: MeshInput): MeshData {
  const size = input.size;
  const cellM = input.cellM;
  const origin = input.originM;
  const boundarySolid = input.boundarySolid === true;

  const positions: number[] = [];
  const normals: number[] = [];
  const colors: number[] = [];
  const indices: number[] = [];
  let quadCount = 0;

  const inBounds = (i: number, j: number, k: number): boolean =>
    i >= 0 && i < size[0] && j >= 0 && j < size[1] && k >= 0 && k < size[2];

  const solidAt = (i: number, j: number, k: number): boolean => {
    if (!inBounds(i, j, k)) return boundarySolid;
    return input.solid(i, j, k);
  };

  const emitQuad = (
    axis: number,
    dir: number,
    layer: number,
    u0: number,
    v0: number,
    w: number,
    h: number,
    node: number,
  ): void => {
    const uAxis = (axis + 1) % 3;
    const vAxis = (axis + 2) % 3;
    const plane = (layer + (dir > 0 ? 1 : 0)) * cellM;
    const base = {
      x: origin.x + AXES[axis]!.x * plane,
      y: origin.y + AXES[axis]!.y * plane,
      z: origin.z + AXES[axis]!.z * plane,
    };
    const corner = (u: number, v: number): Vec3 => ({
      x: base.x + AXES[uAxis]!.x * (u * cellM) + AXES[vAxis]!.x * (v * cellM),
      y: base.y + AXES[uAxis]!.y * (u * cellM) + AXES[vAxis]!.y * (v * cellM),
      z: base.z + AXES[uAxis]!.z * (u * cellM) + AXES[vAxis]!.z * (v * cellM),
    });

    const p0 = corner(u0, v0);
    const p1 = corner(u0 + w, v0);
    const p2 = corner(u0 + w, v0 + h);
    const p3 = corner(u0, v0 + h);

    const n = AXES[axis]!;
    const desired = { x: n.x * dir, y: n.y * dir, z: n.z * dir };

    // 用叉积判定绕向：为负则反转顺序，保证正面朝外。
    const e1 = { x: p1.x - p0.x, y: p1.y - p0.y, z: p1.z - p0.z };
    const e2 = { x: p2.x - p0.x, y: p2.y - p0.y, z: p2.z - p0.z };
    const cross = {
      x: e1.y * e2.z - e1.z * e2.y,
      y: e1.z * e2.x - e1.x * e2.z,
      z: e1.x * e2.y - e1.y * e2.x,
    };
    const ccw = cross.x * desired.x + cross.y * desired.y + cross.z * desired.z >= 0;
    const quad = ccw ? [p0, p1, p2, p3] : [p0, p3, p2, p1];

    const rgb = toLinear(input.colorOf(node));
    const start = positions.length / 3;
    for (const p of quad) {
      positions.push(p.x, p.y, p.z);
      normals.push(desired.x, desired.y, desired.z);
      colors.push(rgb[0], rgb[1], rgb[2]);
    }
    indices.push(start, start + 1, start + 2, start, start + 2, start + 3);
    quadCount++;
  };

  for (let axis = 0; axis < 3; axis++) {
    const uAxis = (axis + 1) % 3;
    const vAxis = (axis + 2) % 3;
    const nu = size[uAxis]!;
    const nv = size[vAxis]!;
    const nl = size[axis]!;

    for (const dir of [1, -1]) {
      for (let layer = 0; layer < nl; layer++) {
        const mask = new Int32Array(nu * nv).fill(-1);

        for (let v = 0; v < nv; v++) {
          for (let u = 0; u < nu; u++) {
            const cell = [0, 0, 0];
            cell[axis] = layer;
            cell[uAxis] = u;
            cell[vAxis] = v;
            const i = cell[0]!;
            const j = cell[1]!;
            const k = cell[2]!;
            if (!solidAt(i, j, k)) continue;
            const neighbor = [i, j, k];
            neighbor[axis] = layer + dir;
            if (solidAt(neighbor[0]!, neighbor[1]!, neighbor[2]!)) continue;
            const node = input.node(i, j, k);
            if (node !== 0) mask[v * nu + u] = node;
          }
        }

        for (let v0 = 0; v0 < nv; v0++) {
          for (let u0 = 0; u0 < nu; u0++) {
            const node = mask[v0 * nu + u0]!;
            if (node < 0) continue;

            let w = 1;
            while (u0 + w < nu && mask[v0 * nu + u0 + w] === node) w++;

            let h = 1;
            grow: while (v0 + h < nv) {
              for (let x = 0; x < w; x++) {
                if (mask[(v0 + h) * nu + u0 + x] !== node) break grow;
              }
              h++;
            }

            for (let y = 0; y < h; y++) {
              for (let x = 0; x < w; x++) mask[(v0 + y) * nu + u0 + x] = -1;
            }
            emitQuad(axis, dir, layer, u0, v0, w, h, node);
          }
        }
      }
    }
  }

  return { positions, normals, colors, indices, quadCount };
}
