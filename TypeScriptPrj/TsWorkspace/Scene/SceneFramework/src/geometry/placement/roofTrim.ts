/**
 * 屋顶框架 · 坡板裁切收边（trim）几何契约（纯函数，零 THREE / 零 DOM 依赖）。
 *
 * 顶道裁切（`RoofPanelNode.trimmed`）只声明「沿坡保留檐侧的比例」，不缩放件；
 * 裁切平面沿件局部坡轴（slopeAxis），檐侧保留、脊侧丢弃：
 *   cut = eaveCoord + (ridgeCoord − eaveCoord) · keep
 * 渲染层在件局部（未乘 scaleU 的模型原点空间）按 `{ axis, cut, side, shift }` 裁三角网格并回中，
 * 布局 / 审计层用同一份计算得到裁后占地、高度与世界中心位移，保证「视觉裁到哪，记账记到哪」。
 */

import { footprintAtYaw } from '../../math/yaw.js';

const EPS = 1e-9;

/** 裁切所需的最小坡板契约（与 `PieceRoofMetric`、产品 `SlopeContract` 结构兼容）。 */
export interface RoofTrimContract {
  readonly slopeAxis: 'u' | 'v';
  readonly upDir: -1 | 1;
  readonly preSlanted: boolean;
  readonly run: number;
  readonly rise: number;
  readonly pitch: number;
  readonly spanU: number;
  readonly anchor: {
    readonly origin: readonly [number, number, number];
    readonly eavePoint: readonly [number, number, number];
    readonly ridgePoint: readonly [number, number, number];
  };
}

export interface RoofTrimInput {
  /** 坡板实测契约（必须带完整 anchor）。 */
  readonly roof: RoofTrimContract;
  /** 件局部包围盒尺寸 [沿 x 宽, 高, 沿 z 深]（米，未乘 scaleU）。 */
  readonly size: readonly [number, number, number];
  /** 沿坡保留檐侧比例 (0, 1)（= 顶道实际覆盖进深 / 件全坡进深）。 */
  readonly keep: number;
  /** 件世界偏航（与 footprintAtYaw / three rotation.y 同口径）。 */
  readonly yaw: number;
  /** 局部 u 单轴缩放（CCF scaleU；缺省 1）。 */
  readonly scaleU?: number;
  /** 局部俯仰残差（frame.pitch；缺省 0）。 */
  readonly pitch?: number;
}

export interface RoofTrimGeometry {
  /** 沿坡保留比例（0 < keep < 1）。 */
  readonly keep: number;
  /** 局部坡轴：'u' = x 轴，'v' = z 轴。 */
  readonly axis: 'u' | 'v';
  /** 件局部坡轴切面坐标（未乘 scaleU；`side` 指定保留侧）。 */
  readonly cut: number;
  /** 'hi' = 保留 coord ≥ cut；'lo' = 保留 coord ≤ cut。 */
  readonly side: 'hi' | 'lo';
  /**
   * 裁后局部水平包围盒中心相对原点的位移 [dx, dz]（件局部、未乘 scaleU）。
   * 渲染层裁剪后需把顶点减去该位移（几何回中），使实例位置 = 裁后中心。
   */
  readonly shift: readonly [number, number];
  /** 裁后世界水平中心位移 [du, dv]（已含 scaleU 与 yaw 旋转，= 旋转后的 shift）。 */
  readonly worldShift: { readonly u: number; readonly v: number };
  /** 裁后占地（世界朝向，footprintAtYaw 口径）。 */
  readonly footprint: readonly [number, number];
  /** 裁后高度（米，底面到顶）。 */
  readonly height: number;
}

/** 局部水平偏移按 Y 偏航旋转到世界 (u, v)（与 three rotation.y / roof.ts rotateLocal 同向）。 */
function rotateYawOffset(dx: number, dz: number, yaw: number): { readonly u: number; readonly v: number } {
  const c = Math.cos(yaw);
  const s = Math.sin(yaw);
  return { u: dx * c + dz * s, v: -dx * s + dz * c };
}

/**
 * 计算坡板裁切收边几何。keep ≥ 1（不裁）或契约无效返回 undefined。
 * 高度按「竖向厚度 + 剩余坡升」折算：thickness = max(0, height − rise)，height' = thickness + rise · keep。
 */
export function roofTrimGeometry(input: RoofTrimInput): RoofTrimGeometry | undefined {
  const { roof, size, yaw } = input;
  const keep = input.keep;
  if (!(keep > EPS) || keep >= 1 - EPS) return undefined;
  if (!roof.preSlanted || roof.slopeAxis !== 'v' && roof.slopeAxis !== 'u') return undefined;
  const axis: 'u' | 'v' = roof.slopeAxis;
  const axisIdx = axis === 'u' ? 0 : 2;
  const eaveC = roof.anchor.eavePoint[axisIdx]!;
  const ridgeC = roof.anchor.ridgePoint[axisIdx]!;
  const full = ridgeC - eaveC;
  if (!(Math.abs(full) > EPS)) return undefined;

  const cut = eaveC + full * keep;
  // 檐侧保留：脊向沿坡轴负方向（ridgeC < eaveC）时保留较大坐标一侧。
  const side: 'hi' | 'lo' = full < 0 ? 'hi' : 'lo';

  const sx = Math.max(0, size[0]);
  const sy = Math.max(0, size[1]);
  const sz = Math.max(0, size[2]);
  if (!(sx > EPS) || !(sz > EPS)) return undefined;
  const scaleU = input.scaleU !== undefined && Number.isFinite(input.scaleU) && input.scaleU > 0 ? input.scaleU : 1;

  // 件局部包围盒（以件原点为基准；origin 为归一化包围盒原点位置 [u, y, v]）。
  const origin = roof.anchor.origin;
  const ox = Number.isFinite(origin[0]) ? origin[0] : 0.5;
  const oz = Number.isFinite(origin[2]) ? origin[2] : 0.5;
  const lo = [ -ox * sx, -oz * sz ];
  const hi = [ (1 - ox) * sx, (1 - oz) * sz ];
  // axisIdx 0 → index 0 (x)；2 → index 1 (z)
  const bi = axis === 'u' ? 0 : 1;
  const oldLo = lo[bi]!;
  const oldHi = hi[bi]!;
  const newLo = side === 'hi' ? Math.max(oldLo, cut) : oldLo;
  const newHi = side === 'hi' ? oldHi : Math.min(oldHi, cut);
  const newLen = Math.max(0, newHi - newLo);
  const oldLen = Math.max(EPS, oldHi - oldLo);
  if (!(newLen > EPS)) return undefined;
  const deltaAlong = (newLo + newHi) / 2 - (oldLo + oldHi) / 2;

  const localW = axis === 'u' ? newLen : oldLen;
  const localD = axis === 'v' ? newLen : oldLen;
  const dxUnscaled = axis === 'u' ? deltaAlong : 0;
  const dzUnscaled = axis === 'v' ? deltaAlong : 0;

  // 世界中心位移：局部 x 轴先受 scaleU 缩放（实例 scale.x），再按 yaw 旋转。
  const dxScaled = dxUnscaled * scaleU;
  const worldShift = rotateYawOffset(dxScaled, dzUnscaled, yaw);

  const footprint = footprintAtYaw([localW * scaleU, localD], yaw);
  const thickness = Math.max(0, sy - Math.max(0, roof.rise));
  const height = Math.min(sy, thickness + Math.max(0, roof.rise) * keep);

  void input.pitch;
  return {
    keep,
    axis,
    cut,
    side,
    shift: [dxUnscaled, dzUnscaled],
    worldShift,
    footprint,
    height,
  };
}