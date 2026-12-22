/**
 * 通用算子 `ops.displace`（B1-5）：沿顶点法线的高度位移（保持三角数）。
 *
 * 两个分项可单用或叠加（位移相加后再重算法线）：
 *   - `ripple{ amplitude, cycles, phase? }`：正弦位移，相位取 `uv.x` —— 直接走 `applyRipple`（与老键 `ripple` 同一实现）；
 *   - `noise{ amplitude, freq, octaves, seed? }`：三维值噪声 fbm 位移，复用材质图 `noise3d` 同一内核
 *     `noise3dFbm`（scene-framework 导出），位移量 = (fbm(x·freq, y·freq, z·freq, octaves, seed) − 0.5) · 2 · amplitude。
 *
 * 约束：`ripple` 需要 `normal + uv`；`noise` 需要 `normal`（缺法线直接报 `ops/param-invalid`，不偷偷补零）。
 */

import * as THREE from "three";
import { applyNormals } from "./normals.js";
import { noise3dFbm } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { applyRipple } from "../post/surface.js";

export interface DisplaceRippleOptions {
  readonly amplitude: number;
  readonly cycles: number;
  readonly phase?: number;
}

export interface DisplaceNoiseOptions {
  readonly amplitude: number;
  /** 噪声频率（周期 / 米）：值越大特征越细。 */
  readonly freq: number;
  /** fbm 八度数：1..3（与材质图 noise3d 同上限）。 */
  readonly octaves: number;
  readonly seed?: number;
}

export interface DisplaceOpOptions {
  readonly ripple?: DisplaceRippleOptions;
  readonly noise?: DisplaceNoiseOptions;
}

export interface DisplaceStats {
  readonly ripple: { readonly amplitude: number; readonly cycles: number; readonly phase: number } | null;
  readonly noise: { readonly amplitude: number; readonly freq: number; readonly octaves: number; readonly seed: number } | null;
  readonly vertices: number;
  /** 单顶点最大绝对位移（米）。 */
  readonly maxOffset: number;
}

const NOISE_MAX_OCTAVES = 3;

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

function checkAmplitude(value: unknown, field: string): number {
  if (typeof value !== "number" || !Number.isFinite(value) || !(value > 0) || value > 1) {
    fail("ops/param-invalid", `ops.displace.${field}.amplitude 必须是 (0, 1] 的有限数（米）`, { amplitude: value });
  }
  return value;
}

/** 施加 `ops.displace`：先叠加位移（ripple + noise），再按新位置重算法线。 */
export function applyDisplaceOp(geometry: THREE.BufferGeometry, options: DisplaceOpOptions = {}): THREE.BufferGeometry {
  const ripple = options.ripple;
  const noise = options.noise;
  if (!ripple && !noise) return geometry;

  if (ripple) {
    checkAmplitude(ripple.amplitude, "ripple");
    if (!Number.isFinite(ripple.cycles) || ripple.cycles < 1 || ripple.cycles > 48) {
      fail("ops/param-invalid", "ops.displace.ripple.cycles 必须是 1..48 的有限数", { cycles: ripple.cycles });
    }
    if (ripple.phase !== undefined && (!Number.isFinite(ripple.phase) || ripple.phase < 0 || ripple.phase > 1)) {
      fail("ops/param-invalid", "ops.displace.ripple.phase 必须是 [0, 1] 的有限数", { phase: ripple.phase });
    }
  }
  if (noise) {
    checkAmplitude(noise.amplitude, "noise");
    if (!Number.isFinite(noise.freq) || !(noise.freq > 0) || noise.freq > 64) {
      fail("ops/param-invalid", "ops.displace.noise.freq 必须是 (0, 64] 的有限数（周期/米）", { freq: noise.freq });
    }
    if (!Number.isInteger(noise.octaves) || noise.octaves < 1 || noise.octaves > NOISE_MAX_OCTAVES) {
      fail("ops/param-invalid", `ops.displace.noise.octaves 必须是 1..${NOISE_MAX_OCTAVES} 的整数`, { octaves: noise.octaves });
    }
    if (noise.seed !== undefined && (!Number.isInteger(noise.seed) || Math.abs(noise.seed) > 2147483647)) {
      fail("ops/param-invalid", "ops.displace.noise.seed 必须是 int32 整数", { seed: noise.seed });
    }
  }

  // 只有 ripple：整条复用 applyRipple（同一实现、同一错误码口径 surface/ripple-input 转 ops/param-invalid）。
  if (ripple && !noise) {
    let result: THREE.BufferGeometry;
    try {
      result = applyRipple(geometry, { amplitude: ripple.amplitude, cycles: ripple.cycles, phase: ripple.phase ?? 0 });
    } catch (error) {
      if (error instanceof SceneBakeError) {
        fail("ops/param-invalid", "ops.displace.ripple 需要 normal 与 uv 属性（U 取自 uv.x）", { cause: error.message });
      }
      throw error;
    }
    // 统计实际最大位移（按 uv.x 求 sin；不写死 = amplitude：网格采样点可能正好落在零点上）。
    const uvOut = result.getAttribute("uv");
    let maxOffset = 0;
    if (uvOut) {
      const phase = ripple.phase ?? 0;
      for (let i = 0; i < uvOut.count; i += 1) {
        const u = uvOut.getX(i);
        const value = Math.abs(Math.sin((u * ripple.cycles + phase) * Math.PI * 2) * ripple.amplitude);
        if (value > maxOffset) maxOffset = value;
      }
    }
    result.userData = {
      ...result.userData,
      displaceStats: {
        ripple: { amplitude: ripple.amplitude, cycles: ripple.cycles, phase: ripple.phase ?? 0 },
        noise: null,
        vertices: result.getAttribute("position").count,
        maxOffset,
      } satisfies DisplaceStats,
    };
    return result;
  }

  const normalAttr = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  const uvAttr = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const posAttr = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!posAttr) fail("ops/param-invalid", "ops.displace 需要 position 属性");
  if (!normalAttr) fail("ops/param-invalid", "ops.displace 需要 normal 属性");
  if (ripple && !uvAttr) fail("ops/param-invalid", "ops.displace.ripple 需要 uv 属性（U 取自 uv.x）");

  const out = geometry.clone();
  const position = out.getAttribute("position") as THREE.BufferAttribute;
  const count = position.count;
  // 位移沿「原法线」：先拷出法线分量，避免写位置时相互影响。
  const nx = new Float64Array(count);
  const ny = new Float64Array(count);
  const nz = new Float64Array(count);
  for (let i = 0; i < count; i += 1) {
    nx[i] = normalAttr.getX(i);
    ny[i] = normalAttr.getY(i);
    nz[i] = normalAttr.getZ(i);
  }
  const seed = noise?.seed ?? 0;
  let maxOffset = 0;
  for (let i = 0; i < count; i += 1) {
    let offset = 0;
    if (ripple) {
      const u = uvAttr!.getX(i);
      offset += Math.sin((u * ripple.cycles + (ripple.phase ?? 0)) * Math.PI * 2) * ripple.amplitude;
    }
    if (noise) {
      const x = position.getX(i);
      const y = position.getY(i);
      const z = position.getZ(i);
      const f = noise3dFbm(x * noise.freq, y * noise.freq, z * noise.freq, noise.octaves, seed);
      offset += (f - 0.5) * 2 * noise.amplitude;
    }
    const abs = Math.abs(offset);
    if (abs > maxOffset) maxOffset = abs;
    position.setXYZ(i, position.getX(i) + nx[i]! * offset, position.getY(i) + ny[i]! * offset, position.getZ(i) + nz[i]! * offset);
  }
  position.needsUpdate = true;
  const shaded = applyNormals(out, { autoSmooth: false });

  const stats: DisplaceStats = {
    ripple: ripple ? { amplitude: ripple.amplitude, cycles: ripple.cycles, phase: ripple.phase ?? 0 } : null,
    noise: noise ? { amplitude: noise.amplitude, freq: noise.freq, octaves: noise.octaves, seed } : null,
    vertices: count,
    maxOffset,
  };
  shaded.userData = { ...shaded.userData, displaceStats: stats };
  return shaded;
}