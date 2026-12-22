/**
 * 旋转体（Lathe）：任意剖面绕 +Y 旋转。
 *
 * 收编自 `geometry.ts`。为什么不用 `three` 的 LatheGeometry：
 * ① 它的方位区间是常量，做不出「上合下开」；
 * ② 剖面里的 `[0, h]` 会生成一圈自重合顶点——那些「三角」面积恒为 0，
 *    在退化判据下就是每人一个错误。极点收成一个顶点后，端面变成正常的三角扇。
 */

import * as THREE from "three";
import { SceneBakeError } from "../../errors.js";
import {
  planRefinement,
  planSectionRefinement,
  resampleSegments,
  resamplePolyline,
} from "./resample.js";
import { buildArcAngleLut, buildChordAngleLut } from "./ringSpacing.js";
import { ensureOutward } from "./orientation.js";
import { declareSurfaceFaces } from "../topology/surfaceMesh.js";
import type { RingSpacing } from "./types.js";
import { sampleCurve } from "../formula/curve.js";
import { selectAdaptive } from "../math/tolerance.js";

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
  /**
   * 褶：沿方位角对**半径**做正弦加减（改轮廓，不是法向起伏）。
   *
   * 与旧路径的唯一差别是**何时施加**：以前是成壳后在网格上按 `uv.x` 缩放半径（`applyPleats`），
   * 生成期并不知道轮廓长什么样；现在在生成期求值，于是「一圈按弧长取点」才可能把褶算进去。
   */
  readonly pleats?: { readonly count: number; readonly depth: number };
  /**
   * 环上取点：`angle`（参数角）/ `arc`（弧长均分，按**含褶**的轮廓量）/ `chord`（弦长均分）。
   *
   * 纯圆截面本来就等距，所以这两档只有在「带褶」时才有区别：褶峰处的弧比褶谷长，
   * 按角度取点会在峰上稀、谷里密。弧长之后仍有残余是因为顶点连的是弦——褶峰处弦短于弧，
   * 112 段 / 16 褶只剩每周期 7 个顶点时实测 1.18×，`chord` 直接把目标换成弦长。
   */
  readonly ringSpacing?: RingSpacing;
  /**
   * 螺旋节距（米 / 每整圈沿 +Y 升高量）：>0 时旋转体变成螺旋（弹簧 / 螺纹环）。
   * 缺省 0 = 普通车削（字节不变）；仅改 y 偏移，三角拓扑与三角数口径不变（接缝不再焊合）。
   */
  readonly pitch?: number;
  /** 母线的曲高容限（米）：给出时不看 `refine` 倍数，按几何误差挑站（`stationBudget` 同时作站数上限，缺省 128）。 */
  readonly refineSagitta?: number;
}

/** 闭合母线判定（首末点在 1e-9 内重合）：管壁/环形剖面的常见写法。 */
function closedProfile(points: readonly (readonly number[])[]): boolean {
  const first = points[0]!;
  const last = points[points.length - 1]!;
  return Math.abs(first[0]! - last[0]!) <= 1e-9 && Math.abs(first[1]! - last[1]!) <= 1e-9;
}

function rowPoleIndex(radius: number): boolean {
  return radius < 1e-6;
}

/**
 * 旋转体：逐站角度可变（上合下开的开襟），并且**把半径 0 的站点收成单个极点**。
 */
function revolveProfile(
  profile: readonly THREE.Vector2[],
  segments: number,
  startDeg: readonly [number, number],
  lengthDeg: readonly [number, number],
  wrapRow = false,
  options: Pick<LatheOptions, "pleats" | "ringSpacing" | "pitch"> = {},
): THREE.BufferGeometry {
  const count = profile.length;
  const pitch = options.pitch ?? 0;
  const pitchActive = Math.abs(pitch) > 1e-12;
  const open = Math.abs(lengthDeg[0] - 360) > 1e-9 || Math.abs(lengthDeg[1] - 360) > 1e-9 ||
    Math.abs(startDeg[1] - startDeg[0]) > 1e-9;
  const columns = open ? segments + 1 : segments;
  const positions: number[] = [];
  const uvs: number[] = [];
  const rowIndex: number[] = [];
  const rowPole: boolean[] = [];
  // 闭合车削体的首末环是同一条边；法线必须在同一组顶点上平均，否则接缝两侧各算各的方向，
  // 侧面会裂开一条固定明暗硬边。开壳保留独立首末列，避免把侧边界误焊起来。
  const weldSeam = !open && !pitchActive;
  /** 螺旋抬升：每整圈（2π）升高 `pitch`，相对各站起始角逐站生效。 */
  const helixLift = (angle: number, start: number): number =>
    pitchActive ? (pitch * (angle - (start * Math.PI) / 180)) / (Math.PI * 2) : 0;

  // 褶在生成期求值：`radiusAt(θ)` 是「该站在这个方位角上的半径」。
  // 相位仍按**角度**给（褶是等角度的竖棱，与柱身理解一致），弧长表量的就是这条含褶轮廓。
  const pleatCount = options.pleats && options.pleats.depth > 0 ? Math.round(options.pleats.count) : 0;
  const pleatDepth = pleatCount >= 1 ? options.pleats!.depth : 0;
  const radiusAt = (radius: number, startDeg: number, spanDeg: number, angle: number): number => {
    if (!(pleatDepth > 0)) return radius;
    const span = (spanDeg * Math.PI) / 180;
    if (!(Math.abs(span) > 1e-12)) return radius;
    const phase = ((angle - (startDeg * Math.PI) / 180) / span) * pleatCount;
    const scaled = radius + pleatDepth * Math.cos(Math.PI * 2 * phase);
    return scaled > 0 ? scaled : 0;
  };
  // 取点档位：显式 `ringSpacing` 优先；缺省「带褶就自动 arc」——无褶的旋转体是正圆，
  // 参数角与弧长逐位等价，所以自动只影响真正有褶的件（裙摆、瓦楞、柱身竖棱）。
  const spacing: RingSpacing =
    options.ringSpacing !== undefined ? options.ringSpacing : pleatDepth > 0 ? "arc" : "angle";
  const arcCache = new Map<number, number[]>();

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
      positions.push(0, point.y + helixLift((start * Math.PI) / 180, start), 0);
      uvs.push(0.5, f);
      continue;
    }
    let angles: number[] | null = null;
    if (spacing !== "angle") {
      // 每站一条取点表（开壳的起止角逐站不同，不能共用）；量的是含褶轮廓。
      angles = arcCache.get(i) ?? null;
      if (angles === null) {
        const startRad = (start * Math.PI) / 180;
        const spanRad = (length * Math.PI) / 180;
        const radial = (angle: number, out: number[]): void => {
          const radius = radiusAt(point.x, start, length, angle);
          out[0] = radius * Math.sin(angle);
          out[1] = 0;
          out[2] = radius * Math.cos(angle);
        };
        angles =
          spacing === "chord"
            ? buildChordAngleLut(radial, segments, startRad, spanRad)
            : buildArcAngleLut(radial, segments, startRad, spanRad);
        arcCache.set(i, angles);
      }
    }
    for (let j = 0; j < columns; j++) {
      // `t` 在弧长模式下就是**弧长比例**（UV 也跟着它，与 sweep/panel 同一套语义）。
      const t = j / segments;
      const angle = angles === null ? ((start + length * t) * Math.PI) / 180 : angles[j]!;
      const radius = radiusAt(point.x, start, length, angle);
      positions.push(radius * Math.sin(angle), point.y + helixLift(angle, start), radius * Math.cos(angle));
      uvs.push(t, f);
    }
  }

  const indices: number[] = [];
  const faces: number[][] = [];
  const ringIndex = (row: number, column: number): number => {
    const base = rowIndex[row]!;
    if (rowPole[row]) return base;
    return base + (open ? column : column % columns);
  };
  // 闭合环接缝焊接：末列索引回指首列，使接缝两侧共享同一法线。
  const seamIndex = (row: number, column: number): number => {
    if (!weldSeam || rowPole[row]) return ringIndex(row, column);
    const wrapped = column % columns;
    return rowIndex[row]! + wrapped;
  };

  const rowPairs = wrapRow ? count : count - 1;
  for (let i = 0; i < rowPairs; i++) {
    const nextRow = wrapRow ? (i + 1) % count : i + 1;
    const upperPole = rowPole[i]!;
    const lowerPole = rowPole[nextRow]!;
    if (upperPole && lowerPole) continue;
    const quads = segments;
    for (let j = 0; j < quads; j++) {
      const next = open ? j + 1 : (j + 1) % columns;
      const a = seamIndex(i, j);
      const b = seamIndex(i, next);
      const c = seamIndex(nextRow, j);
      const d = seamIndex(nextRow, next);
      if (upperPole) {
        indices.push(a, c, d);
        faces.push([a, c, d]);
        continue;
      }
      if (lowerPole) {
        indices.push(a, b, c);
        faces.push([a, b, c]);
        continue;
      }
      indices.push(a, c, d);
      indices.push(a, d, b);
      faces.push([a, c, d, b]);
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  smoothRevolvedNormals(geometry, profile, segments);
  ensureOutward(geometry);
  declareSurfaceFaces(geometry, faces);
  return geometry;
}

/**
 * 旋转体解析法线：侧面按径向 + 母线方向求连续法线，极点单独扇面法线。
 *
 * `computeVertexNormals()` 会在母线折角、极点和环向接缝处做面平均；锥尖/盖心这类
 * 半径近 0 的位置会把相邻扇面方向摊散，形成锯齿高光。这里优先用车削解析方向，
 * 只有非车削坐标（例如后处理变形）才回退面平均。
 */
function smoothRevolvedNormals(
  geometry: THREE.BufferGeometry,
  profile: readonly THREE.Vector2[],
  segments: number,
): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  const normals = new Float32Array(position.count * 3);
  const rowCount = profile.length;
  const rowBase: number[] = [];
  let cursor = 0;
  for (let row = 0; row < rowCount; row++) {
    rowBase.push(cursor);
    rowPoleIndex(profile[row]!.x) ? cursor += 1 : cursor += segments;
  }

  for (let row = 0; row < rowCount; row++) {
    const point = profile[row]!;
    const isPole = rowPoleIndex(point.x);
    const prev = profile[Math.max(0, row - 1)]!;
    const next = profile[Math.min(rowCount - 1, row + 1)]!;
    const dr = next.x - prev.x;
    const dy = next.y - prev.y;
    const rowStart = rowBase[row]!;
    // 车削法线在径向与母线方向构成的平面内：N = (dr·X, -dy·X, dr·Z)，再归一化。
    // 母线方向向量由径向差 dr 与轴向差 dy 构成，兜底长度取 hypot(dr, dy)。
    const normalLength = Math.hypot(dr, dy) || 1;

    for (let column = 0; column < (isPole ? 1 : segments); column++) {
      const index = rowStart + column;
      const x = position.getX(index);
      const z = position.getZ(index);

      let nx: number;
      let ny: number;
      let nz: number;
      if (isPole) {
        // 极点法线沿母线走向：上锥尖朝 +Y，下盖心朝 -Y；径向分量留 0 避免扇面发散。
        ny = dy >= 0 ? 1 : -1;
        nx = 0;
        nz = 0;
      } else {
        const radial = Math.hypot(x, z);
        if (radial > 1e-8) {
          nx = (dr * x) / radial;
          nz = (dr * z) / radial;
          ny = -dy;
        } else {
          nx = 0;
          ny = 1;
          nz = 0;
        }
      }

      const length = Math.hypot(nx, ny, nz) || normalLength;
      normals[index * 3] = nx / length;
      normals[index * 3 + 1] = ny / length;
      normals[index * 3 + 2] = nz / length;
    }
  }

  geometry.setAttribute("normal", new THREE.BufferAttribute(normals, 3));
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
    if (options.refineSagitta !== undefined && options.refineSagitta !== null) {
      const buildProfile = (rows: number): number[][] =>
        sampleCurve({ kind: "catmull", points: baseProfile, samples: rows, arcLength: false, parameter: "chord" });
      const selection = selectAdaptive(buildProfile, options.refineSagitta, options.stationBudget ?? 128, "lathe.refineSagitta");
      const dense = buildProfile(selection.rows);
      refinedPoints = selection.indices.map((index) => dense[index]!);
    } else {
      refinedPoints = resamplePolyline(baseProfile, options.refine ?? 1);
    }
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
  const geometry = revolveProfile(
    profile,
    segments,
    [arcStart, arcStartEnd],
    [arcLength, arcLengthEnd],
    closedRing,
    { pleats: options.pleats, ringSpacing: options.ringSpacing, pitch: options.pitch },
  );
  if (refinement) geometry.userData["refinement"] = refinement;
  return geometry;
}
