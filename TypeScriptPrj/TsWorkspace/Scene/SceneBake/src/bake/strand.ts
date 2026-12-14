import * as THREE from "three";
import { ensureOutward } from "./shape/orientation.js";
import { rotationMinimizingFrames } from "./topology/frames.js";
import { mergeGeometries } from "./topology/merge.js";

/**
 * 板条生成器（`strandAlong`）：从一点向下垂 N 条窄片。
 *
 * 它解决的是「开襟外套 / 垂布 / 长发」这类形体：真实的垂布不是一整片，
 * 而是若干条各自下垂、宽度递减、末端外飘的板条，条与条之间的缝才是读法。
 * 早先手拼 N 个 `sweep` 的做法每次都要重算一遍脊线与截面，改一处长度就全崩；
 * 这里把「垂几条、从哪垂、垂多长、怎么飘」收成一组参数。
 *
 * 截面用旋转最小标架取样，所以即使板条带波浪、末端外飘，宽度轴也不会自己翻。
 */
export interface StrandAlongOptions {
  /** 起始点（局部坐标）。 */
  readonly origin: readonly [number, number, number];
  /** 条数。 */
  readonly count: number;
  /** 下垂长度（米）。 */
  readonly length: number;
  /** 横向总跨距（米）：最左条与最右条的起始间距。 */
  readonly spread: number;
  /** 沿 +Z 的推进（米）：0 = 全在身后，> 0 = 向身后倾。 */
  readonly depth: number;
  /** 起始宽（全额，米）。 */
  readonly width: number;
  /** 末端宽（全额，米）：小于起始宽就是收笔。 */
  readonly widthEnd: number;
  /** 片厚（米）。 */
  readonly thickness: number;
  /** 末端额外漂移（米，+Z 向后）。 */
  readonly bend: number;
  /** 纵向波浪数（0 = 直垂）。 */
  readonly waveCycles: number;
  /** 波浪振幅（米）。 */
  readonly waveAmplitude: number;
  /** 每片截面边数（≥ 4）。 */
  readonly sides: number;
  /** 纵向站数（≥ 3）。 */
  readonly stations: number;
}

const STATION_S = [0, 0.22, 0.45, 0.68, 0.86, 1] as const;

function ribbonGeometry(
  spine: readonly THREE.Vector3[],
  halfWidths: readonly number[],
  halfThickness: number,
  sides: number,
): THREE.BufferGeometry {
  const frames = rotationMinimizingFrames(spine);
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  for (let i = 0; i < spine.length; i++) {
    const frame = frames[i]!;
    const center = spine[i]!;
    const halfWidth = Math.max(1e-4, halfWidths[i]!);
    const halfThick = Math.max(1e-4, halfThickness);
    for (let j = 0; j <= sides; j++) {
      const angle = (j / sides) * Math.PI * 2;
      const cos = Math.cos(angle);
      const sin = Math.sin(angle);
      positions.push(
        center.x + frame.normal.x * halfThick * cos + frame.binormal.x * halfWidth * sin,
        center.y + frame.normal.y * halfThick * cos + frame.binormal.y * halfWidth * sin,
        center.z + frame.normal.z * halfThick * cos + frame.binormal.z * halfWidth * sin,
      );
      const nx = frame.normal.x * (cos / halfThick) + frame.binormal.x * (sin / halfWidth);
      const ny = frame.normal.y * (cos / halfThick) + frame.binormal.y * (sin / halfWidth);
      const nz = frame.normal.z * (cos / halfThick) + frame.binormal.z * (sin / halfWidth);
      const length = Math.hypot(nx, ny, nz) || 1;
      normals.push(nx / length, ny / length, nz / length);
      uvs.push(j / sides, i / (spine.length - 1));
    }
  }
  const indices: number[] = [];
  for (let i = 0; i < spine.length - 1; i++) {
    for (let j = 0; j < sides; j++) {
      const a = i * (sides + 1) + j;
      const b = a + sides + 1;
      indices.push(a, b, b + 1, a, b + 1, a + 1);
    }
  }
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  ensureOutward(geometry);
  return geometry;
}

export function strandAlongGeometry(options: StrandAlongOptions): THREE.BufferGeometry {
  if (options.count < 1) throw new Error("strandAlong.count 至少为 1");
  if (options.length <= 0) throw new Error("strandAlong.length 必须为正");
  if (options.sides < 4) throw new Error("strandAlong.sides 至少为 4");
  if (options.stations < 3) throw new Error("strandAlong.stations 至少为 3");

  const stationCount = Math.max(3, Math.round(options.stations));
  const strands: THREE.BufferGeometry[] = [];

  for (let index = 0; index < options.count; index++) {
    const k = options.count > 1 ? (2 * index) / (options.count - 1) - 1 : 0;
    const phase = k * 0.9;
    const spine: THREE.Vector3[] = [];
    const halfWidths: number[] = [];
    for (let i = 0; i < stationCount; i++) {
      const s = stationCount === 1 ? 0 : i / (stationCount - 1);
      const lateral = options.origin[0] + k * (options.spread / 2) * (0.72 + 0.40 * s);
      const y = options.origin[1] - options.length * s;
      const wave =
        options.waveCycles > 0
          ? options.waveAmplitude * Math.sin(Math.PI * 2 * options.waveCycles * s + phase)
          : 0;
      const z = options.origin[2] + options.depth * s + options.bend * s * s + wave;
      spine.push(new THREE.Vector3(lateral, y, z));
      const width = options.width + (options.widthEnd - options.width) * Math.pow(s, 1.25);
      halfWidths.push(Math.max(1e-4, width / 2));
    }
    strands.push(ribbonGeometry(spine, halfWidths, options.thickness / 2, Math.round(options.sides)));
  }

  return mergeGeometries(strands);
}
