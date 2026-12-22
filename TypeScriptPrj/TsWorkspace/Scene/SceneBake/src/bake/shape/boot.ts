import * as THREE from "three";
import { ensureOutward } from "./orientation.js";
import { sweepGeometry } from "./sweep.js";
import { mergeGeometries } from "../topology/merge.js";
import { declareSurfaceFaces } from "../topology/surfaceMesh.js";

/**
 * 靴子生成器（鞋楦语义，参数名沿用制鞋行业口径：heel pitch / toe spring / ball girth）。
 *
 * 为什么要生成器而不是「椭球 + 圆柱」：一只铁靴的读法由三件事决定——
 * ① 后跟座被垫高（heel pitch）、② 前掌着地而脚尖翘起（toe spring）、
 * ③ 鞋底是一圈带后跟块的薄板。这三件事都是「一条底线 + 一条宽度包络」的函数，
 * 用球体拼永远拼不出来。参数口径取自 ISO 19408 的 last 尺寸定义。
 *
 * 局部坐标系：X 横向、Y 向上、Z 指向脚尖；原点在**鞋底接地面、踝点正下方**。
 * 所以把 loc 落在脚骨点上时，鞋底自然贴着 y=0。
 */
export interface BootOptions {
  /** 脚长（米）：从脚跟最后点到脚尖最前点。 */
  readonly length: number;
  /** 后跟座离地高（米）：heel pitch，0 = 平底。 */
  readonly heelPitch: number;
  /** 脚尖离地高（米）：toe spring，走路时前掌离地量的近似。 */
  readonly toeSpring: number;
  /** 前掌最宽处（全额宽，米）。 */
  readonly ballWidth: number;
  /** 腰档（足弓处）宽（米）。 */
  readonly waistWidth: number;
  /** 后跟宽（米）。 */
  readonly heelWidth: number;
  /** 脚尖处宽（米）：决定鞋头是尖头还是方头。 */
  readonly toeWidth: number;
  /** 脚尖外张角（度）。 */
  readonly toeOutDeg: number;
  /** 鞋底板厚（米）。 */
  readonly soleThickness: number;
  /** 截面边数。 */
  readonly sections: number;
  /** 纵向细分（1–6）。 */
  readonly refine?: number;
  /** 靴筒高（米，0 = 不做靴筒）：从踝点向上到筒口。铁靴的读法一半在筒高上。 */
  readonly shaftHeight?: number;
  /** 筒口横向宽（全额宽，米）。 */
  readonly shaftTopWidth?: number;
  /** 筒口前后深（米）。 */
  readonly shaftDepth?: number;
}

const STATION_T = [0, 0.16, 0.34, 0.55, 0.72, 0.86, 1] as const;

interface BootTable {
  readonly z: number[];
  readonly bottom: number[];
  readonly halfHeight: number[];
  readonly halfWidth: number[];
}

function bootTable(options: BootOptions): BootTable {
  const length = options.length;
  const heelBack = 0.30 * length;
  const toeLength = 0.70 * length;
  const scale = length / 0.25;
  const z = STATION_T.map((t) => -heelBack + t * (heelBack + toeLength));
  const heelPitch = options.heelPitch;
  const toeSpring = options.toeSpring;
  // 底线：后跟座抬起 → 前掌着地 → 脚尖翘起。这是鞋楦侧面图上的那根线。
  // 整条线再抬高 soleThickness：靴面坐在鞋底板上，鞋底板的下表面才落地（minY = 0）。
  const bottomBase = [
    heelPitch,
    heelPitch * 0.92,
    heelPitch * 0.40,
    0,
    toeSpring * 0.42,
    toeSpring * 0.86,
    toeSpring,
  ];
  const bottom = bottomBase.map((value) => value + options.soleThickness);
  // 截面高度：后跟杯与踝部最高、越往脚尖越薄（趾端几乎是折边）。
  const halfHeight = [0.046, 0.050, 0.048, 0.041, 0.033, 0.021, 0.010].map((value) => value * scale);
  const halfWidth = [
    options.heelWidth * 0.5 * 0.88,
    options.heelWidth * 0.5,
    options.waistWidth * 0.5,
    options.ballWidth * 0.5,
    options.ballWidth * 0.5 * 0.92,
    options.toeWidth * 0.5 * 1.12,
    options.toeWidth * 0.5 * 0.42,
  ];
  return { z, bottom, halfHeight, halfWidth };
}

/** 沿 z 在站表上线性插值（站表 z 单调递增）。 */
function sampleAtZ(table: BootTable, values: readonly number[], z: number): number {
  const zs = table.z;
  if (z <= zs[0]!) return values[0]!;
  if (z >= zs[zs.length - 1]!) return values[values.length - 1]!;
  for (let i = 1; i < zs.length; i++) {
    if (z <= zs[i]!) {
      const span = zs[i]! - zs[i - 1]!;
      const t = span > 1e-9 ? (z - zs[i - 1]!) / span : 0;
      return values[i - 1]! + t * (values[i]! - values[i - 1]!);
    }
  }
  return values[values.length - 1]!;
}

function bottomAtZ(table: BootTable, z: number): number {
  return sampleAtZ(table, table.bottom, z);
}

function halfWidthAtZ(table: BootTable, z: number): number {
  return sampleAtZ(table, table.halfWidth, z);
}

interface PrismStation {
  readonly z: number;
  readonly xHalf: number;
  readonly yTop: number;
  readonly yBottom: number;
}

/** 由若干「矩形截面站」拼一条闭合棱柱（鞋底板、后跟块都用它）。 */
function prismGeometry(stations: readonly PrismStation[]): THREE.BufferGeometry {
  if (stations.length < 2) throw new Error("prismGeometry 至少需要 2 个截面");
  const positions: number[] = [];
  const uvs: number[] = [];
  const stationCount = stations.length;
  for (let index = 0; index < stationCount; index++) {
    const station = stations[index]!;
    const top = Math.max(station.yTop, station.yBottom + 1e-4);
    const v = index / (stationCount - 1);
    // 每站 4 个角：先后再前的顺序固定，便于统一绕序
    positions.push(-station.xHalf, station.yBottom, station.z);
    positions.push(station.xHalf, station.yBottom, station.z);
    positions.push(station.xHalf, top, station.z);
    positions.push(-station.xHalf, top, station.z);
    // UV 沿「横向 → 纵向」铺开：没有 UV 的三角形会在 uv-degenerate 判据下变成零面积
    uvs.push(0, v, 1, v, 1, v, 0, v);
  }
  const indices: number[] = [];
  const faces: number[][] = [];
  for (let i = 0; i < stationCount - 1; i++) {
    const a = i * 4;
    const b = (i + 1) * 4;
    // 底面 / 顶面 / 两个侧面
    indices.push(a, a + 1, b + 1, a, b + 1, b);
    faces.push([a, a + 1, b + 1, b]);
    indices.push(a + 2, b + 2, b + 3, a + 2, b + 3, a + 3);
    faces.push([a + 2, b + 2, b + 3, a + 3]);
    indices.push(a + 1, a + 2, b + 2, a + 1, b + 2, b + 1);
    faces.push([a + 1, a + 2, b + 2, b + 1]);
    indices.push(a + 3, b + 3, b + 0, a + 3, b + 0, a);
    faces.push([a + 3, b + 3, b, a]);
  }
  // 两端封口
  indices.push(0, 3, 2, 0, 2, 1);
  faces.push([0, 3, 2], [0, 2, 1]);
  const last = (stationCount - 1) * 4;
  indices.push(last, last + 1, last + 2, last, last + 2, last + 3);
  faces.push([last, last + 1, last + 2], [last, last + 2, last + 3]);

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();
  ensureOutward(geometry);
  declareSurfaceFaces(geometry, faces);
  return geometry;
}

export function bootGeometry(options: BootOptions): THREE.BufferGeometry {
  if (options.length <= 0) throw new Error("boot.length 必须为正");
  if (options.sections < 6) throw new Error("boot.sections 至少为 6");
  const table = bootTable(options);
  const heelBack = 0.30 * options.length;
  const toeLength = 0.70 * options.length;
  const toeOut = Math.tan((options.toeOutDeg * Math.PI) / 180);
  const ballZ = sampleAtZ(table, table.z, table.z[3]!);

  // 靴面：脊线走高（底线 + 半高），截面为椭圆；底部随后按底线压平。
  const spine: [number, number, number][] = table.z.map((z, index) => {
    const lateral = toeOut * Math.max(0, z - ballZ);
    return [lateral, table.bottom[index]! + table.halfHeight[index]!, z];
  });
  const radii: [number, number][] = table.halfWidth.map((halfWidth, index) => [
    table.halfHeight[index]!,
    halfWidth,
  ]);

  const upper = sweepGeometry({
    spine,
    radii,
    sides: options.sections,
    refine: options.refine ?? 2,
    capStart: true,
    capEnd: true,
    widthAxis: "x",
  });

  // 压平鞋底：椭圆的下半部被「底线」切掉，得到一条平的接地面。
  const position = upper.getAttribute("position") as THREE.BufferAttribute;
  for (let i = 0; i < position.count; i++) {
    const z = position.getZ(i);
    const floor = bottomAtZ(table, z);
    if (position.getY(i) < floor) position.setY(i, floor);
  }
  position.needsUpdate = true;
  upper.computeVertexNormals();

  // 鞋底板：沿底线铺一层薄板，略宽于靴面，遮住压平处的折线。
  const soleStations: PrismStation[] = [0, 0.16, 0.34, 0.55, 0.72, 0.86, 1].map((t) => {
    const z = -heelBack + t * (heelBack + toeLength);
    const bottom = bottomAtZ(table, z);
    return {
      z,
      xHalf: halfWidthAtZ(table, z) * 1.06,
      yTop: bottom + 0.0015,
      yBottom: bottom - options.soleThickness,
    };
  });
  const sole = prismGeometry(soleStations);

  // 后跟块：把后跟座垫高到 heelPitch，底面落地。
  const heelFrontZ = -heelBack + 0.34 * (heelBack + toeLength);
  // 后跟块顶面接鞋底板下沿，底面孔到地面：垫高量就是 heelPitch。
  const heelBottom = bottomAtZ(table, -heelBack) - options.soleThickness;
  const heelBlock = heelBottom > 0.002
    ? prismGeometry([
      {
        z: -heelBack,
        xHalf: options.heelWidth * 0.5 * 0.94,
        yTop: heelBottom,
        yBottom: 0,
      },
      {
        z: -heelBack + 0.10 * (heelBack + toeLength),
        xHalf: options.heelWidth * 0.5 * 0.98,
        yTop: bottomAtZ(table, -heelBack + 0.10 * (heelBack + toeLength)) - options.soleThickness,
        yBottom: 0,
      },
      {
        z: heelFrontZ,
        xHalf: options.heelWidth * 0.5 * 0.80,
        yTop: bottomAtZ(table, heelFrontZ) - options.soleThickness,
        yBottom: 0,
      },
    ])
    : null;

  // 靴筒：中线在踝点正上方，三站（踝口 → 小腿最粗 → 筒口）。
  // 第一站**扎进鞋面**里（y 只到 10 mm），这样衔接处不会漏缝，也不需要在鞋面上开洞。
  const shaftHeight = options.shaftHeight ?? 0;
  const shaftDepth = options.shaftDepth ?? 0.11;
  const shaftTopWidth = options.shaftTopWidth ?? 0.10;
  const shaft = shaftHeight > 0.02
    ? sweepGeometry({
      spine: [
        [0, 0.010, 0],
        [0, shaftHeight * 0.58, 0.004],
        [0, shaftHeight, 0.007],
      ],
      radii: [
        [options.heelWidth * 0.30, options.heelWidth * 0.52],
        [shaftDepth * 0.5 * 1.04, shaftTopWidth * 0.5 * 1.06],
        [shaftDepth * 0.46, shaftTopWidth * 0.5],
      ],
      sides: options.sections,
      refine: options.refine ?? 2,
      capStart: true,
      capEnd: true,
      widthAxis: "x",
    })
    : null;

  const parts = shaft ? [upper, sole, ...(heelBlock ? [heelBlock] : []), shaft]
    : [upper, sole, ...(heelBlock ? [heelBlock] : [])];
  return mergeGeometries(parts);
}