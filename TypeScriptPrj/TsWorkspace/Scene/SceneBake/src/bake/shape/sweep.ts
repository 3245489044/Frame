/**
 * 脊线扫掠壳（Sweep）：沿脊线扫掠椭圆 / 超椭圆截面，平行移动坐标架避免扭转。
 *
 * 收编自 `geometry.ts`。截面基：`auto` 沿用平行移动标架，显式 `widthAxis` 时把第二半径
 * 钉在指定世界轴上、第一半径取其垂直方向，轴序不再随首切向翻转。
 */

import * as THREE from "three";
import {
  planRefinement,
  resampleSegments,
  resamplePolyline,
} from "./resample.js";
import { buildArcAngleLut, buildChordAngleLut } from "./ringSpacing.js";
import { ensureOutward } from "./orientation.js";
import { declareSurfaceFaces } from "../topology/surfaceMesh.js";
import { readAngleTable, rotateFrameAxes } from "../topology/frames.js";
import { sampleCurve } from "../formula/curve.js";
import { selectAdaptive } from "../math/tolerance.js";
import { harmonicWave, superellipseRadial } from "./sections.js";
import { catmullRomSegment } from "../math/splines.js";
import {
  isEllipseSection,
  type RingSpacing,
  type SectionOutline,
  type SweepWidthAxis,
} from "./types.js";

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
  /**
   * 环上取点方式：`angle`（参数角）/ `arc`（弧长均分）/ `chord`（弦长均分）。
   *
   * 默认按截面类型自动选：椭圆截面默认 `angle`（历史字节不变），带 `section` 的轮廓件默认 `arc`。
   * 椭圆只要 `rx ≠ ry` 就不等距（头 64 边 1.15×），要均匀就把这件显式设成 `arc` / `chord`。
   */
  readonly ringSpacing?: RingSpacing;
  /**
   * 侧壁法线来源：`section`（缺省，按截面参数方程解析求导，历史字节不变）/
   * `surface`（对生成的站位×环向网格做中心差分重算，让截面轮廓、warp 等造成的
   * 真实曲面起伏进入法线；封口与壳层不受影响）。
   */
  readonly normalMode?: "section" | "surface";
  /** 脊线 / 半径重采样的样条参数化：缺省 `uniform`（历史字节）/ `centripetal`（向心 CR）/ `chord`。 */
  readonly refineParam?: "uniform" | "chord" | "centripetal";
  /** 逐站倾斜表 `[[t, 度], …]`（归一化弧长；绕切向旋转截面，与 `twist` 同一实现）。 */
  readonly tilt?: unknown;
  /**
   * 曲率自适应站距（米）：给出弦高容限时不看 `refine` 倍数，按几何误差在脊线上挑站
   * （半径数组同步在相同参数位置取值）；超过 `refineSagittaBudget` 站显式抛 `geometry/sample-budget`。
   */
  readonly refineSagitta?: number;
  /** `refineSagitta` 的站数预算上限，缺省 128。 */
  readonly refineSagittaBudget?: number;
}

/**
 * 扫掠壳的环向分段上限。
 *
 * 曾经硬写 64。64 边在头壳上等于每格 5.6°（约 7 mm），而一只眼裂只占 24°，
 * 也就是 4 格——任何要开窗的壳在这个密度下都只能开出多边形孔，眼眶边缘无法成形。
 * 上限本身不是造型参数，是「分辨率天花板」，所以抬到 256 由配方自己选；
 * 代价是三角形数线性增长，预算由 `maxTriangles` 把关。
 */
export const MAX_SWEEP_SIDES = 256;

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

/** 沿脊线扫掠椭圆截面（平行移动坐标架，避免扭转）。 */
export function sweepGeometry(options: SweepOptions): THREE.BufferGeometry {
  if (options.spine.length < 2) throw new Error("sweep 脊线至少需要 2 个点");
  if (options.radii.length !== options.spine.length) throw new Error("sweep 半径数量必须与脊线点数一致");
  const sides = Math.max(3, Math.min(Math.round(options.sides), MAX_SWEEP_SIDES));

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
  } else if (options.refineSagitta !== undefined && options.refineSagitta !== null) {
    // 弦高自适应：脊线按几何误差挑站，半径数组在同一参数化 + 同一行号上取样，站数严格一致。
    const parameter = options.refineParam ?? "chord";
    const budget = options.refineSagittaBudget ?? 128;
    const buildSpine = (rows: number): number[][] =>
      sampleCurve({ kind: "catmull", points: spinePoints, samples: rows, arcLength: false, parameter });
    const selection = selectAdaptive(buildSpine, options.refineSagitta, budget, "sweep.refineSagitta");
    const denseSpine = buildSpine(selection.rows);
    const denseRadii = sampleCurve({
      kind: "catmull",
      points: options.radii.map((radii) => [radii[0], radii[1]]),
      samples: selection.rows,
      arcLength: false,
      // 半径是系数量：按控制点序号均匀取参数（等半径站之间弦长为 0，不能按几何距离参数化）。
      parameter: "uniform",
    });
    refinedSpine = selection.indices.map((index) => denseSpine[index]!);
    refinedRadii = selection.indices.map((index) => denseRadii[index]!);
  } else {
    const refineParam = options.refineParam ?? "uniform";
    refinedSpine = resamplePolyline(spinePoints, refine, refineParam);
    refinedRadii = resamplePolyline(
      options.radii.map((radii) => [radii[0], radii[1]]),
      refine,
      refineParam,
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
  // 标架说明：此处的四元数平行移动与 `topology/frames.ts::rotationMinimizingFrames`（双反射 RMF）
  // 同为旋转最小标架，差异只在播种轴与离散化误差阶（O(h²) vs O(h⁴)）；为保持既有配方字节不变，
  // sweep 保留本实现不切换（`extrude / ops.sweep / strand` 走 RMF）。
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
  // 沿脊线的累计弧长与归一化参数 t∈[0,1]：所有「系数曲线」以 t 为自变量，
  // 于是「下颌角那一段」跟着形状走，脊线换长度也不会错位。
  let runLength = 0;
  const lengths: number[] = [0];
  for (let i = 1; i < stations; i++) {
    runLength += points[i].distanceTo(points[i - 1]);
    lengths.push(runLength);
  }
  const totalLength = runLength > 0 ? runLength : 1;
  const stationT = lengths.map((value) => value / totalLength);

  const clampToSpine = options.clampToSpine === true;
  const section = options.section;
  const ellipseSection = isEllipseSection(section);
  const sectionRef = sectionRefVector(section ? section.ref : "+z");

  /**
   * 截面参数按站展开，三种写法：
   * - 标量 → 每站同值；
   * - 与 `radii` 等长的数字数组 → 走同一套细分重采样，与半径起伏严格同源；
   * - `[t, value]` 点列（t∈[0,1] 为沿脊线的归一化弧长）→ 按站的位置求值。
   *
   * 第三种是「系数是函数」的写法：一个截面参数沿高度演化，才可能做出
   * 「颧部方、额头圆、下巴收」这种同一件几何里的形状变化。前两种只是它的退化。
   */
  const expandCoefficients = (
    values: number | readonly number[] | readonly (readonly [number, number])[] | undefined,
    fallback: number,
  ): number[] => {
    if (values === undefined) return new Array<number>(stations).fill(fallback);
    if (typeof values === "number") return new Array<number>(stations).fill(values);
    const first = values[0];
    if (Array.isArray(first)) {
      const knots = (values as readonly (readonly [number, number])[]).map((knot) => [knot[0]!, knot[1]!]);
      return stationT.map((t) => {
        if (knots.length === 0) return fallback;
        if (knots.length === 1) return knots[0]![1]!;
        if (t <= knots[0]![0]!) return knots[0]![1]!;
        const last = knots[knots.length - 1]!;
        if (t >= last[0]!) return last[1]!;
        let segment = 0;
        while (segment < knots.length - 2 && t > knots[segment + 1]![0]!) segment++;
        const a = knots[Math.max(0, segment - 1)]!;
        const b = knots[segment]!;
        const c = knots[segment + 1]!;
        const d = knots[Math.min(knots.length - 1, segment + 2)]!;
        const span = c[0]! - b[0]! || 1;
        // 曲线比折线更接近「沿高度渐变」的直觉；系数幅度本身很小，过冲无害。
        return catmullRomSegment(a, b, c, d, (t - b[0]!) / span)[1]!;
      });
    }
    const series = values as readonly number[];
    if (series.length !== options.radii.length) {
      throw new Error(
        `sweep 的 section 数组长度必须等于 radii 站数（${options.radii.length}），实际 ${series.length}`,
      );
    }
    const refined = refinement
      ? resampleSegments(series.map((value) => [value]), refinement.perSegment)
      : resamplePolyline(series.map((value) => [value]), refine, options.refineParam ?? "uniform");
    return refined.map((row) => row[0]!);
  };
  const sectionSeries = (
    values: number | readonly number[] | readonly (readonly [number, number])[] | undefined,
    fallback: number,
  ): number[] => expandCoefficients(values, fallback);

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
    if (i > 0 && width.dot(ryAxes[i - 1]!) < 0) width.negate();
    ryAxes.push(width);
    rxAxes.push(new THREE.Vector3().crossVectors(tangents[i], width).normalize());
  }
  // 逐站 tilt：绕切向旋转截面两轴（与 extrude.twist 同一角度表语义与旋转方向）；
  // 缺省空表 = 0°，不触碰上面的轴（bytes 不变）。
  if (options.tilt !== undefined && options.tilt !== null) {
    const tiltAt = readAngleTable(options.tilt, "tilt", "sweep");
    for (let i = 0; i < stations; i++) {
      rotateFrameAxes(rxAxes[i]!, ryAxes[i]!, tiltAt(stationT[i]!));
    }
  }

  // 截面参数此刻才能按站展开（`stations` 与细分信息都已定），让「胸围那几站往前鼓」与半径起伏同源。
  const sectionPowerAt = sectionSeries(section ? section.power : undefined, 2);
  const sectionFrontAt = sectionSeries(section ? section.front : undefined, 1);
  const sectionBackAt = sectionSeries(section ? section.back : undefined, 1);
  const harmonics = section?.harmonics ?? [];
  const harmonicAmplitudeX = harmonics.map((term) => sectionSeries(term.amplitudeX, 0));
  const harmonicAmplitudeZ = harmonics.map((term) => sectionSeries(term.amplitudeZ, 0));
  const harmonicPhase = harmonics.map((term) =>
    sectionSeries(term.phase, 0).map((degrees) => (degrees * Math.PI) / 180),
  );

  /**
   * 截面平面内的径向向量（世界坐标，未加中心）。
   *
   * 超椭圆用参数式 `sign(c)·|c|^(2/n)`：`n = 2` 退化成圆，所以平凡情形可以与椭圆共用
   * 同一串数字（不必走 `Math.pow`，避免末位差异把历史资产的哈希带跑）。
   */
  const sectionRadial = (index: number, angle: number, out: number[]): void => {
    const [rx, ry] = stationRadii[index]!;
    const normalAxis = rxAxes[index]!;
    const binormalAxis = ryAxes[index]!;
    const power = sectionPowerAt[index]!;
    const front = sectionFrontAt[index]!;
    const back = sectionBackAt[index]!;
    const radial = superellipseRadial(angle, power);
    let u = radial.u;
    let v = radial.v;
    // 两条分量半径：宽轴（N）与厚轴（B）。谐波按分量调制，所以「左右收窄」与
    // 「前后加厚」能分开写——纯径向调制做不到这件事（收窄的同时会把另一向撑大）。
    let widthRadius = rx * u;
    let depthRadius = ry * v;
    if (harmonics.length > 0) {
      let widthScale = 1;
      let depthScale = 1;
      for (let h = 0; h < harmonics.length; h++) {
        const term = harmonics[h]!;
        const wave = harmonicWave(term.k, angle, harmonicPhase[h]![index]!);
        widthScale += harmonicAmplitudeX[h]![index]! * wave;
        depthScale += harmonicAmplitudeZ[h]![index]! * wave;
      }
      // 0.05 是几何安全阀（负半径会让环自交），不是造型参数，正常取值不会碰到。
      widthRadius *= widthScale < 0.05 ? 0.05 : widthScale;
      depthRadius *= depthScale < 0.05 ? 0.05 : depthScale;
    }
    let dx = normalAxis.x * widthRadius + binormalAxis.x * depthRadius;
    let dy = normalAxis.y * widthRadius + binormalAxis.y * depthRadius;
    let dz = normalAxis.z * widthRadius + binormalAxis.z * depthRadius;
    if (front !== 1 || back !== 1) {
      const length = Math.hypot(dx, dy, dz) || 1;
      const t = Math.max(
        -1,
        Math.min(1, (dx * sectionRef[0] + dy * sectionRef[1] + dz * sectionRef[2]) / length),
      );
      const scale = 0.5 * (1 + t) * front + 0.5 * (1 - t) * back;
      dx *= scale;
      dy *= scale;
      dz *= scale;
    }
    out[0] = dx;
    out[1] = dy;
    out[2] = dz;
  };

  /** 环上取点：按**弧长 / 弦长**均分，而不是按参数角（表与 `panel` / `lathe` 共用同一个内核）。 */
  const sectionAngleCache = new Map<number, number[]>();
  const ringAngleAt = (
    index: number,
    j: number,
    radial: (i: number, a: number, o: number[]) => void,
    spacing: Exclude<RingSpacing, "angle">,
  ): number => {
    let lut = sectionAngleCache.get(index);
    if (lut === undefined) {
      const sample = (angle: number, out: number[]): void => radial(index, angle, out);
      lut =
        spacing === "chord"
          ? buildChordAngleLut(sample, sides, 0, Math.PI * 2)
          : buildArcAngleLut(sample, sides, 0, Math.PI * 2);
      sectionAngleCache.set(index, lut);
    }
    return lut[j]!;
  };

  /** 椭圆轮廓（历史路径）的径向向量：`N·rx·cosθ + B·ry·sinθ`。 */
  const ellipseRadial = (index: number, angle: number, out: number[]): void => {
    const [rx, ry] = stationRadii[index]!;
    const normalAxis = rxAxes[index]!;
    const binormalAxis = ryAxes[index]!;
    const cos = Math.cos(angle);
    const sin = Math.sin(angle);
    out[0] = normalAxis.x * rx * cos + binormalAxis.x * ry * sin;
    out[1] = normalAxis.y * rx * cos + binormalAxis.y * ry * sin;
    out[2] = normalAxis.z * rx * cos + binormalAxis.z * ry * sin;
  };
  /** 当前件用哪套轮廓算弧长表：有 `section` 就是超椭圆，否则是椭圆。 */
  const ringRadial = (index: number, angle: number, out: number[]): void => {
    if (!ellipseSection) {
      sectionRadial(index, angle, out);
      return;
    }
    ellipseRadial(index, angle, out);
  };
  // 轮廓件恒走弧长（没有历史字节要保）；纯椭圆件默认仍按参数角，由 `ringSpacing` 显式开启。
  // 显式写的 `ringSpacing` 优先：`"angle"` 能把轮廓件的弧长/弦长也关掉（对照实验靠这条）。
  const ringSpacing: RingSpacing =
    options.ringSpacing !== undefined ? options.ringSpacing : !ellipseSection ? "arc" : "angle";
  const ringAngle = (index: number, j: number): number =>
    ringSpacing === "angle"
      ? (j / sides) * Math.PI * 2
      : ringAngleAt(index, j, ringRadial, ringSpacing);

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];

  for (let i = 0; i < stations; i++) {
    const center = points[i]!;
    const normalAxis = rxAxes[i]!;
    const binormalAxis = ryAxes[i]!;
    const flatY = clampToSpine && (i === 0 || i === stations - 1) ? center.y : null;
    const [rx, ry] = stationRadii[i]!;
    for (let j = 0; j <= sides; j++) {
      // 轮廓截面恒走弧长均分；纯椭圆默认走参数角（历史路径，逐位不变）。
      const angle = ringAngle(i, j);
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
        const tangent = tangents[i]!;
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

  if (options.normalMode === "surface") {
    // 网格中心差分：dt 沿环向、ds 沿脊线，方向对齐到解析法线一侧（保持朝外）。
    const stride = sides + 1;
    const at = (row: number, col: number): [number, number, number] => {
      const base = (row * stride + (col % sides)) * 3;
      return [positions[base]!, positions[base + 1]!, positions[base + 2]!];
    };
    const surfaceNormals: number[] = new Array<number>(stations * stride * 3).fill(0);
    for (let i = 0; i < stations; i++) {
      const i0 = Math.max(0, i - 1);
      const i1 = Math.min(stations - 1, i + 1);
      for (let j = 0; j < sides; j++) {
        const jm = (j - 1 + sides) % sides;
        const jp = (j + 1) % sides;
        const pm = at(i, jm);
        const pp = at(i, jp);
        const p0 = at(i0, j);
        const p1 = at(i1, j);
        const tθ = [pp[0] - pm[0], pp[1] - pm[1], pp[2] - pm[2]];
        const ts = [p1[0] - p0[0], p1[1] - p0[1], p1[2] - p0[2]];
        let nx = tθ[1]! * ts[2]! - tθ[2]! * ts[1]!;
        let ny = tθ[2]! * ts[0]! - tθ[0]! * ts[2]!;
        let nz = tθ[0]! * ts[1]! - tθ[1]! * ts[0]!;
        const len = Math.hypot(nx, ny, nz);
        if (len < 1e-12) {
          const g = (i * stride + j) * 3;
          nx = normals[g]!;
          ny = normals[g + 1]!;
          nz = normals[g + 2]!;
        } else {
          nx /= len;
          ny /= len;
          nz /= len;
          const g = (i * stride + j) * 3;
          if (nx * normals[g]! + ny * normals[g + 1]! + nz * normals[g + 2]! < 0) {
            nx = -nx;
            ny = -ny;
            nz = -nz;
          }
        }
        for (const col of j === 0 ? [0, sides] : [j]) {
          const g = (i * stride + col) * 3;
          surfaceNormals[g] = nx;
          surfaceNormals[g + 1] = ny;
          surfaceNormals[g + 2] = nz;
        }
      }
    }
    for (let k = 0; k < surfaceNormals.length; k++) normals[k] = surfaceNormals[k]!;
  }

  const indices: number[] = [];
  const faces: number[][] = [];
  for (let i = 0; i < stations - 1; i++) {
    for (let j = 0; j < sides; j++) {
      const a = i * (sides + 1) + j;
      const b = a + 1;
      const c = a + sides + 1;
      const d = c + 1;
      indices.push(a, c, b, b, c, d);
      faces.push([a, c, d, b]);
    }
  }

  const pushCap = (stationIndex: number, flip: boolean): void => {
    const center = points[stationIndex]!;
    const normalAxis = rxAxes[stationIndex]!;
    const binormalAxis = ryAxes[stationIndex]!;
    const flatY = clampToSpine ? center.y : null;
    const [rx, ry] = stationRadii[stationIndex]!;
    const sign = flip ? -1 : 1;
    const base = positions.length / 3;
    positions.push(center.x, center.y, center.z);
    normals.push(tangents[stationIndex]!.x * sign, tangents[stationIndex]!.y * sign, tangents[stationIndex]!.z * sign);
    uvs.push(0.5, 0.5);
    for (let j = 0; j < sides; j++) {
      // 与环上同一套取点（必须！否则封口环与壁环顶点错位，端面会裂缝）
      const angle = ringAngle(stationIndex, j);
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
      normals.push(tangents[stationIndex]!.x * sign, tangents[stationIndex]!.y * sign, tangents[stationIndex]!.z * sign);
      uvs.push(0.5 + 0.5 * Math.cos(angle), 0.5 + 0.5 * Math.sin(angle));
    }
    for (let j = 0; j < sides; j++) {
      const a = base + 1 + j;
      const b = base + 1 + ((j + 1) % sides);
      if (flip) indices.push(base, b, a);
      else indices.push(base, a, b);
      faces.push([base, a, b]);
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
  declareSurfaceFaces(geometry, faces);
  // ── 曲面查询接口（同源采样）──
  //
  // sweep 原本一次性吐 BufferGeometry 就结束：站点、标架、超椭圆指数、环向谐波全在闭包里，
  // 函数一返回就丢了。于是任何「想知道这件皮在哪」的地方——眼周补片要顺着皮的曲率铺环、
  // 耳机圆盘要贴到颅侧、鼻根要落在鼻梁上——都只能把同一套公式**再抄一遍**。
  //
  // 抄一遍就必然漂移，而且这是被实测过的：补片拿椭圆去盖「超椭圆 + 环向谐波」的头壳，
  // ±30 mm 内差 3–5 mm，结果是要么整块埋进脸里、要么浮出一圈台阶（这就是某版眼睛
  // 「忽然变样」的成因）。数值上的根因不在公式写错，在**同一件几何有两份实现**。
  //
  // 这里把建造时用的那份数据留在几何体上。`sample` 与建造循环调的是**同一个**
  // `ringRadial`/`sectionRadial`、同一份 `points`/`rxAxes`/`ryAxes`、同一条 `flatY`
  // 规则，所以物理上不可能不同步。下游不必知道截面是椭圆还是超椭圆、有几条谐波，
  // 只给 (t, φ) 即可——这才是「通用」：形状再变，查询接口不变。
  //
  // 语义：
  // - `t` ∈ [0,1]，沿母线**弧长**归一化，与 section 系数曲线的自变量同源；
  // - φ 单位为度，0 = 第一半径轴（`radii[0]` 一侧），90 = 第二半径轴；
  // - 返回**节点局部坐标**下的点与外向单位法线。t 方向按最近站取（离散，站距由
  //   profile / refine 决定，实测头部 2.2 mm），环向连续。
  const nearestStation = (t: number): number => {
    const clamped = Math.min(1, Math.max(0, Number.isFinite(t) ? t : 0));
    let best = 0;
    let bestDelta = Infinity;
    for (let i = 0; i < stations; i++) {
      const delta = Math.abs(stationT[i]! - clamped);
      if (delta < bestDelta) {
        bestDelta = delta;
        best = i;
      }
    }
    return best;
  };
  /** 单站采样：与建造循环同一套数值（原 `sample` 的主体，抽出来供连续版复用）。 */
  const sampleAtStation = (
    i: number,
    phi: number,
  ): { readonly point: readonly [number, number, number]; readonly normal: readonly [number, number, number] } => {
    const center = points[i]!;
    const angle = (phi * Math.PI) / 180;
    const flatY = clampToSpine && (i === 0 || i === stations - 1) ? center.y : null;
    const radial: number[] = [0, 0, 0];
    ringRadial(i, angle, radial);
    const point: [number, number, number] = [
      center.x + radial[0]!,
      flatY === null ? center.y + radial[1]! : flatY,
      center.z + radial[2]!,
    ];
    let normal: [number, number, number];
    if (!ellipseSection) {
      // 与建造循环同一套数值叉积（对超椭圆、前后缩放都成立）。
      const step = 1e-3;
      const before: number[] = [0, 0, 0];
      const after: number[] = [0, 0, 0];
      sectionRadial(i, angle - step, before);
      sectionRadial(i, angle + step, after);
      const dxd = after[0]! - before[0]!;
      const dyd = after[1]! - before[1]!;
      const dzd = after[2]! - before[2]!;
      const tangent = tangents[i]!;
      let nx = tangent.y * dzd - tangent.z * dyd;
      let ny = tangent.z * dxd - tangent.x * dzd;
      let nz = tangent.x * dyd - tangent.y * dxd;
      if (nx * radial[0]! + ny * radial[1]! + nz * radial[2]! < 0) {
        nx = -nx;
        ny = -ny;
        nz = -nz;
      }
      const length = Math.hypot(nx, ny, nz) || 1;
      normal = [nx / length, ny / length, nz / length];
    } else {
      const [rx, ry] = stationRadii[i]!;
      const normalAxis = rxAxes[i]!;
      const binormalAxis = ryAxes[i]!;
      const cos = Math.cos(angle);
      const sin = Math.sin(angle);
      const nx = normalAxis.x * (cos / Math.max(rx, 1e-6)) + binormalAxis.x * (sin / Math.max(ry, 1e-6));
      const ny = normalAxis.y * (cos / Math.max(rx, 1e-6)) + binormalAxis.y * (sin / Math.max(ry, 1e-6));
      const nz = normalAxis.z * (cos / Math.max(rx, 1e-6)) + binormalAxis.z * (sin / Math.max(ry, 1e-6));
      const length = Math.hypot(nx, ny, nz) || 1;
      normal = [nx / length, ny / length, nz / length];
    }
    return { point, normal };
  };

  /** `t` 方向连续采样：相邻两站线性混合。
   *
   * 离散版（`sample`）按最近站取，站距实测 2.2 mm——直接拿它铺参数域网格，每跨一站就
   * 出一级台阶。这里在两站之间做线性混合，位置与法线都插，误差远小于渲染可见尺度。
   */
  const sampleSmooth = (
    t: number,
    phi: number,
  ): { readonly point: readonly [number, number, number]; readonly normal: readonly [number, number, number] } => {
    const clamped = Math.min(1, Math.max(0, Number.isFinite(t) ? t : 0));
    let lo = 0;
    while (lo < stations - 2 && stationT[lo + 1]! < clamped) lo++;
    const hi = Math.min(lo + 1, stations - 1);
    const t0 = stationT[lo]!;
    const t1 = stationT[hi]!;
    const span = t1 - t0;
    const f = span > 1e-9 ? Math.min(1, Math.max(0, (clamped - t0) / span)) : 0;
    if (f <= 0) return sampleAtStation(lo, phi);
    if (f >= 1) return sampleAtStation(hi, phi);
    const a = sampleAtStation(lo, phi);
    const b = sampleAtStation(hi, phi);
    const point: [number, number, number] = [
      a.point[0] + (b.point[0] - a.point[0]) * f,
      a.point[1] + (b.point[1] - a.point[1]) * f,
      a.point[2] + (b.point[2] - a.point[2]) * f,
    ];
    const nx = a.normal[0] + (b.normal[0] - a.normal[0]) * f;
    const ny = a.normal[1] + (b.normal[1] - a.normal[1]) * f;
    const nz = a.normal[2] + (b.normal[2] - a.normal[2]) * f;
    const length = Math.hypot(nx, ny, nz) || 1;
    return { point, normal: [nx / length, ny / length, nz / length] };
  };

  geometry.userData["surface"] = {
    stations,
    stationT: [...stationT],
    totalLength,
    stationIndexAt: nearestStation,
    /** 离散版：按最近站取（站点严格对齐的调用者用）。 */
    sample: (t: number, phi: number) => sampleAtStation(nearestStation(t), phi),
    /** 连续版：跨站线性混合，供参数域网格使用。 */
    sampleSmooth,
  };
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
