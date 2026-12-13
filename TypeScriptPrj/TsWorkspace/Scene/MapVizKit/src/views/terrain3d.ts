/**
 * 纯地形示意 3D（MapVizKit，three 为 peer）。
 *
 * 只画连续高度场地形面 + 高程等高线，不放房间 / 墙 / 道具 / 角色等模型。
 * 数据来自中立 `TerrainField`（连续高度场）：地形面按网格顶点抬升，顶点色按高程分层；
 * 等高线用 Marching Squares 在相邻格之间插值得到，按高程上色。无贴图、无 GLB、无实体模型。
 */

import * as THREE from 'three';

import type { TerrainField } from '../contract/terrain.js';
import type { SchematicBounds } from './schematic3d.js';

/** 地形场景句柄：几何 / 材质所有权随 `dispose()` 回收。 */
export interface TerrainHandle {
  readonly group: THREE.Group;
  readonly bounds: SchematicBounds;
  dispose(): void;
}

/** Marching Squares 16 构型：每条线段由两条边围成，边编号 0=上 1=右 2=下 3=左。 */
const SQUARE_SEGMENTS: ReadonlyArray<readonly [number, number][]> = [
  [], // 0
  [[3, 0]], // 1
  [[0, 1]], // 2
  [[3, 1]], // 3
  [[1, 2]], // 4
  [[3, 0], [1, 2]], // 5
  [[0, 2]], // 6
  [[3, 2]], // 7
  [[2, 3]], // 8
  [[0, 2]], // 9
  [[2, 3], [0, 1]], // 10
  [[1, 2]], // 11
  [[3, 1]], // 12
  [[0, 1]], // 13
  [[3, 0]], // 14
  [], // 15 四角均高于等值线，格内无穿越段
];

/** 高程归一化 → 地形面顶点色（低：深青灰；高：暖沙）。 */
function terrainColor(t: number, out: THREE.Color): THREE.Color {
  const low = { r: 0.16, g: 0.21, b: 0.26 };
  const high = { r: 0.78, g: 0.69, b: 0.48 };
  out.setRGB(
    low.r + (high.r - low.r) * t,
    low.g + (high.g - low.g) * t,
    low.b + (high.b - low.b) * t,
  );
  return out;
}

/** 等高线颜色：按高程从冷青到暖黄分层。 */
function contourColor(t: number, out: THREE.Color): THREE.Color {
  const cold = { r: 0.45, g: 0.83, b: 1.0 };
  const warm = { r: 1.0, g: 0.82, b: 0.36 };
  out.setRGB(
    cold.r + (warm.r - cold.r) * t,
    cold.g + (warm.g - cold.g) * t,
    cold.b + (warm.b - cold.b) * t,
  );
  return out;
}

/** 由中立地形场构建地形面 + 等高线；调用方负责把 group 挂进自己的 scene。 */
export function buildTerrainContent(field: TerrainField): TerrainHandle {
  const { cell, x0, z0, nx, nz, heights } = field;
  const group = new THREE.Group();

  let minH = Infinity;
  let maxH = -Infinity;
  for (let k = 0; k < heights.length; k += 1) {
    const h = heights[k];
    if (h < minH) minH = h;
    if (h > maxH) maxH = h;
  }
  if (!Number.isFinite(minH)) {
    minH = 0;
    maxH = 3;
  }
  const relief = Math.max(0.5, maxH - minH);

  // ── 地形面：逐格顶点 + 三角面，顶点色按高程 ──
  const vertexCount = nx * nz;
  const positions = new Float32Array(vertexCount * 3);
  const colors = new Float32Array(vertexCount * 3);
  const color = new THREE.Color();

  for (let j = 0; j < nz; j += 1) {
    for (let i = 0; i < nx; i += 1) {
      const index = j * nx + i;
      const h = heights[index];
      positions[index * 3] = x0 + i * cell;
      positions[index * 3 + 1] = h;
      positions[index * 3 + 2] = z0 + j * cell;
      terrainColor((h - minH) / relief, color);
      colors[index * 3] = color.r;
      colors[index * 3 + 1] = color.g;
      colors[index * 3 + 2] = color.b;
    }
  }

  const indices: number[] = [];
  for (let j = 0; j < nz - 1; j += 1) {
    for (let i = 0; i < nx - 1; i += 1) {
      const a = j * nx + i;
      const b = a + 1;
      const d = a + nx;
      const c = d + 1;
      indices.push(a, d, b, b, d, c);
    }
  }

  const terrainGeo = new THREE.BufferGeometry();
  terrainGeo.setAttribute('position', new THREE.BufferAttribute(positions, 3));
  terrainGeo.setAttribute('color', new THREE.BufferAttribute(colors, 3));
  terrainGeo.setIndex(indices);
  terrainGeo.computeVertexNormals();

  const terrainMat = new THREE.MeshBasicMaterial({ vertexColors: true, side: THREE.DoubleSide });
  const terrainMesh = new THREE.Mesh(terrainGeo, terrainMat);
  group.add(terrainMesh);

  // ── 等高线：Marching Squares 插值，按高程上色 ──
  const linePositions: number[] = [];
  const lineColors: number[] = [];
  const levels: number[] = [];
  const step = relief / 10;
  for (let h = minH + step; h < maxH - step * 0.25; h += step) levels.push(h);

  const pt = (edge: number, i: number, j: number, level: number): [number, number, number] => {
    const h00 = heights[j * nx + i];
    const h10 = heights[j * nx + i + 1];
    const h11 = heights[(j + 1) * nx + i + 1];
    const h01 = heights[(j + 1) * nx + i];
    const y = level + 0.03;
    switch (edge) {
      case 0: {
        const t = (level - h00) / (h10 - h00 || 1e-6);
        return [x0 + i * cell + t * cell, y, z0 + j * cell];
      }
      case 1: {
        const t = (level - h10) / (h11 - h10 || 1e-6);
        return [x0 + (i + 1) * cell, y, z0 + j * cell + t * cell];
      }
      case 2: {
        const t = (level - h01) / (h11 - h01 || 1e-6);
        return [x0 + i * cell + t * cell, y, z0 + (j + 1) * cell];
      }
      default: {
        const t = (level - h00) / (h01 - h00 || 1e-6);
        return [x0 + i * cell, y, z0 + j * cell + t * cell];
      }
    }
  };

  for (const level of levels) {
    const t = (level - minH) / relief;
    contourColor(t, color);
    for (let j = 0; j < nz - 1; j += 1) {
      for (let i = 0; i < nx - 1; i += 1) {
        const h00 = heights[j * nx + i];
        const h10 = heights[j * nx + i + 1];
        const h11 = heights[(j + 1) * nx + i + 1];
        const h01 = heights[(j + 1) * nx + i];
        const code =
          (h00 > level ? 1 : 0) | (h10 > level ? 2 : 0) | (h11 > level ? 4 : 0) | (h01 > level ? 8 : 0);
        const segs = SQUARE_SEGMENTS[code];
        if (!segs) continue;
        for (const [edgeA, edgeB] of segs) {
          const pa = pt(edgeA, i, j, level);
          const pb = pt(edgeB, i, j, level);
          linePositions.push(...pa, ...pb);
          lineColors.push(color.r, color.g, color.b, color.r, color.g, color.b);
        }
      }
    }
  }

  if (linePositions.length > 0) {
    const lineGeo = new THREE.BufferGeometry();
    lineGeo.setAttribute('position', new THREE.Float32BufferAttribute(linePositions, 3));
    lineGeo.setAttribute('color', new THREE.Float32BufferAttribute(lineColors, 3));
    const lineMat = new THREE.LineBasicMaterial({ vertexColors: true, transparent: true, opacity: 0.9 });
    const contours = new THREE.LineSegments(lineGeo, lineMat);
    group.add(contours);
  }

  const bounds: SchematicBounds = {
    minX: x0,
    maxX: x0 + (nx - 1) * cell,
    minZ: z0,
    maxZ: z0 + (nz - 1) * cell,
    baseY: minH,
    height: relief,
  };

  return {
    group,
    bounds,
    dispose: () => {
      terrainGeo.dispose();
      terrainMat.dispose();
      group.children.forEach((child) => {
        if (child instanceof THREE.LineSegments) {
          child.geometry.dispose();
          (child.material as THREE.Material).dispose();
        }
      });
    },
  };
}
