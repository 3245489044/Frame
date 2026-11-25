/**
 * float32 纪律：C# 内核所有 `float` 运算在这里显式收敛，
 * 禁止让 JS double 直接参与与 C# 对拍的路径。
 */
export const f32 = Math.fround;

export const f32Add = (a: number, b: number): number => Math.fround(a + b);
export const f32Sub = (a: number, b: number): number => Math.fround(a - b);
export const f32Mul = (a: number, b: number): number => Math.fround(a * b);
export const f32Div = (a: number, b: number): number => Math.fround(a / b);

export function f32Clamp(value: number, min: number, max: number): number {
  if (value < min) return min;
  if (value > max) return max;
  return value;
}

export function f32Clamp01(value: number): number {
  return f32Clamp(value, 0, 1);
}

/** C# `(int)(x)` 语义：向零截断。 */
export function truncToInt(value: number): number {
  return Math.trunc(value);
}

/** 0..255 夹取后取整（对应 C# `(byte)Math.Clamp((int)x, 0, 255)`）。 */
export function clampByte(value: number): number {
  const truncated = Math.trunc(value);
  if (truncated < 0) return 0;
  if (truncated > 255) return 255;
  return truncated;
}
