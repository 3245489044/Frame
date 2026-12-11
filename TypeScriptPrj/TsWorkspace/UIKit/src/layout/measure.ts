/**
 * 文本度量。
 *
 * 布局要算"这段字占多宽"才能做居中和自适应，但 Node 里没有字体引擎。
 * 这里给一个**确定性估算器**：同字号同字体 → 同宽度，测试与烘焙脚本才会稳定。
 * 浏览器里由 `dom.ts` 注入 canvas 实测版本，估算器只做兜底。
 */

import type { UiMeasure, UiMeasureFont } from '../spec/types.js';

/** 半角字符宽度系数（等宽字体下所有字符同宽；全角字符不受此影响）。 */
function charFactor(char: string, monospace: boolean): number {
  const code = char.codePointAt(0) ?? 0;
  // CJK / 全角标点 / 假名：占一个全角。等宽字体对 CJK 也是 1em，不能按半角系数算。
  if (code >= 0x1100 && (code <= 0x115f || (code >= 0x2e80 && code <= 0xa4cf) || (code >= 0xac00 && code <= 0xd7a3)
    || (code >= 0xf900 && code <= 0xfaff) || (code >= 0xfe30 && code <= 0xfe4f) || (code >= 0xff00 && code <= 0xff60)
    || (code >= 0xffe0 && code <= 0xffe6) || (code >= 0x20000 && code <= 0x3fffd))) {
    return 1;
  }
  if (monospace) return 0.6;
  if (char === ' ') return 0.3;
  if ('iIl1.,:;|![](){}\'`'.includes(char)) return 0.35;
  if (char >= 'A' && char <= 'Z') return 0.68;
  if (char >= '0' && char <= '9') return 0.6;
  return 0.56;
}

export function estimateWidth(text: string, font: UiMeasureFont): number {
  const monospace = /mono|consolas|courier/i.test(font.family);
  let width = 0;
  for (const char of text) width += charFactor(char, monospace) * font.size;
  return width;
}

/** 缺省估算器：确定性、无外部依赖。 */
export const estimateMeasure: UiMeasure = (text, font) => estimateWidth(text, font);

export interface WrappedText {
  readonly lines: readonly string[];
  /** 是否因 `maxLines` 被截断。 */
  readonly truncated: boolean;
}

/**
 * 按可用宽度折行。ASCII 单词优先在空格处断，CJK 逐字断——和浏览器行为接近，
 * 但这里只需要"宽高够用"，不追求逐像素一致。
 */
export function wrapText(
  text: string,
  maxWidth: number,
  font: UiMeasureFont,
  measure: UiMeasure,
  maxLines = 3,
): WrappedText {
  if (text === '') return { lines: [''], truncated: false };
  const lines: string[] = [];
  let current = '';
  const flush = (): void => {
    if (current !== '') {
      lines.push(current);
      current = '';
    }
  };
  const tokens = text.match(/[\u2e80-\u9fff\uac00-\ud7a3]|[^\s\u2e80-\u9fff\uac00-\ud7a3]+|\s+/g) ?? [];
  for (const token of tokens) {
    const candidate = current + token;
    if (current !== '' && measure(candidate, font) > maxWidth) {
      flush();
      if (token.trim() === '') continue;
      current = token;
    } else {
      current = candidate;
    }
    // 单个 token 本身超宽：按字符硬切
    while (measure(current, font) > maxWidth && [...current].length > 1) {
      const chars = [...current];
      let cut = chars.length - 1;
      while (cut > 1 && measure(chars.slice(0, cut).join(''), font) > maxWidth) cut--;
      lines.push(chars.slice(0, cut).join(''));
      current = chars.slice(cut).join('');
    }
  }
  flush();
  if (lines.length === 0) lines.push('');
  // 折行时行尾的空格不该占位：预览里会读成"莫名缩进"。
  const trimmed = lines.map((line) => line.replace(/\s+$/u, ''));
  if (trimmed.length > maxLines) {
    return { lines: trimmed.slice(0, maxLines), truncated: true };
  }
  return { lines: trimmed, truncated: false };
}