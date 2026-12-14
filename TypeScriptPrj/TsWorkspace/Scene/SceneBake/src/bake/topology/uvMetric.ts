/**
 * 米制 UV：把「参数域 UV」重标成「真实尺度的 UV」。
 *
 * ## 为什么需要这一层
 *
 * 各 kind 生成 UV 的方式天然是参数域：`lathe` 用 (方位角/360°, 剖面参数 t)，`sweep`
 * 用 (环绕参数, 脊线 t)，`panel` 用 (弧长参数, 高度 t)。它们都在 0..1 里均匀铺开，
 * 但同一个 0..1 在一条 3 m 长的袖子和一颗 1 cm 的铆钉上代表完全不同的真实长度。
 *
 * 后果有两个，都是「贴图一做就露」：
 *
 * 1. **跨件纹素密度不一致**：同一套布纹在大腿上是一格 8 cm、在袖口是一格 5 mm，
 *    看起来像两种布；
 * 2. **单件内 u/v 各向异性**：UV 把弧长与脊线长度都归一化到 1，一个又长又细的管子
 *    的三角在 UV 域里被横向压扁几十倍，纹素被拉成丝——门禁 `check/geom-uv-stretch`
 *    报的就是这件事（实测角色件有 73% 的三角超阈值）。
 *
 * ## 做法
 *
 * 逐三角用最小二乘解出 ∂P/∂u 与 ∂P/∂v 的长度，按面积加权求该网格的平均拉伸
 * `mu`、`mv`，然后
 *
 *     u' = u · metersPerTile / mu ，  v' = v · metersPerTile / mv
 *
 * 这样「UV 的 1 个单位 = `metersPerTile` 米」，且 u/v 两个方向等长——纹素是正方形、
 * 跨件密度一致。缩放是逐轴仿射，**不改变三角形状、不改变 u/v 的拓扑与接缝位置**，
 * 只改度量。
 *
 * 注意：UV 会超出 0..1（长件平铺几十次），这是预期行为——贴图必须走 REPEAT 环绕，
 * 与 `bakeMapPixels(..., wrapNormals = true)` 的前提一致。
 */

import type { BakedAsset, BakedMesh } from "../assemble/types.js";

export interface UvMetricOptions {
  /** 一个 UV 平铺周期代表的真实长度（米）。默认 0.5：512px 贴图 ≈ 1024 texel/m。 */
  readonly metersPerTile?: number;
  /** 单个网格的缩放上限，防止退化网格把 UV 放大到荒谬倍数。默认 200。 */
  readonly maxScale?: number;
}

export interface UvMetricMeshReport {
  readonly key: string;
  /** 平均 |∂P/∂u|（米 / UV 单位），缩放前。 */
  readonly stretchU: number;
  /** 平均 |∂P/∂v|（米 / UV 单位），缩放前。 */
  readonly stretchV: number;
  /** u / v 各向异性：越接近 1 越方正。 */
  readonly anisotropy: number;
  readonly scaleU: number;
  readonly scaleV: number;
}

export interface UvMetricReport {
  readonly schema: "scene-uv-metric/v1";
  readonly metersPerTile: number;
  readonly meshes: readonly UvMetricMeshReport[];
  /** 缩放后各向异性的面积加权平均（1 = 完美）。 */
  readonly meanAnisotropyAfter: number;
}

const DEFAULT_METERS_PER_TILE = 0.5;
const DEFAULT_MAX_SCALE = 200;

function measure(mesh: BakedMesh): { mu: number; mv: number; area: number } {
  const { positions, uvs, indices } = mesh;
  if (!uvs) return { mu: 1, mv: 1, area: 0 };

  let sumU = 0;
  let sumV = 0;
  let sumArea = 0;

  for (let i = 0; i < indices.length; i += 3) {
    const a = indices[i]!;
    const b = indices[i + 1]!;
    const c = indices[i + 2]!;

    const ax = positions[a * 3]!;
    const ay = positions[a * 3 + 1]!;
    const az = positions[a * 3 + 2]!;
    const e1x = positions[b * 3]! - ax;
    const e1y = positions[b * 3 + 1]! - ay;
    const e1z = positions[b * 3 + 2]! - az;
    const e2x = positions[c * 3]! - ax;
    const e2y = positions[c * 3 + 1]! - ay;
    const e2z = positions[c * 3 + 2]! - az;

    // 三角面积（3D）：面积加权，避免细碎三角主导统计。
    const cx = e1y * e2z - e1z * e2y;
    const cy = e1z * e2x - e1x * e2z;
    const cz = e1x * e2y - e1y * e2x;
    const area = 0.5 * Math.hypot(cx, cy, cz);
    if (!(area > 1e-14)) continue;

    // UV 空间的边向量。
    const du1 = uvs[b * 2]! - uvs[a * 2]!;
    const dv1 = uvs[b * 2 + 1]! - uvs[a * 2 + 1]!;
    const du2 = uvs[c * 2]! - uvs[a * 2]!;
    const dv2 = uvs[c * 2 + 1]! - uvs[a * 2 + 1]!;
    const det = du1 * dv2 - du2 * dv1;
    if (Math.abs(det) < 1e-16) continue;

    // 解 [e1 e2] 的线性组合：P(u,v) 的切向量。
    const invDet = 1 / det;
    const tux = (e1x * dv2 - e2x * dv1) * invDet;
    const tuy = (e1y * dv2 - e2y * dv1) * invDet;
    const tuz = (e1z * dv2 - e2z * dv1) * invDet;
    const tvx = (e2x * du1 - e1x * du2) * invDet;
    const tvy = (e2y * du1 - e1y * du2) * invDet;
    const tvz = (e2z * du1 - e1z * du2) * invDet;

    const lu = Math.hypot(tux, tuy, tuz);
    const lv = Math.hypot(tvx, tvy, tvz);
    if (!Number.isFinite(lu) || !Number.isFinite(lv)) continue;

    sumU += lu * area;
    sumV += lv * area;
    sumArea += area;
  }

  if (!(sumArea > 0)) return { mu: 1, mv: 1, area: 0 };
  return { mu: sumU / sumArea, mv: sumV / sumArea, area: sumArea };
}

/**
 * 把整份资产的 UV 重标为米制。返回新资产（`uvs` 是拷贝，原资产不被改写）。
 * 无 UV 的网格原样保留；mu/mv 退化的网格跳过（保留原 UV，并在报告里记 1）。
 */
export function applyMetricUv(asset: BakedAsset, options: UvMetricOptions = {}): { asset: BakedAsset; report: UvMetricReport } {
  const metersPerTile = options.metersPerTile ?? DEFAULT_METERS_PER_TILE;
  const maxScale = options.maxScale ?? DEFAULT_MAX_SCALE;
  const reports: UvMetricMeshReport[] = [];
  let weightedAfter = 0;
  let weightedArea = 0;

  const meshes = asset.meshes.map((mesh) => {
    if (!mesh.uvs) {
      reports.push({ key: mesh.key, stretchU: 1, stretchV: 1, anisotropy: 1, scaleU: 1, scaleV: 1 });
      return mesh;
    }
    const { mu, mv, area } = measure(mesh);
    const rawU = mu > 1e-12 ? metersPerTile / mu : 1;
    const rawV = mv > 1e-12 ? metersPerTile / mv : 1;
    const scaleU = Math.min(maxScale, Math.max(1 / maxScale, rawU));
    const scaleV = Math.min(maxScale, Math.max(1 / maxScale, rawV));

    const anisotropyBefore = mu > 1e-12 && mv > 1e-12 ? Math.max(mu / mv, mv / mu) : 1;
    // 缩放后两个方向的真实尺度都被拉到 metersPerTile，各向异性即为 1
    // （除非触到上限，此时按实际比例算）。
    const afterU = mu * scaleU;
    const afterV = mv * scaleV;
    const anisotropyAfter = afterU > 1e-12 && afterV > 1e-12 ? Math.max(afterU / afterV, afterV / afterU) : 1;
    weightedAfter += anisotropyAfter * area;
    weightedArea += area;

    const uvs = new Float32Array(mesh.uvs.length);
    for (let i = 0; i < uvs.length; i += 2) {
      uvs[i] = mesh.uvs[i]! * scaleU;
      uvs[i + 1] = mesh.uvs[i + 1]! * scaleV;
    }

    reports.push({
      key: mesh.key,
      stretchU: mu,
      stretchV: mv,
      anisotropy: anisotropyBefore,
      scaleU,
      scaleV,
    });
    return { ...mesh, uvs };
  });

  return {
    asset: { ...asset, meshes },
    report: {
      schema: "scene-uv-metric/v1",
      metersPerTile,
      meshes: reports,
      meanAnisotropyAfter: weightedArea > 0 ? weightedAfter / weightedArea : 1,
    },
  };
}
