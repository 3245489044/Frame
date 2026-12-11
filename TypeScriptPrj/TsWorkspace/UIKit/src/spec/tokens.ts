/**
 * token 解析：配方里只写 token 名，具体数值在这里收敛。
 *
 * 这一层存在的理由和建模侧的「材质槽」一样：颜色/间距/字级如果散落在每个节点里，
 * 改一次品牌色要全仓搜 `#79e2c4`，而且多视口下必然出现"某处字大了 1px"。
 * 所以：**配方引用 token，解析只在 tokens.ts**。
 */

import type { ColorToken, ImageRef, Length, UiData, UiNumberRef, UiStyle, UiTheme, UiTypeToken } from './types.js';
import { DEFAULT_FONT_SIZE, DEFAULT_FONT_WEIGHT, lineHeightOf } from './constants.js';

export interface ParsedLength {
  readonly mode: 'auto' | 'fill' | 'px' | 'pct';
  readonly value: number;
}

const AUTO: ParsedLength = { mode: 'auto', value: 0 };

/**
 * 长度语法：
 * - `24` / `'24px'` → 24px
 * - `'50%'` → 父容器内容区的 50%
 * - `'fill'` → 吃掉主轴剩余
 * - `'sp:2'` → 间距刻度第 2 档
 * - `'rad:1'` → 圆角刻度第 1 档
 * - `'stroke:0'` → 描边刻度第 0 档
 */
export function parseLength(value: Length | undefined, theme: UiTheme): ParsedLength {
  if (value === undefined || value === null) return AUTO;
  if (typeof value === 'number') {
    return Number.isFinite(value) ? { mode: 'px', value } : AUTO;
  }
  const text = value.trim();
  if (text === '' || text === 'auto') return AUTO;
  if (text === 'fill') return { mode: 'fill', value: 0 };
  if (text.startsWith('sp:')) return { mode: 'px', value: space(theme, Number(text.slice(3))) };
  if (text.startsWith('rad:')) return { mode: 'px', value: radius(theme, Number(text.slice(4))) };
  if (text.startsWith('stroke:')) return { mode: 'px', value: stroke(theme, Number(text.slice(7))) };
  if (text.endsWith('%')) {
    return { mode: 'pct', value: Number(text.slice(0, -1)) / 100 };
  }
  if (text.endsWith('px')) return { mode: 'px', value: Number(text.slice(0, -2)) };
  const numeric = Number(text);
  return Number.isFinite(numeric) ? { mode: 'px', value: numeric } : AUTO;
}

/** 间距刻度；越界时夹到最近一档，门禁会单独报 `ui/unknown-token`。 */
export function space(theme: UiTheme, index: number): number {
  const table = theme.space;
  if (table.length === 0) return 0;
  const clamped = Math.min(table.length - 1, Math.max(0, Math.round(index)));
  return table[clamped] ?? 0;
}

export function radius(theme: UiTheme, index: number): number {
  const table = theme.radius;
  if (table.length === 0) return 0;
  return table[Math.min(table.length - 1, Math.max(0, Math.round(index)))] ?? 0;
}

export function stroke(theme: UiTheme, index: number): number {
  const table = theme.stroke;
  if (table.length === 0) return 0;
  return table[Math.min(table.length - 1, Math.max(0, Math.round(index)))] ?? 0;
}

/** 字级；未登记的 token 回落到 `body`，再由门禁报错（布局不能因为缺 token 直接崩）。 */
export function typeToken(theme: UiTheme, name: string | undefined): UiTypeToken & { readonly line: number } {
  const key = name ?? 'body';
  const token = theme.type[key] ?? theme.type.body ?? { size: DEFAULT_FONT_SIZE };
  return {
    ...token,
    size: token.size,
    line: token.line ?? lineHeightOf(token.size),
    weight: token.weight ?? DEFAULT_FONT_WEIGHT,
    spacing: token.spacing ?? 0,
    family: token.family ?? theme.font,
  };
}

export interface Rgba {
  readonly r: number;
  readonly g: number;
  readonly b: number;
  readonly a: number;
}

/** 只认 `#rgb` / `#rrggbb` / `#rrggbbaa` / `rgb()` / `rgba()`；其余返回 null（门禁报不可解析）。 */
export function parseColor(css: string): Rgba | null {
  const text = css.trim();
  if (text.startsWith('#')) {
    const hex = text.slice(1);
    if (hex.length === 3) {
      const r = Number.parseInt(hex[0] + hex[0], 16);
      const g = Number.parseInt(hex[1] + hex[1], 16);
      const b = Number.parseInt(hex[2] + hex[2], 16);
      return Number.isFinite(r) ? { r, g, b, a: 1 } : null;
    }
    if (hex.length === 6 || hex.length === 8) {
      const r = Number.parseInt(hex.slice(0, 2), 16);
      const g = Number.parseInt(hex.slice(2, 4), 16);
      const b = Number.parseInt(hex.slice(4, 6), 16);
      const a = hex.length === 8 ? Number.parseInt(hex.slice(6, 8), 16) / 255 : 1;
      return Number.isFinite(r) && Number.isFinite(g) && Number.isFinite(b) ? { r, g, b, a } : null;
    }
    return null;
  }
  const match = /^rgba?\(([^)]+)\)$/i.exec(text);
  if (!match) return null;
  const parts = match[1].split(',').map((part) => Number(part.trim()));
  if (parts.length < 3 || parts.some((value) => !Number.isFinite(value))) return null;
  return { r: parts[0], g: parts[1], b: parts[2], a: parts[3] ?? 1 };
}

/** 把带透明度的前景压到背景上，得到实际看到的颜色。 */
export function composite(fg: Rgba, bg: Rgba): Rgba {
  const a = fg.a + bg.a * (1 - fg.a);
  if (a <= 0) return { r: 0, g: 0, b: 0, a: 0 };
  return {
    r: (fg.r * fg.a + bg.r * bg.a * (1 - fg.a)) / a,
    g: (fg.g * fg.a + bg.g * bg.a * (1 - fg.a)) / a,
    b: (fg.b * fg.a + bg.b * bg.a * (1 - fg.a)) / a,
    a,
  };
}

function luminance(color: Rgba): number {
  const channel = (value: number): number => {
    const v = value / 255;
    return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(color.r) + 0.7152 * channel(color.g) + 0.0722 * channel(color.b);
}

/** WCAG 对比度：1（同色）..21（黑白）。 */
export function contrastRatio(a: Rgba, b: Rgba): number {
  const la = luminance(a);
  const lb = luminance(b);
  const hi = Math.max(la, lb);
  const lo = Math.min(la, lb);
  return (hi + 0.05) / (lo + 0.05);
}

/** 数值引用：静态数字，或从数据取值后按 `scale`/`offset` 换算。取不到时回退 `fallback`。 */
export function numberValue(ref: UiNumberRef | undefined, data: UiData): number | undefined {
  if (ref === undefined) return undefined;
  if (typeof ref === 'number') return Number.isFinite(ref) ? ref : undefined;
  const raw = readPath(data, ref.bind);
  const numeric = typeof raw === 'number' ? raw : Number(raw);
  if (!Number.isFinite(numeric)) return ref.fallback;
  return numeric * (ref.scale ?? 1) + (ref.offset ?? 0);
}

export function readPath(data: UiData | undefined, path: string): unknown {
  // 路径来自配方/样式，会是 `undefined`（例如把 `border` 写成对象却漏了 `bind`）。
  // 这种写法该由门禁报，不能让它抛异常把整屏烘焙打断。
  if (!data || typeof path !== 'string') return undefined;
  let cursor: unknown = data;
  for (const segment of path.split('.')) {
    if (cursor === null || cursor === undefined) return undefined;
    if (typeof cursor !== 'object') return undefined;
    cursor = (cursor as Record<string, unknown>)[segment];
  }
  return cursor;
}

/** 颜色解析：token 名 → 主题色；带 `bind` 的按数据值查映射（映射值同样是 token）。 */
export function color(
  value: ColorToken | undefined,
  theme: UiTheme,
  data?: UiData,
): string | undefined {
  if (value === undefined) return undefined;
  if (typeof value === 'string') return theme.colors[value] ?? value;
  const key = readPath(data, value.bind);
  const name = key === undefined || key === null ? '' : String(key);
  const mapped = value.map[name] ?? value.fallback;
  if (mapped === undefined) return undefined;
  return theme.colors[mapped] ?? mapped;
}

/** 背景图引用：静态字符串直接用；带 `bind` 的从数据取，取不到回退 `fallback`。 */
export function imageValue(
  value: ImageRef | undefined,
  data?: UiData,
): string | undefined {
  if (value === undefined) return undefined;
  if (typeof value === 'string') return value;
  const raw = readPath(data, value.bind);
  if (typeof raw === 'string' && raw.length > 0) return raw;
  return value.fallback;
}

/** 样式里可能引用 token：字级、圆角、描边宽度都在这里落到具体值。 */
export function radiusOf(style: UiStyle | undefined, theme: UiTheme): number | undefined {
  if (!style?.radius) return undefined;
  const parsed = parseLength(style.radius, theme);
  return parsed.mode === 'px' ? parsed.value : undefined;
}

export function formatValue(value: unknown, format: string | undefined): string {
  if (value === undefined || value === null) return '';
  const numeric = typeof value === 'number' ? value : Number(value);
  switch (format) {
    case 'int':
      return Number.isFinite(numeric) ? String(Math.round(numeric)) : '';
    case 'pad2':
      return Number.isFinite(numeric) ? String(Math.round(numeric)).padStart(2, '0') : '';
    case 'percent':
      return Number.isFinite(numeric) ? String(Math.round(numeric * 100)) : '';
    case 'fixed1':
      return Number.isFinite(numeric) ? numeric.toFixed(1) : '';
    case 'ratio':
      return Number.isFinite(numeric) ? numeric.toFixed(2) : '';
    case 'clock': {
      if (!Number.isFinite(numeric)) return '';
      const total = Math.max(0, Math.ceil(numeric));
      const minutes = Math.floor(total / 60);
      const seconds = total % 60;
      return `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;
    }
    default:
      return typeof value === 'string' ? value : String(value);
  }
}