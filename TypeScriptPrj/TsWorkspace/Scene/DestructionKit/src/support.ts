import type { Island } from './island.js';
import type { CellRef } from './types.js';

/**
 * 支撑洪泛：从锚定格出发沿 6 邻接扩散，返回与锚定区断开的实心格（应转为刚体）。
 * 默认锚定 = 岛底行（j=0），墙体/角楼由调用方传入自定义锚定（如与地面相连的格）。
 */
export function findUnsupported(
  island: Island,
  anchor?: (i: number, j: number, k: number) => boolean,
): CellRef[] {
  const [nx, ny, nz] = island.size;
  const total = nx * ny * nz;
  const reached = new Uint8Array(total);
  const queue: number[] = [];
  const isAnchor = anchor ?? ((_i: number, j: number) => j === 0);

  const index = (i: number, j: number, k: number): number => i + j * nx + k * nx * ny;

  for (let k = 0; k < nz; k++) {
    for (let j = 0; j < ny; j++) {
      for (let i = 0; i < nx; i++) {
        if (!island.isSolid(i, j, k)) continue;
        if (!isAnchor(i, j, k)) continue;
        const id = index(i, j, k);
        reached[id] = 1;
        queue.push(id);
      }
    }
  }

  let head = 0;
  const offsets: readonly [number, number, number][] = [
    [1, 0, 0],
    [-1, 0, 0],
    [0, 1, 0],
    [0, -1, 0],
    [0, 0, 1],
    [0, 0, -1],
  ];
  while (head < queue.length) {
    const id = queue[head++]!;
    const i = id % nx;
    const j = Math.floor(id / nx) % ny;
    const k = Math.floor(id / (nx * ny));
    for (const [di, dj, dk] of offsets) {
      const ni = i + di;
      const nj = j + dj;
      const nk = k + dk;
      if (!island.inBounds(ni, nj, nk)) continue;
      const nid = index(ni, nj, nk);
      if (reached[nid]) continue;
      if (!island.isSolid(ni, nj, nk)) continue;
      reached[nid] = 1;
      queue.push(nid);
    }
  }

  const out: CellRef[] = [];
  for (let k = 0; k < nz; k++) {
    for (let j = 0; j < ny; j++) {
      for (let i = 0; i < nx; i++) {
        if (!island.isSolid(i, j, k)) continue;
        if (reached[index(i, j, k)]) continue;
        out.push({ i, j, k });
      }
    }
  }
  return out;
}
