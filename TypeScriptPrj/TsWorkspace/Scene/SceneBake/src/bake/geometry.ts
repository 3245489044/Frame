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
import { roundedBoxGeometry as roundedBoxSolid } from "scene-framework-three";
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

/** 圆角盒：委托给全仓唯一的 Minkowski 内核（scene-framework-three），本包不再保留第二份实现。 */
export function roundedBoxGeometry(options: RoundedBoxOptions): THREE.BufferGeometry {
  return roundedBoxSolid({
    width: options.width,
    height: options.height,
    depth: options.depth,
    radius: options.radius,
    segments: options.segments,
    bulge: options.bulge,
  });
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

/** 三角形的几何法线（未归一化→归一化）；退化面返回 null。 */
function faceNormalOf(
  position: THREE.BufferAttribute,
  a: number,
  b: number,
  c: number,
): [number, number, number] | null {
  const ax = position.getX(a);
  const ay = position.getY(a);
  const az = position.getZ(a);
  const ux = position.getX(b) - ax;
  const uy = position.getY(b) - ay;
  const uz = position.getZ(b) - az;
  const vx = position.getX(c) - ax;
  const vy = position.getY(c) - ay;
  const vz = position.getZ(c) - az;
  const nx = uy * vz - uz * vy;
  const ny = uz * vx - ux * vz;
  const nz = ux * vy - uy * vx;
  const length = Math.hypot(nx, ny, nz);
  if (!(length > 1e-12)) return null;
  return [nx / length, ny / length, nz / length];
}

/**
 * 朝向归一：保证「绕序（glTF 的正面定义）与顶点法线同向」这一条 glTF 硬约束。
 *
 * 早先的实现只看有向体积：体积为负就把**索引和法线一起**翻。这个规则对「法线由绕序
 * 推出来的网格」（`computeVertexNormals`）是对的，但对**解析法线**的网格（ellipsoid 的
 * 椭球法线、sweep 的管壁法线）是错的——它们的法线本来就朝外，只是绕序反了；一起翻的
 * 结果是绕序正了、法线朝里，两者永远互相顶着：
 *
 * - 预览器用 |N·L| 着色、不做背面剔除，所以这条错误在预览里完全看不出来；
 * - 引擎里只要有背面剔除，椭球类件（头、眼、耳、肩球、手掌、肘垫）就会整片消失或露内壁，
 *   法线朝里还会让 PBR 光照整个反掉。
 *
 * 现规则：**有法线时以法线为准**，逐三角把绕序对齐到法线上（只改绕序，不动法线，不改
 * 拓扑——翻一个三角只是 a,b,c → a,c,b，边集合不变）；没有法线时才退回有向体积法。
 *
 * 逐三角而不是逐网格：sweep 的管壁与端盖本来就是两套绕序（实测管壁反向、端盖正向），
 * 整网格翻只会把错误从管壁挪到端盖。
 */
export function ensureOutward(geometry: THREE.BufferGeometry): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  const index = geometry.getIndex();
  if (!index) return;

  const normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  if (normal && normal.count === position.count) {
    let flippedCount = 0;
    for (let i = 0; i < index.count; i += 3) {
      const a = index.getX(i);
      const b = index.getX(i + 1);
      const c = index.getX(i + 2);
      const face = faceNormalOf(position, a, b, c);
      if (!face) continue;
      // 三个顶点的法线求和当方向（个别顶点法线异常时不至于一票否决）。
      const nx = normal.getX(a) + normal.getX(b) + normal.getX(c);
      const ny = normal.getY(a) + normal.getY(b) + normal.getY(c);
      const nz = normal.getZ(a) + normal.getZ(b) + normal.getZ(c);
      if (nx * face[0] + ny * face[1] + nz * face[2] >= 0) continue;
      index.setX(i + 1, c);
      index.setX(i + 2, b);
      flippedCount += 1;
    }
    if (flippedCount > 0) index.needsUpdate = true;
    return;
  }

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
  // 闭合母线判定要放在两条细分路径之前：无论走自适应还是历史 refine 倍数，
  // 首末点重合的母线（管壁/环形剖面）都必须去掉重复末站并交给 wrapRow 收口。
  const closed = baseProfile.length >= 3 && closedProfile(baseProfile);
  let refinement: ReturnType<typeof planRefinement> | undefined;
  let refinedPoints: number[][];
  let closedRing = false;
  if (options.adaptive) {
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
    if (closed) {
      // 同上：不 pop 就会留下一条首尾重合的零面积环带，且末站的极点顶点无人引用。
      refinedPoints.pop();
      closedRing = true;
    }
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

/**
 * 截面轮廓（section outline）：把「椭圆截面」升级成可描述的轮廓。
 *
 * 为什么需要：`[rx, ry]` 两个自由度只够做法兰盘。人的躯干截面是「胸前面圆、背后较平、
 * 侧向收」，肩胛、下颌、靴筒都是「方中带圆」。这些形状的差异不在半径大小，在**轮廓形状**。
 *
 * 三个参数各管一件事，全部作用在截面平面内，不改脊线：
 * - `power`：超椭圆指数。2 = 椭圆（默认）；2.4–3.2 是「方中带圆」的正区；越大越接近圆角矩形。
 * - `front` / `back`：沿 `ref` 方向正/负侧的半径倍数，做前后不对称（胸挺背平）。
 *   按 `(1+t)/2` 在两侧之间平滑混合（`t` 是截面径向与 `ref` 的夹角余弦），所以侧面不会留一道硬折痕。
 * - `ref`：判定「前」的世界轴，默认 `+z`（角色面朝 +Z 时的胸前方向）。与脊线朝向无关，
 *   竖直脊线、斜脊线、回头脊线都用同一个「前」。
 *
 * 默认值（power 2 / front 1 / back 1）走**历史代码路径**，逐位不变——这是这类内核改动
 * 能进管线的门槛，不能让所有既有资产的 `glbSha256` 漂移。
 */
export interface SectionOutline {
  readonly power: number;
  readonly front: number;
  readonly back: number;
  readonly ref: "+x" | "-x" | "+y" | "-y" | "+z" | "-z";
}

export const DEFAULT_SECTION: SectionOutline = { power: 2, front: 1, back: 1, ref: "+z" };

/** 是否是「椭圆、两侧同半径」的平凡截面：是则走历史路径。 */
export function isEllipseSection(section: SectionOutline | undefined): boolean {
  return section === undefined || (section.power === 2 && section.front === 1 && section.back === 1);
}

function sectionRefVector(ref: SectionOutline["ref"]): [number, number, number] {
  switch (ref) {
    case "+x":
      return [1, 0, 0];
    case "-x":
      return [-1, 0, 0];
    case "+y":
      return [0, 1, 0];
    case "-y":
      return [0, -1, 0];
    case "-z":
      return [0, 0, -1];
    default:
      return [0, 0, 1];
  }
}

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
  /**
   * 截面轮廓（超椭圆 + 前后不对称）。缺省 = 椭圆、两侧同半径，走历史路径逐位不变。
   * 见 `SectionOutline`。
   */
  readonly section?: SectionOutline;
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
  const section = options.section;
  const ellipseSection = isEllipseSection(section);
  const sectionPower = section ? section.power : 2;
  const sectionFront = section ? section.front : 1;
  const sectionBack = section ? section.back : 1;
  const sectionRef = sectionRefVector(section ? section.ref : "+z");

  /**
   * 截面平面内的径向向量（世界坐标，未加中心）。
   *
   * 超椭圆用参数式 `sign(c)·|c|^(2/n)`：`n = 2` 退化成圆，所以平凡情形可以与椭圆共用
   * 同一串数字（不必走 `Math.pow`，避免末位差异把历史资产的哈希带跑）。
   */
  const sectionRadial = (index: number, angle: number, out: number[]): void => {
    const [rx, ry] = stationRadii[index];
    const normalAxis = rxAxes[index];
    const binormalAxis = ryAxes[index];
    const cos = Math.cos(angle);
    const sin = Math.sin(angle);
    let u = cos;
    let v = sin;
    if (sectionPower !== 2) {
      const exponent = 2 / sectionPower;
      u = Math.sign(cos) * Math.pow(Math.abs(cos), exponent);
      v = Math.sign(sin) * Math.pow(Math.abs(sin), exponent);
    }
    let dx = normalAxis.x * rx * u + binormalAxis.x * ry * v;
    let dy = normalAxis.y * rx * u + binormalAxis.y * ry * v;
    let dz = normalAxis.z * rx * u + binormalAxis.z * ry * v;
    if (sectionFront !== 1 || sectionBack !== 1) {
      const length = Math.hypot(dx, dy, dz) || 1;
      const t = Math.max(
        -1,
        Math.min(1, (dx * sectionRef[0] + dy * sectionRef[1] + dz * sectionRef[2]) / length),
      );
      const scale = 0.5 * (1 + t) * sectionFront + 0.5 * (1 - t) * sectionBack;
      dx *= scale;
      dy *= scale;
      dz *= scale;
    }
    out[0] = dx;
    out[1] = dy;
    out[2] = dz;
  };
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
      if (!ellipseSection) {
        // 轮廓截面：点由 `sectionRadial` 给出，法线用「脊线切向 × 截面切向」的数值叉积，
        // 因为它对超椭圆与前后缩放都成立（解析式要按 n 与缩放分段写，容易写错符号）。
        const radial: number[] = [0, 0, 0];
        sectionRadial(i, angle, radial);
        positions.push(
          center.x + radial[0]!,
          flatY === null ? center.y + radial[1]! : flatY,
          center.z + radial[2]!,
        );
        const step = 1e-3;
        const before: number[] = [0, 0, 0];
        const after: number[] = [0, 0, 0];
        sectionRadial(i, angle - step, before);
        sectionRadial(i, angle + step, after);
        const dxd = after[0]! - before[0]!;
        const dyd = after[1]! - before[1]!;
        const dzd = after[2]! - before[2]!;
        const tangent = tangents[i];
        let nx = tangent.y * dzd - tangent.z * dyd;
        let ny = tangent.z * dxd - tangent.x * dzd;
        let nz = tangent.x * dyd - tangent.y * dxd;
        // 外向：法线与径向同侧。环序由 ensureOutward 兜底，但法线方向不归它管。
        if (nx * radial[0]! + ny * radial[1]! + nz * radial[2]! < 0) {
          nx = -nx;
          ny = -ny;
          nz = -nz;
        }
        const length = Math.hypot(nx, ny, nz) || 1;
        normals.push(nx / length, ny / length, nz / length);
        uvs.push(j / sides, runLength === 0 ? 0 : lengths[i] / runLength);
        continue;
      }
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
      if (!ellipseSection) {
        const radial: number[] = [0, 0, 0];
        sectionRadial(stationIndex, angle, radial);
        positions.push(
          center.x + radial[0]!,
          flatY === null ? center.y + radial[1]! : flatY,
          center.z + radial[2]!,
        );
      } else {
        positions.push(
          center.x + normalAxis.x * rx * Math.cos(angle) + binormalAxis.x * ry * Math.sin(angle),
          flatY === null ? center.y + normalAxis.y * rx * Math.cos(angle) + binormalAxis.y * ry * Math.sin(angle) : flatY,
          center.z + normalAxis.z * rx * Math.cos(angle) + binormalAxis.z * ry * Math.sin(angle),
        );
      }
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
