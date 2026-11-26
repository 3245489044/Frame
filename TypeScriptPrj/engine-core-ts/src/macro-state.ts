/**
 * C# `Card.Voxel.MacroState` 的 TS 对等实现（密度 + RGB 与 RGBA 投影）。
 */
import type { MacroState } from './contract.generated.js';
import { MACRO_DENSITY_THRESHOLD } from './contract.generated.js';
import { clampByte, f32, f32Mul } from './float.js';

/** 与 C# `MacroState.DensityThreshold` 同值（按 float32 口径比较）。 */
export const DENSITY_THRESHOLD = f32(MACRO_DENSITY_THRESHOLD);

/** 构造时把输入收敛到 float32，保证与 C# 的 `float` 字段同值。 */
export function macroState(density: number, r: number, g: number, b: number): MacroState {
  return { density: f32(density), r: f32(r), g: f32(g), b: f32(b) };
}

export function isMacroEmpty(state: MacroState): boolean {
  return state.density <= DENSITY_THRESHOLD;
}

const HALF = f32(0.5);
const RED_THRESHOLD = f32(0.4);
const GREEN_THRESHOLD = f32(0.25);

export function macroSymbol(state: MacroState): string {
  if (state.density < HALF) return ' ';
  if (state.b > HALF) return '~';
  if (state.r > RED_THRESHOLD) return '#';
  if (state.g > GREEN_THRESHOLD) return '@';
  return '%';
}

/** 写入 RGBA 四字节（空单元 alpha=0）——`MacroState → 像素` 的唯一投影。 */
export function writeRgba(state: MacroState, rgba: Uint8Array): void {
  if (rgba.length < 4) throw new Error('RGBA 缓冲不足 4 字节');
  rgba[0] = clampByte(f32Mul(state.r, 255));
  rgba[1] = clampByte(f32Mul(state.g, 255));
  rgba[2] = clampByte(f32Mul(state.b, 255));
  rgba[3] = isMacroEmpty(state) ? 0 : 255;
}
