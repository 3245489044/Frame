/**
 * 平滑曲面原语（「3A 基线」的几何地基）。
 *
 * 低模观感的根因不在三角数，而在**曲面被拆成平直大面**：90° 硬棱 + 平法线，
 * 斜视下每个面都一块一块。真实道具的棱边是机加工圆角，光照在圆角上连续过渡。
 *
 * 这里给两个原语：
 *   roundedBoxGeometry      圆角盒（6 面 + 12 棱条 + 8 角块，解析法线，接缝连续）
 *   roundedCylinderGeometry 带端部圆角的圆柱（旋转剖面，平滑法线）
 *
 * 法线一律来自解析式（轴向 / 圆弧 / 球面法向），不是「先建面再平均」——
 * 所以接缝两侧法线完全相同，不需要焊接也不会出现硬缝。
 */

import * as THREE from "three";
import { planRefinement, planSectionRefinement, resampleSegments } from "scene-framework";
import { SceneBakeError } from "../errors.js";

const HALF_PI = Math.PI / 2;

export interface RoundedBoxOptions {
  readonly width: number;
  readonly height: number;
  readonly depth: number;
  /** 圆角半径（米）。0 = 直角盒。 */
  readonly radius: number;
  /** 棱条 / 角块的弧度细分，1–8。越大越圆、越贵。 */
  readonly segments: number;
  /** 主面外凸量（米）：让大平面轻微鼓起，像被内容物顶起的面板。0 = 纯平。 */
  readonly bulge?: number;
}

type Triple = [number, number, number];

function boxUv(px: number, py: number, pz: number, nx: number, ny: number, nz: number, hx: number, hy: number, hz: number): [number, number] {
  const ax = Math.abs(nx);
  const ay = Math.abs(ny);
  const az = Math.abs(nz);
  if (ax >= ay && ax >= az) return [(pz + hz) / (2 * hz || 1), (py + hy) / (2 * hy || 1)];
  if (ay >= az) return [(px + hx) / (2 * hx || 1), (pz + hz) / (2 * hz || 1)];
  return [(px + hx) / (2 * hx || 1), (py + hy) / (2 * hy || 1)];
}

/** 圆角盒：Minkowski 和（内盒 ⊕ 球）的显式拼装。三角数 ≈ 12 + 24s + 16s²。 */
export function roundedBoxGeometry(options: RoundedBoxOptions): THREE.BufferGeometry {
  const { width, height, depth } = options;
  const hx = width / 2;
  const hy = height / 2;
  const hz = depth / 2;
  const limit = Math.min(width, height, depth) * 0.45;
  const radius = Math.max(0, Math.min(options.radius, limit));
  const segments = Math.max(1, Math.min(Math.round(options.segments), 8));

  if (radius <= 1e-9) return new THREE.BoxGeometry(width, height, depth);

  // 内盒半尺寸：球心所在的收缩盒。
  const inner: Triple = [hx - radius, hy - radius, hz - radius];
  const bulge = Math.max(0, Math.min(options.bulge ?? 0, Math.min(width, height, depth) * 0.08));

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];

  const patch = (
    nu: number,
    nv: number,
    sample: (u: number, v: number) => { p: Triple; n: Triple },
    numeric = false,
  ) => {
    const base = positions.length / 3;
    for (let j = 0; j <= nv; j++) {
      for (let i = 0; i <= nu; i++) {
        const { p, n } = sample(i / nu, j / nv);
        let finalNormal: Triple = n;
        if (numeric) {
          // 数值法线：曲面上取两条切线做叉积，方向由解析法线纠正。
          const du = 1 / Math.max(nu * 8, 64);
          const dv = 1 / Math.max(nv * 8, 64);
          const u1 = Math.min(1, i / nu + du);
          const v1 = Math.min(1, j / nv + dv);
          const pa = sample(i / nu, j / nv).p;
          const pu = sample(u1, j / nv).p;
          const pv = sample(i / nu, v1).p;
          const t1: Triple = [pu[0] - pa[0], pu[1] - pa[1], pu[2] - pa[2]];
          const t2: Triple = [pv[0] - pa[0], pv[1] - pa[1], pv[2] - pa[2]];
          const c: Triple = [
            t1[1] * t2[2] - t1[2] * t2[1],
            t1[2] * t2[0] - t1[0] * t2[2],
            t1[0] * t2[1] - t1[1] * t2[0],
          ];
          const length = Math.hypot(c[0], c[1], c[2]) || 1;
          const unit: Triple = [c[0] / length, c[1] / length, c[2] / length];
          finalNormal = unit[0] * n[0] + unit[1] * n[1] + unit[2] * n[2] >= 0 ? unit : [-unit[0], -unit[1], -unit[2]];
        }
        positions.push(p[0], p[1], p[2]);
        normals.push(finalNormal[0], finalNormal[1], finalNormal[2]);
        const uv = boxUv(p[0], p[1], p[2], finalNormal[0], finalNormal[1], finalNormal[2], hx, hy, hz);
        uvs.push(uv[0], uv[1]);
      }
    }
    for (let j = 0; j < nv; j++) {
      for (let i = 0; i < nu; i++) {
        const a = base + j * (nu + 1) + i;
        const b = a + 1;
        const c = a + (nu + 1);
        const d = c + 1;
        indices.push(a, b, d, a, d, c);
      }
    }
  };

  // 主面的外凸：sin² 使边界处位移与斜率都为 0，接缝不会出现折痕。
  const dome = (u: number, v: number) => bulge * Math.sin(Math.PI * u) ** 2 * Math.sin(Math.PI * v) ** 2;
  const faceCells = bulge > 1e-9 ? Math.max(2, Math.min(segments, 4)) : 1;

  // 6 个面：无外凸时 1 格足够（解析法线恒定）；有外凸时细分并用数值法线。
  for (const sx of [-1, 1]) {
    patch(faceCells, faceCells, (u, v) => {
      const d = dome(u, v);
      return {
        p: [sx * (hx + d), -inner[1] + 2 * inner[1] * v, -inner[2] + 2 * inner[2] * u],
        n: [sx, 0, 0],
      };
    }, bulge > 1e-9);
  }
  for (const sy of [-1, 1]) {
    patch(faceCells, faceCells, (u, v) => {
      const d = dome(u, v);
      return {
        p: [-inner[0] + 2 * inner[0] * u, sy * (hy + d), -inner[2] + 2 * inner[2] * v],
        n: [0, sy, 0],
      };
    }, bulge > 1e-9);
  }
  for (const sz of [-1, 1]) {
    patch(faceCells, faceCells, (u, v) => {
      const d = dome(u, v);
      return {
        p: [-inner[0] + 2 * inner[0] * u, -inner[1] + 2 * inner[1] * v, sz * (hz + d)],
        n: [0, 0, sz],
      };
    }, bulge > 1e-9);
  }

  // 12 条棱条：绕某轴的 90° 圆弧 × 一条直线段。
  for (const axis of [0, 1, 2] as const) {
    const pa = (axis + 1) % 3;
    const pb = (axis + 2) % 3;
    for (const sa of [-1, 1]) {
      for (const sb of [-1, 1]) {
        patch(segments, 1, (u, v) => {
          const t = u * HALF_PI;
          const ca = Math.cos(t);
          const sbv = Math.sin(t);
          const p: Triple = [0, 0, 0];
          const n: Triple = [0, 0, 0];
          p[pa] = sa * (inner[pa] + radius * ca);
          p[pb] = sb * (inner[pb] + radius * sbv);
          p[axis] = -inner[axis] + 2 * inner[axis] * v;
          n[pa] = sa * ca;
          n[pb] = sb * sbv;
          n[axis] = 0;
          return { p, n };
        });
      }
    }
  }

  // 8 个角块：球面八分之一（θ 从 pa 轴转向 pb 轴，φ 抬向 axis 轴）。
  for (const sx of [-1, 1]) {
    for (const sy of [-1, 1]) {
      for (const sz of [-1, 1]) {
        patch(segments, segments, (u, v) => {
          const theta = u * HALF_PI;
          const phi = v * HALF_PI;
          const nx = sx * Math.cos(theta) * Math.cos(phi);
          const ny = sy * Math.sin(theta) * Math.cos(phi);
          const nz = sz * Math.sin(phi);
          return {
            p: [sx * inner[0] + radius * nx, sy * inner[1] + radius * ny, sz * inner[2] + radius * nz],
            n: [nx, ny, nz],
          };
        });
      }
    }
  }

  // 统一缠绕：凸体上三角形几何法线必须与解析法线同向。
  for (let i = 0; i < indices.length; i += 3) {
    const a = indices[i];
    const b = indices[i + 1];
    const c = indices[i + 2];
    const e1: Triple = [positions[b * 3] - positions[a * 3], positions[b * 3 + 1] - positions[a * 3 + 1], positions[b * 3 + 2] - positions[a * 3 + 2]];
    const e2: Triple = [positions[c * 3] - positions[a * 3], positions[c * 3 + 1] - positions[a * 3 + 1], positions[c * 3 + 2] - positions[a * 3 + 2]];
    const g: Triple = [
      e1[1] * e2[2] - e1[2] * e2[1],
      e1[2] * e2[0] - e1[0] * e2[2],
      e1[0] * e2[1] - e1[1] * e2[0],
    ];
    const sum: Triple = [
      normals[a * 3] + normals[b * 3] + normals[c * 3],
      normals[a * 3 + 1] + normals[b * 3 + 1] + normals[c * 3 + 1],
      normals[a * 3 + 2] + normals[b * 3 + 2] + normals[c * 3 + 2],
    ];
    if (g[0] * sum[0] + g[1] * sum[1] + g[2] * sum[2] < 0) {
      indices[i + 1] = c;
      indices[i + 2] = b;
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

export interface RoundedCylinderOptions {
  readonly radius: number;
  readonly height: number;
  readonly segments: number;
  /** 端部圆角半径（米）。0 = 直角切口。 */
  readonly fillet: number;
}

/** 带端部圆角的圆柱：沿 +Y，剖面用旋转（Lathe）生成，法线随剖面连续。 */
export function roundedCylinderGeometry(options: RoundedCylinderOptions): THREE.BufferGeometry {
  const radius = Math.max(1e-4, options.radius);
  const height = Math.max(1e-4, options.height);
  const segments = Math.max(3, Math.min(Math.round(options.segments), 64));
  const fillet = Math.max(0, Math.min(options.fillet, Math.min(radius, height / 2) * 0.9));

  if (fillet <= 1e-9) {
    return new THREE.CylinderGeometry(radius, radius, height, segments, 1, false);
  }

  const half = height / 2;
  const arcSteps = 3;
  const profile: THREE.Vector2[] = [new THREE.Vector2(0, -half)];
  for (let i = 0; i <= arcSteps; i++) {
    const angle = (i / arcSteps) * HALF_PI;
    profile.push(new THREE.Vector2(radius - fillet + fillet * Math.sin(angle), -half + fillet - fillet * Math.cos(angle)));
  }
  for (let i = 0; i <= arcSteps; i++) {
    const angle = (i / arcSteps) * HALF_PI;
    // 上端圆角：从侧壁 (r, h-f) 走到顶面 (r-f, h)，沿 +y 单调，Lathe 才不自交。
    profile.push(new THREE.Vector2(radius - fillet + fillet * Math.cos(angle), half - fillet + fillet * Math.sin(angle)));
  }
  profile.push(new THREE.Vector2(0, half));

  const geometry = new THREE.LatheGeometry(profile, segments);
  geometry.computeVertexNormals();
  return geometry;
}

// ─── 通用曲面原语（扫掠 / 旋转剖面 / 椭球）───────────────────────
//
// 这三种原语是「非盒状形体」的最小完备集：
//   sweep  → 脊线 + 椭圆截面（四肢、躯干、剑刃、发束都靠它）
//   lathe  → 任意剖面绕 Y 旋转（底座、裙摆、领口、灯罩）
//   ellipsoid → 头、肩、关节
// 法线一律解析求，接缝两侧同式子，所以不焊接也不会出硬缝；三角形缠绕用
// 「闭合网格有向体积」统一纠正（体积为负即整体翻面）。

// ─── 参数细分（脊线 / 母线重采样）──────────────────────────────
//
// 「细分」在本管线里做在**参数域**而不是三角网格上：把脊线/母线按 Catmull-Rom
// 重采样成更多控制站，曲面仍用同一个解析式生成。好处是细分后法线依然精确，
// 不会像 Loop/Catmull-Clark 那样把解析曲面换成逐顶点平均法线。
// 折角会被样条抹圆，这正是「每段都是直线」的积木感消失的原因。

function catmullRom(
  p0: number[],
  p1: number[],
  p2: number[],
  p3: number[],
  t: number,
): number[] {
  const t2 = t * t;
  const t3 = t2 * t;
  const out: number[] = [];
  for (let i = 0; i < p1.length; i++) {
    out.push(
      0.5 *
        (2 * p1[i] +
          (-p0[i] + p2[i]) * t +
          (2 * p0[i] - 5 * p1[i] + 4 * p2[i] - p3[i]) * t2 +
          (-p0[i] + 3 * p1[i] - 3 * p2[i] + p3[i]) * t3),
    );
  }
  return out;
}

/** 把折线按 `factor` 倍重采样（factor=1 原样返回）；端点做重复外插，首尾不动。 */
function resamplePolyline(points: readonly number[][], factor: number): number[][] {
  if (factor <= 1 || points.length < 2) return points.map((point) => [...point]);
  const count = points.length;
  const at = (index: number): number[] => points[Math.max(0, Math.min(count - 1, index))] as number[];
  const out: number[][] = [];
  for (let i = 0; i < count - 1; i++) {
    const p0 = at(i - 1);
    const p1 = at(i);
    const p2 = at(i + 1);
    const p3 = at(i + 2);
    for (let step = 0; step < factor; step++) {
      out.push(catmullRom(p0, p1, p2, p3, step / factor));
    }
  }
  out.push([...at(count - 1)]);
  return out;
}

/** 闭合/近闭合网格统一向外：有向体积为负就把每个三角形翻面并把法线取反。 */
export function ensureOutward(geometry: THREE.BufferGeometry): void {  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  const index = geometry.getIndex();
  if (!index) return;
  let volume = 0;
  for (let i = 0; i < index.count; i += 3) {
    const a = index.getX(i) * 3;
    const b = index.getX(i + 1) * 3;
    const c = index.getX(i + 2) * 3;
    const ax = position.getX(a / 3);
    const ay = position.getY(a / 3);
    const az = position.getZ(a / 3);
    const bx = position.getX(b / 3);
    const by = position.getY(b / 3);
    const bz = position.getZ(b / 3);
    const cx = position.getX(c / 3);
    const cy = position.getY(c / 3);
    const cz = position.getZ(c / 3);
    volume += ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx);
  }
  if (volume >= 0) return;
  const flipped: number[] = [];
  for (let i = 0; i < index.count; i += 3) {
    flipped.push(index.getX(i), index.getX(i + 2), index.getX(i + 1));
  }
  geometry.setIndex(flipped);
  const normal = geometry.getAttribute("normal") as THREE.BufferAttribute;
  for (let i = 0; i < normal.count; i++) {
    normal.setXYZ(i, -normal.getX(i), -normal.getY(i), -normal.getZ(i));
  }
  normal.needsUpdate = true;
}

export interface LatheOptions {
  /** 剖面点 `[半径, 高度]`，半径 ≥ 0；按数组顺序连接。 */
  readonly profile: readonly (readonly [number, number])[];
  /** 圆周分段。 */
  readonly segments: number;
  /** 母线细分倍数（1 = 原样；2–6 把折线抹成样条，曲面更连续）。 */
  readonly refine?: number;
  /** 起始方位角（度，0 指向 +Z）。默认 0。 */
  readonly arcStartDeg?: number;
  /** 方位角跨度（度）。< 360 时得到带两条侧边界的开壳（开襟、半裙、兜帽）；默认 360。 */
  readonly arcLengthDeg?: number;
  /** 剖面末点的起始方位角：与 `arcStartDeg` 线性插值，用于「上合下开」的开襟（开襟边随高度外扩）。 */
  readonly arcStartEndDeg?: number;
  /** 剖面末点的方位角跨度：与 `arcLengthDeg` 线性插值。 */
  readonly arcLengthEndDeg?: number;
  /**
   * 自适应母线细分：按母线转折角分配站数（平直段降站、折角段加密），
   * 取代均匀 `refine` 倍数；方案与三角数估算写入 `geometry.userData.refinement`。
   * 首末点重合的闭合母线走 `planSectionRefinement`（环闭合段参与转折角）。
   */
  readonly adaptive?: boolean;
  /**
   * 自适应母线站数预算（重采样后的总站数上限）。超限显式拒绝 `geometry/refine-budget`，
   * 不偷偷降档——降档会让「配方说加密了」与产品长得不一样。
   */
  readonly stationBudget?: number;
}

/**
 * 旋转体：逐站角度可变（上合下开的开襟），并且**把半径 0 的站点收成单个极点**。
 *
 * 为什么不用 `three` 的 LatheGeometry：
 * ① 它的方位区间是常量，做不出「上合下开」；
 * ② 剖面里的 `[0, h]` 会生成一圈自重合顶点——那些「三角」面积恒为 0，
 *    在退化判据下就是每人一个错误。极点收成一个顶点后，端面变成正常的三角扇。
 */
function revolveProfile(
  profile: readonly THREE.Vector2[],
  segments: number,
  startDeg: readonly [number, number],
  lengthDeg: readonly [number, number],
  wrapRow = false,
): THREE.BufferGeometry {
  const count = profile.length;
  const open = Math.abs(lengthDeg[0] - 360) > 1e-9 || Math.abs(lengthDeg[1] - 360) > 1e-9 ||
    Math.abs(startDeg[1] - startDeg[0]) > 1e-9;
  const columns = open ? segments + 1 : segments;
  const positions: number[] = [];
  const uvs: number[] = [];
  const rowIndex: number[] = [];
  const rowPole: boolean[] = [];

  for (let i = 0; i < count; i++) {
    const point = profile[i]!;
    // 闭合母线（wrapRow）的 V 是环上位置：分母是站数本身，首末站不重合。
    const denom = wrapRow ? count : count - 1;
    const f = denom > 0 ? i / denom : 0;
    const start = startDeg[0] + (startDeg[1] - startDeg[0]) * f;
    const length = lengthDeg[0] + (lengthDeg[1] - lengthDeg[0]) * f;
    rowIndex.push(positions.length / 3);
    const pole = point.x < 1e-6;
    rowPole.push(pole);
    if (pole) {
      positions.push(0, point.y, 0);
      uvs.push(0.5, f);
      continue;
    }
    for (let j = 0; j < columns; j++) {
      const t = j / segments;
      const angle = ((start + length * t) * Math.PI) / 180;
      positions.push(point.x * Math.sin(angle), point.y, point.x * Math.cos(angle));
      uvs.push(t, f);
    }
  }

  const indices: number[] = [];
  const ringIndex = (row: number, column: number): number => {
    const base = rowIndex[row]!;
    if (rowPole[row]) return base;
    return base + (open ? column : column % columns);
  };

  const rowPairs = wrapRow ? count : count - 1;
  for (let i = 0; i < rowPairs; i++) {
    const nextRow = wrapRow ? (i + 1) % count : i + 1;
    const upperPole = rowPole[i]!;
    const lowerPole = rowPole[nextRow]!;
    if (upperPole && lowerPole) continue;
    const quads = open ? segments : segments;
    for (let j = 0; j < quads; j++) {
      const next = open ? j + 1 : (j + 1) % columns;
      const a = ringIndex(i, j);
      const b = ringIndex(i, next);
      const c = ringIndex(nextRow, j);
      const d = ringIndex(nextRow, next);
      if (upperPole) {
        indices.push(a, c, d);
        continue;
      }
      if (lowerPole) {
        indices.push(a, b, c);
        continue;
      }
      indices.push(a, c, d);
      indices.push(a, d, b);
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();
  ensureOutward(geometry);
  return geometry;
}

/** 任意剖面绕 +Y 旋转（Lathe）。剖面的折线即母线，法线随母线连续。 */
export function latheGeometry(options: LatheOptions): THREE.BufferGeometry {
  if (options.profile.length < 2) {
    throw new Error("lathe 剖面至少需要 2 个点");
  }
  const baseProfile = options.profile.map((point) => [point[0], point[1]] as [number, number]);
  const segments = Math.max(3, Math.min(Math.round(options.segments), 128));

  // 母线加密：自适应按转折角分配站数（折角段加密），均匀路径保持历史 `refine` 倍数。
  // 首末点重合的母线是一条闭合环（管壁剖面），闭合段也要参与转折角，否则收口处会留硬折。
  let refinement: ReturnType<typeof planRefinement> | undefined;
  let refinedPoints: number[][];
  let closedRing = false;
  if (options.adaptive) {
    const closed = baseProfile.length >= 3 && closedProfile(baseProfile);
    refinement = closed
      ? planSectionRefinement(baseProfile, { sides: segments, baseStations: 1, maxStations: 4 })
      : planRefinement(baseProfile, { sides: segments, baseStations: 1, maxStations: 4 });
    if (options.stationBudget !== undefined && refinement.totalStations > options.stationBudget) {
      throw new SceneBakeError(
        "geometry/refine-budget",
        `母线自适应细分需要 ${refinement.totalStations} 站，超过预算 ${options.stationBudget}（降 base/max 或放宽预算）`,
        { totalStations: refinement.totalStations, budget: options.stationBudget },
      );
    }
    refinedPoints = resampleSegments(baseProfile, refinement.perSegment);
    if (closed) {
      // 闭合母线：最后一段已经回到起点，重采样出来的末站与首站重合。
      // 去掉重复站并把环首尾接上（revolveProfile.wrapRow），否则会多出一圈零面积环带。
      refinedPoints.pop();
      closedRing = true;
    }
  } else {
    refinedPoints = resamplePolyline(baseProfile, options.refine ?? 1);
  }

  const profile = refinedPoints.map((point) => new THREE.Vector2(Math.max(0, point[0] as number), point[1] as number));
  const arcLength = options.arcLengthDeg ?? 360;
  const arcStart = options.arcStartDeg ?? 0;
  const arcLengthEnd = options.arcLengthEndDeg ?? arcLength;
  const arcStartEnd = options.arcStartEndDeg ?? arcStart;
  for (const length of [arcLength, arcLengthEnd]) {
    if (!(length > 0 && length <= 360)) {
      throw new Error("lathe.arcLengthDeg / arcLengthEndDeg 必须在 (0, 360] 内");
    }
  }
  const geometry = revolveProfile(profile, segments, [arcStart, arcStartEnd], [arcLength, arcLengthEnd], closedRing);
  if (refinement) geometry.userData["refinement"] = refinement;
  return geometry;
}

/** 闭合母线判定（首末点在 1e-9 内重合）：管壁/环形剖面的常见写法。 */
function closedProfile(points: readonly (readonly number[])[]): boolean {
  const first = points[0]!;
  const last = points[points.length - 1]!;
  return Math.abs(first[0]! - last[0]!) <= 1e-9 && Math.abs(first[1]! - last[1]!) <= 1e-9;
}

/** 截面第二半径（`radii[1]`）的定向轴。 */
export type SweepWidthAxis = "auto" | "x" | "y" | "z";

export interface SweepOptions {
  /** 脊线控制点 `[x,y,z]`，至少 2 个；曲线按折线直接连（不插值）。 */
  readonly spine: readonly (readonly [number, number, number])[];
  /** 与脊线等长的截面半径 `[rx, ry]`。`widthAxis="auto"` 时 rx 沿法向、ry 沿副法向；
   *  显式指定宽度轴时 ry 沿该轴、rx 沿其垂直方向。 */
  readonly radii: readonly (readonly [number, number])[];
  /** 截面圆周分段。 */
  readonly sides: number;
  /** 脊线与半径的细分倍数（1 = 原样；2–6 把折线抹成样条，弯曲更连续）。 */
  readonly refine?: number;
  readonly capStart?: boolean;
  readonly capEnd?: boolean;
  /**
   * 截面第二半径 `radii[1]` 落在哪个世界轴上。
   * `"auto"`（默认）沿用平行移动标架，轴序会随脊线首切向翻转（同一种 `[rx,ry]` 写法
   * 在竖直脊线与斜脊线下含义相反）；显式声明后轴序固定，宽度不再需要试。
   */
  readonly widthAxis?: SweepWidthAxis;
  /**
   * 端点截面压平：首末两站的截面顶点强制落在该站脊线的 Y 高度上，
   * 保证"几何端点 = 脊线端点"。适合布片/发片这类薄片；管道类不要开（会切斜截面）。
   */
  readonly clampToSpine?: boolean;
  /**
   * 自适应细分：按脊线转折角分配站数（平直段降站、折角段加密），
   * 取代均匀 `refine` 倍数估算；方案与三角数估算写入 `geometry.userData.refinement`。
   */
  readonly adaptive?: boolean;
}

/** 沿脊线扫掠椭圆截面（平行移动坐标架，避免扭转）。 */
export function sweepGeometry(options: SweepOptions): THREE.BufferGeometry {
  if (options.spine.length < 2) throw new Error("sweep 脊线至少需要 2 个点");
  if (options.radii.length !== options.spine.length) throw new Error("sweep 半径数量必须与脊线点数一致");
  const sides = Math.max(3, Math.min(Math.round(options.sides), 64));

  // 参数域细分：脊线与半径同步重采样，二者站数必须保持一致。
  // 自适应模式按转折角方案逐段分配子步数（折角段加密、平直段降站），非均匀样条插值；
  // 非自适应走均匀 CR 倍数重采样（历史路径，字节口径不变）。
  const spinePoints = options.spine.map((point) => [point[0], point[1], point[2]]);
  const refinement = options.adaptive
    ? planRefinement(spinePoints, { sides, baseStations: 1, maxStations: 4 })
    : undefined;
  const segmentCount = Math.max(1, options.spine.length - 1);
  const targetStations = refinement?.totalStations ?? options.spine.length;
  const refine = Math.max(
    1,
    Math.min(
      Math.round(options.refine ?? 1),
      6,
      options.adaptive ? Math.max(1, Math.round((targetStations - 1) / segmentCount)) : 6,
    ),
  );

  let refinedSpine: number[][];
  let refinedRadii: number[][];
  if (refinement) {
    refinedSpine = resampleSegments(spinePoints, refinement.perSegment);
    refinedRadii = resampleSegments(
      options.radii.map((radii) => [radii[0], radii[1]]),
      refinement.perSegment,
    );
  } else {
    refinedSpine = resamplePolyline(spinePoints, refine);
    refinedRadii = resamplePolyline(
      options.radii.map((radii) => [radii[0], radii[1]]),
      refine,
    );
  }
  if (refinedSpine.length !== refinedRadii.length) throw new Error("sweep 细分后脊线与半径站数不一致");
  const stations = refinedSpine.length;

  const points = refinedSpine.map((point) => new THREE.Vector3(point[0], point[1], point[2]));
  const stationRadii: [number, number][] = refinedRadii.map((radii) => [
    Math.max(1e-4, radii[0]),
    Math.max(1e-4, radii[1]),
  ]);
  const tangents: THREE.Vector3[] = [];
  for (let i = 0; i < stations; i++) {
    const previous = points[Math.max(0, i - 1)];
    const next = points[Math.min(stations - 1, i + 1)];
    const tangent = new THREE.Vector3().subVectors(next, previous);
    if (tangent.lengthSq() < 1e-12) {
      tangents.push(tangents.length > 0 ? tangents[tangents.length - 1].clone() : new THREE.Vector3(0, 1, 0));
    } else {
      tangents.push(tangent.normalize());
    }
  }

  const frames: THREE.Vector3[] = [];
  {
    const up = Math.abs(tangents[0].y) < 0.9 ? new THREE.Vector3(0, 1, 0) : new THREE.Vector3(1, 0, 0);
    frames.push(new THREE.Vector3().crossVectors(up, tangents[0]).normalize());
  }
  for (let i = 1; i < stations; i++) {
    const quaternion = new THREE.Quaternion().setFromUnitVectors(tangents[i - 1], tangents[i]);
    const carried = frames[i - 1].clone().applyQuaternion(quaternion);
    carried.sub(tangents[i].clone().multiplyScalar(carried.dot(tangents[i])));
    if (carried.lengthSq() < 1e-10) {
      const up = Math.abs(tangents[i].y) < 0.9 ? new THREE.Vector3(0, 1, 0) : new THREE.Vector3(1, 0, 0);
      carried.copy(new THREE.Vector3().crossVectors(up, tangents[i]));
    }
    frames.push(carried.normalize());
  }

  // 截面基：auto 沿用平行移动标架（rx 沿法轴、ry 沿副法轴）；显式 widthAxis 时
  // 把 ry 钉在指定世界轴上、rx 取其垂直方向，轴序不再随首切向翻转。
  const widthAxisOption = options.widthAxis ?? "auto";
  const axisVector =
    widthAxisOption === "x"
      ? new THREE.Vector3(1, 0, 0)
      : widthAxisOption === "y"
        ? new THREE.Vector3(0, 1, 0)
        : widthAxisOption === "z"
          ? new THREE.Vector3(0, 0, 1)
          : null;
  const clampToSpine = options.clampToSpine === true;
  const rxAxes: THREE.Vector3[] = [];
  const ryAxes: THREE.Vector3[] = [];
  for (let i = 0; i < stations; i++) {
    if (!axisVector) {
      rxAxes.push(frames[i].clone());
      ryAxes.push(new THREE.Vector3().crossVectors(tangents[i], frames[i]).normalize());
      continue;
    }
    const width = axisVector
      .clone()
      .sub(tangents[i].clone().multiplyScalar(axisVector.dot(tangents[i])));
    if (width.lengthSq() < 1e-8) width.copy(frames[i]);
    if (width.lengthSq() < 1e-8) width.set(0, 0, 1);
    width.normalize();
    if (i > 0 && width.dot(ryAxes[i - 1]) < 0) width.negate();
    ryAxes.push(width);
    rxAxes.push(new THREE.Vector3().crossVectors(tangents[i], width).normalize());
  }

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  let runLength = 0;
  const lengths: number[] = [0];
  for (let i = 1; i < stations; i++) {
    runLength += points[i].distanceTo(points[i - 1]);
    lengths.push(runLength);
  }

  for (let i = 0; i < stations; i++) {
    const center = points[i];
    const normalAxis = rxAxes[i];
    const binormalAxis = ryAxes[i];
    const flatY = clampToSpine && (i === 0 || i === stations - 1) ? center.y : null;
    const [rx, ry] = stationRadii[i];
    for (let j = 0; j <= sides; j++) {
      const angle = (j / sides) * Math.PI * 2;
      const cos = Math.cos(angle);
      const sin = Math.sin(angle);
      positions.push(
        center.x + normalAxis.x * rx * cos + binormalAxis.x * ry * sin,
        flatY === null ? center.y + normalAxis.y * rx * cos + binormalAxis.y * ry * sin : flatY,
        center.z + normalAxis.z * rx * cos + binormalAxis.z * ry * sin,
      );
      const nx = normalAxis.x * (cos / Math.max(rx, 1e-6)) + binormalAxis.x * (sin / Math.max(ry, 1e-6));
      const ny = normalAxis.y * (cos / Math.max(rx, 1e-6)) + binormalAxis.y * (sin / Math.max(ry, 1e-6));
      const nz = normalAxis.z * (cos / Math.max(rx, 1e-6)) + binormalAxis.z * (sin / Math.max(ry, 1e-6));
      const length = Math.hypot(nx, ny, nz) || 1;
      normals.push(nx / length, ny / length, nz / length);
      uvs.push(j / sides, runLength === 0 ? 0 : lengths[i] / runLength);
    }
  }

  const indices: number[] = [];
  for (let i = 0; i < stations - 1; i++) {
    for (let j = 0; j < sides; j++) {
      const a = i * (sides + 1) + j;
      const b = a + 1;
      const c = a + sides + 1;
      const d = c + 1;
      indices.push(a, c, b, b, c, d);
    }
  }

  const pushCap = (stationIndex: number, flip: boolean): void => {
    const center = points[stationIndex];
    const normalAxis = rxAxes[stationIndex];
    const binormalAxis = ryAxes[stationIndex];
    const flatY = clampToSpine ? center.y : null;
    const [rx, ry] = stationRadii[stationIndex];
    const sign = flip ? -1 : 1;
    const base = positions.length / 3;
    positions.push(center.x, center.y, center.z);
    normals.push(tangents[stationIndex].x * sign, tangents[stationIndex].y * sign, tangents[stationIndex].z * sign);
    uvs.push(0.5, 0.5);
    for (let j = 0; j < sides; j++) {
      const angle = (j / sides) * Math.PI * 2;
      positions.push(
        center.x + normalAxis.x * rx * Math.cos(angle) + binormalAxis.x * ry * Math.sin(angle),
        flatY === null ? center.y + normalAxis.y * rx * Math.cos(angle) + binormalAxis.y * ry * Math.sin(angle) : flatY,
        center.z + normalAxis.z * rx * Math.cos(angle) + binormalAxis.z * ry * Math.sin(angle),
      );
      normals.push(tangents[stationIndex].x * sign, tangents[stationIndex].y * sign, tangents[stationIndex].z * sign);
      uvs.push(0.5 + 0.5 * Math.cos(angle), 0.5 + 0.5 * Math.sin(angle));
    }
    for (let j = 0; j < sides; j++) {
      const a = base + 1 + j;
      const b = base + 1 + ((j + 1) % sides);
      if (flip) indices.push(base, b, a);
      else indices.push(base, a, b);
    }
  };

  if (options.capStart !== false) pushCap(0, true);
  if (options.capEnd !== false) pushCap(stations - 1, false);

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  ensureOutward(geometry);
  if (refinement) {
    geometry.userData["refinement"] = {
      totalStations: refinement.totalStations,
      estimatedTriangles: refinement.estimatedTriangles,
      meanTurnAngle: refinement.meanTurnAngle,
      perSegment: [...refinement.perSegment],
    };
  }
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

export interface EllipsoidOptions {
  /** 三轴半径 `[rx, ry, rz]`。 */
  readonly radii: readonly [number, number, number];
  /** 经度分段。 */
  readonly segments: number;
  /** 纬度分段。 */
  readonly rings: number;
}

/** 椭球：UV 参数化 + 解析法线 `(x/rx², y/ry², z/rz²)`。
 *
 * 两极收成**单个顶点**：此前按 `rings+1` 圈铺，两极那一圈的全 `segments+1` 个顶点互相重合，
 * 扇面上的三角形面积恒为 0——每个椭球在退化判据里都会按「经度段数」扣分
 * （实际观测：头 168、骨盆 144、关节 96）。
 */
export function ellipsoidGeometry(options: EllipsoidOptions): THREE.BufferGeometry {
  const [rx, ry, rz] = options.radii.map((value) => Math.max(1e-4, value)) as [number, number, number];
  const segments = Math.max(6, Math.min(Math.round(options.segments), 128));
  const rings = Math.max(3, Math.min(Math.round(options.rings), 128));
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];

  // 北极
  positions.push(0, ry, 0);
  normals.push(0, 1, 0);
  uvs.push(0.5, 0);
  const rowStart: number[] = [];
  for (let iy = 1; iy < rings; iy++) {
    rowStart.push(positions.length / 3);
    const phi = (iy / rings) * Math.PI;
    const sinPhi = Math.sin(phi);
    const cosPhi = Math.cos(phi);
    for (let ix = 0; ix < segments; ix++) {
      const theta = (ix / segments) * Math.PI * 2;
      const x = sinPhi * Math.cos(theta) * rx;
      const y = cosPhi * ry;
      const z = sinPhi * Math.sin(theta) * rz;
      positions.push(x, y, z);
      const nx = x / (rx * rx);
      const ny = y / (ry * ry);
      const nz = z / (rz * rz);
      const length = Math.hypot(nx, ny, nz) || 1;
      normals.push(nx / length, ny / length, nz / length);
      uvs.push(ix / segments, iy / rings);
    }
  }
  // 南极
  const south = positions.length / 3;
  positions.push(0, -ry, 0);
  normals.push(0, -1, 0);
  uvs.push(0.5, 1);

  const indices: number[] = [];
  const firstRow = rowStart[0]!;
  for (let ix = 0; ix < segments; ix++) {
    const a = firstRow + ix;
    const b = firstRow + ((ix + 1) % segments);
    indices.push(0, a, b);
  }
  for (let row = 0; row < rowStart.length - 1; row++) {
    const upper = rowStart[row]!;
    const lower = rowStart[row + 1]!;
    for (let ix = 0; ix < segments; ix++) {
      const next = (ix + 1) % segments;
      indices.push(upper + ix, lower + ix, upper + next);
      indices.push(upper + next, lower + ix, lower + next);
    }
  }
  const lastRow = rowStart[rowStart.length - 1]!;
  for (let ix = 0; ix < segments; ix++) {
    const a = lastRow + ix;
    const b = lastRow + ((ix + 1) % segments);
    indices.push(south, b, a);
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  ensureOutward(geometry);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}
