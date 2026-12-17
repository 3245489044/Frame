/**
 * 铺排标量纯函数（纯函数，零依赖）。
 *
 * 口径：span / piece 非正时返回 0；件宽只会 ≤ 名义件宽——宁可轻微叠压，也不留缝。
 */

/** 一段 span 内可铺多少件；span 或 piece 非正时返回 0。 */
export function tileCount(span: number, piece: number): number {
  if (span <= 0 || piece <= 0) return 0;
  return Math.floor(span / piece);
}

/**
 * 一段 span 内铺排几件 + 步距。
 * 步距 = span / 件数；至少 1 件，piece 取 0.2 下限避免除零。
 */
export function tile(span: number, piece: number): { count: number; step: number } {
  const count = Math.max(1, Math.ceil(span / Math.max(0.2, piece) - 0.01));
  return { count, step: span / count };
}
