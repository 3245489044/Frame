/**
 * 布局求解：**纯函数，输入配方 + 数据 + 视口，输出一串绝对矩形**。
 *
 * 为什么不用浏览器的 flex：门禁、预览页、测试都要在没有浏览器的环境里得到同一份结果。
 * 把"排版"变成算术之后，`ui/overflow`、`ui/contrast`、`ui/tap-target` 才能是**判据**
 * 而不是截图上的感觉——这和建模侧把造型变成 planHash 是同一件事。
 *
 * 只实现四种流：row / column / overlay，加 list（列 + 数据）与 grid（网格式数据）。
 * 够覆盖 HUD、面板、菜单与结算；真正需要自由 canvas 绘制的场景不在这层解决。
 */

import type {
  UiData,
  UiFrame,
  UiIssue,
  UiNode,
  UiPlan,
  UiRect,
  UiMeasure,
  UiPaintStyle,
  UiScreen,
  UiStyle,
  UiTheme,
  UiCondition,
  UiTextSpec,
  UiVerdict,
} from './types.js';
import { color, formatValue, parseLength, readPath, radiusOf, space, stroke, typeToken } from './tokens.js';
import { estimateMeasure, wrapText } from './measure.js';
import { validateScreen } from './validate.js';
import { runUiGates } from './gates.js';

interface Ctx {
  readonly theme: UiTheme;
  readonly measure: UiMeasure;
  readonly translate?: (key: string) => string;
  readonly frames: UiFrame[];
  readonly issues: UiIssue[];
  order: number;
}

interface Size {
  readonly w: number;
  readonly h: number;
}

interface Pad {
  readonly top: number;
  readonly right: number;
  readonly bottom: number;
  readonly left: number;
}

interface RepeatItem {
  readonly node: UiNode;
  readonly data: UiData;
  readonly suffix: string;
}

const ZERO_PAD: Pad = { top: 0, right: 0, bottom: 0, left: 0 };

export function evalCondition(condition: UiCondition | undefined, data: UiData): boolean {
  if (!condition) return true;
  if (condition.not) return !evalCondition(condition.not, data);
  const value = readPath(data, condition.path);
  if (condition.eq !== undefined && value !== condition.eq) return false;
  if (condition.ne !== undefined && value === condition.ne) return false;
  if (condition.truthy !== undefined) {
    const truthy = value !== undefined && value !== null && value !== '' && value !== false && value !== 0;
    if (truthy !== condition.truthy) return false;
  }
  if (condition.in !== undefined && !condition.in.includes(value)) return false;
  if (condition.gt !== undefined || condition.lt !== undefined) {
    const numeric = typeof value === 'number' ? value : Number(value);
    if (!Number.isFinite(numeric)) return false;
    if (condition.gt !== undefined && !(numeric > condition.gt)) return false;
    if (condition.lt !== undefined && !(numeric < condition.lt)) return false;
  }
  return true;
}

function isVisible(node: UiNode, data: UiData): boolean {
  return evalCondition(node.visibleWhen, data);
}

function paddingOf(node: UiNode, theme: UiTheme): Pad {
  const pad = node.padding;
  if (pad === undefined) {
    const kind = node.kind ?? 'box';
    if (kind === 'button' || kind === 'input' || kind === 'select') {
      return { top: space(theme, 2), right: space(theme, 3), bottom: space(theme, 2), left: space(theme, 3) };
    }
    return ZERO_PAD;
  }
  const one = (value: unknown): number => {
    const parsed = parseLength(value as number | string, theme);
    return parsed.mode === 'px' ? parsed.value : 0;
  };
  if (Array.isArray(pad)) {
    return { top: one(pad[0]), right: one(pad[1]), bottom: one(pad[2]), left: one(pad[3]) };
  }
  const all = one(pad);
  return { top: all, right: all, bottom: all, left: all };
}

function gapOf(node: UiNode, theme: UiTheme): number {
  const parsed = parseLength(node.gap, theme);
  return parsed.mode === 'px' ? parsed.value : 0;
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

const round2 = (value: number): number => Math.round(value * 100) / 100;

function resolveStyle(node: UiNode, data: UiData): UiStyle {
  let style: UiStyle = node.style ?? {};
  for (const state of Object.values(node.states ?? {})) {
    if (evalCondition(state.when, data) && state.style) style = { ...style, ...state.style };
  }
  return style;
}

function textOf(
  spec: UiTextSpec | undefined,
  ctx: Ctx,
  data: UiData,
): { text: string; missing: boolean } {
  if (!spec) return { text: '', missing: false };
  let missing = false;
  let text = '';
  if (spec.template !== undefined) {
    text = spec.template.replace(/\{([\w.$]+)\}/g, (_, path: string) => {
      const value = readPath(data, path);
      if (value === undefined || value === null) {
        missing = true;
        return '';
      }
      return formatValue(value, spec.format);
    });
  } else if (spec.bind !== undefined) {
    const value = readPath(data, spec.bind);
    if (value === undefined || value === null) missing = true;
    text = formatValue(value, spec.format);
  } else if (spec.key !== undefined) {
    text = ctx.translate?.(spec.key) ?? spec.key;
  } else {
    text = spec.literal ?? '';
  }
  return { text: `${spec.prefix ?? ''}${text}${spec.suffix ?? ''}`, missing };
}

function paintStyle(
  node: UiNode,
  style: UiStyle,
  ctx: Ctx,
  data: UiData,
): UiPaintStyle {
  const theme = ctx.theme;
  const kind = node.kind ?? 'box';
  const type = typeToken(theme, style.font ?? defaultFont(kind));
  const bg = color(style.bg ?? (kind === 'bar' ? style.track ?? 'line' : undefined), theme, data);
  const fg = color(style.color ?? defaultColor(kind), theme, data);
  const border = color(style.border, theme, data);
  const borderWidth = style.borderWidth ?? (style.border ? stroke(theme, 0) : undefined);
  const shadow = style.shadow ? theme.shadow?.[style.shadow] : undefined;
  return {
    bg,
    color: fg,
    borderColor: border,
    borderWidth,
    radius: radiusOf(style, theme),
    opacity: style.opacity,
    fontSize: type.size,
    lineHeight: type.line,
    fontWeight: style.weight ?? type.weight,
    letterSpacing: style.spacing ?? type.spacing,
    fontFamily: type.family,
    align: style.align ?? 'left',
    shadow,
    fill: color(style.fill ?? (kind === 'bar' ? 'accent' : undefined), theme, data),
    track: color(style.track ?? (kind === 'bar' ? 'line' : undefined), theme, data),
    pointerEvents: style.pointer,
    cursor: style.cursor,
    uppercase: style.uppercase,
    ellipsis: style.ellipsis ?? true,
    clip: style.clip,
  };
}

function defaultFont(kind: string): string {
  if (kind === 'button' || kind === 'input' || kind === 'select') return 'action';
  if (kind === 'text') return 'body';
  return 'body';
}

function defaultColor(kind: string): string | undefined {
  if (kind === 'text' || kind === 'button' || kind === 'input' || kind === 'select') return 'ink';
  return undefined;
}

function fontOf(paint: UiPaintStyle): { size: number; weight: number; family: string; spacing: number } {
  return {
    size: paint.fontSize ?? 14,
    weight: paint.fontWeight ?? 400,
    family: paint.fontFamily ?? 'monospace',
    spacing: paint.letterSpacing ?? 0,
  };
}

function textWidth(text: string, paint: UiPaintStyle, ctx: Ctx): number {
  const font = fontOf(paint);
  const spacing = (paint.letterSpacing ?? 0) * font.size;
  return ctx.measure(text, font) + Math.max(0, [...text].length - 1) * spacing;
}

/** 单条/折行文本的固有尺寸（不含 padding）。 */
function textSize(node: UiNode, paint: UiPaintStyle, ctx: Ctx, data: UiData, availW: number): Size {
  const { text } = textOf(node.text, ctx, data);
  const font = fontOf(paint);
  const line = paint.lineHeight ?? font.size * 1.4;
  const spacing = (paint.letterSpacing ?? 0) * font.size;
  const widthOf = (value: string): number => ctx.measure(value, font) + Math.max(0, [...value].length - 1) * spacing;
  if (!node.text?.wrap) {
    return { w: widthOf(text), h: line };
  }
  const maxLines = node.text.maxLines ?? 3;
  const wrapped = wrapText(text, Math.max(1, availW), font, (value, f) => ctx.measure(value, f) + Math.max(0, [...value].length - 1) * spacing, maxLines);
  const maxLineWidth = wrapped.lines.reduce((max, value) => Math.max(max, widthOf(value)), 0);
  return { w: maxLineWidth, h: line * wrapped.lines.length };
}

function repeatItems(node: UiNode, data: UiData): readonly RepeatItem[] {
  if (!node.repeat) return [];
  const list = readPath(data, node.repeat.bind);
  if (!Array.isArray(list) || list.length === 0) return [];
  return list.map((entry, index) => {
    const scope = ({ ...data, item: entry, index } as UiData);
    const keyValue = node.repeat?.key ? readPath(scope, `item.${node.repeat.key}`) : index;
    return { node: node.repeat!.item, data: scope, suffix: String(keyValue) };
  });
}

/** 容器的子项：静态 `children` 在前，`repeat` 展开项在后；空列表再补一条空态文案。 */
function childrenOf(node: UiNode, data: UiData): readonly RepeatItem[] {
  const items: RepeatItem[] = (node.children ?? []).map((child) => ({ node: child, data, suffix: '' }));
  if (node.repeat) {
    const repeated = repeatItems(node, data);
    items.push(...repeated);
    if (repeated.length === 0 && node.repeat.empty) {
      items.push({
        node: { id: `${node.id}[empty]`, kind: 'text', text: node.repeat.empty },
        data,
        suffix: 'empty',
      });
    }
  }
  return items;
}

function intrinsic(node: UiNode, availW: number, availH: number, ctx: Ctx, data: UiData): Size {
  if (!isVisible(node, data)) return { w: 0, h: 0 };
  const theme = ctx.theme;
  const kind = node.kind ?? 'box';
  const pad = paddingOf(node, theme);
  const innerAvailW = Math.max(0, availW - pad.left - pad.right);
  const innerAvailH = Math.max(0, availH - pad.top - pad.bottom);
  const paint = paintStyle(node, resolveStyle(node, data), ctx, data);
  let content: Size = { w: 0, h: 0 };

  switch (kind) {
    case 'text':
      content = textSize(node, paint, ctx, data, innerAvailW);
      break;
    case 'bar':
      content = { w: 0, h: node.bar?.thickness ?? 4 };
      break;
    case 'rule':
      content = { w: 0, h: paint.borderWidth ?? stroke(theme, 0) };
      break;
    case 'spacer':
      content = { w: 0, h: 0 };
      break;
    case 'button':
    case 'input':
    case 'select': {
      const label = kind === 'button' ? textOf(node.text, ctx, data).text : '';
      const textW = label === '' ? 0 : textWidth(label, paint, ctx);
      const control = node.control;
      const minW = control?.kind === 'range' ? space(theme, 12) : control?.kind === 'select' ? space(theme, 16) : 0;
      content = {
        w: Math.max(textW, minW),
        h: paint.lineHeight ?? (paint.fontSize ?? 14) * 1.4,
      };
      break;
    }
    case 'list':
    case 'grid':
    case 'box':
    default: {
      content = flowSize(node, kind, innerAvailW, innerAvailH, ctx, data);
      break;
    }
  }

  let w = content.w + pad.left + pad.right;
  let h = content.h + pad.top + pad.bottom;
  const width = parseLength(node.width, theme);
  if (width.mode === 'px') w = width.value;
  else if (width.mode === 'pct') w = availW * width.value;
  const height = parseLength(node.height, theme);
  if (height.mode === 'px') h = height.value;
  else if (height.mode === 'pct') h = availH * height.value;
  w = clamp(w, lengthOf(node.minWidth, theme, availW, 0), lengthOf(node.maxWidth, theme, availW, Number.POSITIVE_INFINITY));
  h = clamp(h, lengthOf(node.minHeight, theme, availH, 0), lengthOf(node.maxHeight, theme, availH, Number.POSITIVE_INFINITY));
  return { w: Math.max(0, round2(w)), h: Math.max(0, round2(h)) };
}

function lengthOf(value: unknown, theme: UiTheme, base: number, fallback: number): number {
  const parsed = parseLength(value as number | string | undefined, theme);
  if (parsed.mode === 'px') return parsed.value;
  if (parsed.mode === 'pct') return base * parsed.value;
  return fallback;
}

/** 容器的内容尺寸（不含自身 padding）。 */
function flowSize(
  node: UiNode,
  kind: string,
  availW: number,
  availH: number,
  ctx: Ctx,
  data: UiData,
): Size {
  const theme = ctx.theme;
  const gap = gapOf(node, theme);
  const flow = kind === 'list' ? 'column' : kind === 'grid' ? 'grid' : node.flow ?? 'column';
  if (flow === 'grid') {
    const items = repeatItems(node, data);
    if (items.length === 0) return { w: availW, h: 0 };
    const grid = node.grid ?? {};
    const cellGap = parseLength(grid.gap ?? node.gap, theme);
    const gapPx = cellGap.mode === 'px' ? cellGap.value : 0;
    const minCell = grid.minCell ?? 64;
    const columns = Math.max(1, grid.columns ?? Math.floor((availW + gapPx) / (minCell + gapPx)));
    const cellW = grid.columns !== undefined && grid.columns > 0
      ? Math.max(0, (availW - gapPx * (columns - 1)) / columns)
      : minCell;
    const cellH = grid.cellHeight ?? Math.max(
      0,
      ...items.map((item) => intrinsic(item.node, cellW, availH, ctx, item.data).h),
    );
    const rows = Math.ceil(items.length / columns);
    return { w: availW, h: rows * cellH + Math.max(0, rows - 1) * gapPx };
  }
  const items = childrenOf(node, data);
  if (items.length === 0) return { w: 0, h: 0 };
  const sizes = items.map((item) => intrinsic(item.node, availW, availH, ctx, item.data));
  if (flow === 'row') {
    return {
      w: sizes.reduce((sum, size) => sum + size.w, 0) + gap * (items.length - 1),
      h: Math.max(...sizes.map((size) => size.h)),
    };
  }
  if (flow === 'overlay') {
    return {
      w: Math.max(...sizes.map((size) => size.w)),
      h: Math.max(...sizes.map((size) => size.h)),
    };
  }
  return {
    w: Math.max(...sizes.map((size) => size.w)),
    h: sizes.reduce((sum, size) => sum + size.h, 0) + gap * (items.length - 1),
  };
}

function frameOf(
  node: UiNode,
  key: string,
  parent: string | null,
  rect: UiRect,
  inner: UiRect,
  style: UiPaintStyle,
  ctx: Ctx,
  tag: UiFrame['tag'],
  extra: {
    text?: string;
    attrs?: Record<string, string>;
    control?: UiFrame['control'];
    pad?: readonly [number, number, number, number];
  },
): UiFrame {
  const order = ctx.order++;
  const z = node.z;
  const isLeaf = node.kind === 'text' || node.kind === 'button' || node.kind === 'input' || node.kind === 'select';
  return {
    key,
    node: node.id,
    parent,
    tag,
    order: z !== undefined ? order + z * 1000 : order,
    rect: { x: round2(rect.x), y: round2(rect.y), w: round2(rect.w), h: round2(rect.h) },
    inner: { x: round2(inner.x), y: round2(inner.y), w: round2(inner.w), h: round2(inner.h) },
    style,
    kind: node.kind ?? 'box',
    ...(isLeaf && extra.pad ? { pad: extra.pad } : {}),
    ...extra,
  };
}

function controlOf(node: UiNode, data: UiData): UiFrame['control'] | undefined {
  const control = node.control;
  if (!control) return undefined;
  const raw = control.value ? readPath(data, control.value) : undefined;
  const kind = node.kind === 'button'
    ? 'button'
    : control.kind ?? (node.kind === 'select' ? 'select' : 'text');
  const value = kind === 'range' || kind === 'text'
    ? (raw === undefined || raw === null ? '' : String(raw))
    : (raw === undefined || raw === null ? '' : String(raw));
  return {
    action: control.action,
    kind,
    value: kind === 'range' ? Number(value) || 0 : value,
    min: control.min,
    max: control.max,
    step: control.step,
    placeholder: control.placeholder,
    options: control.options,
  };
}

function place(
  node: UiNode,
  rect: UiRect,
  key: string,
  parent: string | null,
  ctx: Ctx,
  data: UiData,
): void {
  if (!isVisible(node, data)) return;
  const theme = ctx.theme;
  const kind = node.kind ?? 'box';
  const style = resolveStyle(node, data);
  const paint = paintStyle(node, style, ctx, data);
  const pad = paddingOf(node, theme);
  const inner: UiRect = {
    x: rect.x + pad.left,
    y: rect.y + pad.top,
    w: Math.max(0, rect.w - pad.left - pad.right),
    h: Math.max(0, rect.h - pad.top - pad.bottom),
  };
  const tag: UiFrame['tag'] = kind === 'button' ? 'button'
    : kind === 'input' ? 'input'
      : kind === 'select' ? 'select'
        : kind === 'text' ? 'span' : 'div';

  const control = controlOf(node, data);
  const attrs: Record<string, string> = { 'data-ui-key': key, 'data-ui-node': node.id };
  if (node.role) attrs['data-ui-role'] = node.role;
  if (control) attrs['data-ui-action'] = control.action;

  let text: string | undefined;
  if (kind === 'text' || kind === 'button') {
    const resolved = textOf(node.text, ctx, data);
    if (resolved.missing) {
      ctx.issues.push({
        code: 'ui/bind-missing', severity: 'warn', screen: '', node: node.id,
        detail: `绑定 ${node.text?.bind ?? node.text?.template ?? '?'} 在当前数据下取不到值`,
      });
    }
    text = resolved.text;
    if (node.text?.wrap && resolved.text !== '') {
      const width = Math.max(1, rect.w);
      const font = fontOf(paint);
      const spacing = (paint.letterSpacing ?? 0) * font.size;
      const wrapped = wrapText(resolved.text, width, font, (value, f) => ctx.measure(value, f) + Math.max(0, [...value].length - 1) * spacing, node.text.maxLines ?? 3);
      text = wrapped.lines.join('\n');
    }
  }

  const frame = frameOf(node, key, parent, rect, inner, paint, ctx, tag, {
    text,
    attrs,
    control,
    pad: [pad.top, pad.right, pad.bottom, pad.left],
  });
  ctx.frames.push(frame);

  if (kind === 'bar') {
    const raw = readPath(data, node.bar?.value ?? '');
    const numeric = typeof raw === 'number' ? raw : Number(raw);
    const maxRaw = node.bar?.max;
    const max = typeof maxRaw === 'string' ? Number(readPath(data, maxRaw)) : maxRaw ?? 1;
    const ratio = Number.isFinite(numeric) && max > 0 ? clamp(numeric / max, 0, 1) : 0;
    ctx.frames.push({
      key: `${key}#fill`,
      node: `${node.id}#fill`,
      parent: key,
      tag: 'div',
      order: ctx.order++,
      rect: { x: round2(inner.x), y: round2(inner.y), w: round2(inner.w * ratio), h: round2(inner.h) },
      inner: { x: round2(inner.x), y: round2(inner.y), w: round2(inner.w * ratio), h: round2(inner.h) },
      style: { bg: paint.fill, radius: paint.radius, opacity: paint.opacity, pointerEvents: 'none' },
      kind: 'box',
    });
    return;
  }

  if (kind === 'rule') {
    return;
  }

  if (kind === 'text' || kind === 'button' || kind === 'input' || kind === 'select' || kind === 'spacer') {
    return;
  }

  const flow = kind === 'list' ? 'column' : kind === 'grid' ? 'grid' : node.flow ?? 'column';
  const items = childrenOf(node, data);
  if (items.length === 0) return;

  if (flow === 'grid') {
    placeGrid(node, items, inner, key, ctx);
    return;
  }

  if (flow === 'overlay') {
    placeOverlay(items, inner, key, ctx);
    return;
  }

  const isRow = flow === 'row';
  const gap = gapOf(node, theme);
  const sizes = items.map((item) => intrinsic(item.node, inner.w, inner.h, ctx, item.data));
  const mainOf = (index: number): number => (isRow ? sizes[index].w : sizes[index].h);
  const crossOf = (index: number): number => (isRow ? sizes[index].h : sizes[index].w);
  const flexIndexes: number[] = [];
  let fixed = 0;
  items.forEach((item, index) => {
    const length = parseLength(isRow ? item.node.width : item.node.height, theme);
    const grow = item.node.grow ?? 0;
    if (grow > 0 || length.mode === 'fill') flexIndexes.push(index);
    else fixed += mainOf(index);
  });
  const available = (isRow ? inner.w : inner.h) - gap * (items.length - 1);
  const remaining = available - fixed;
  const growSum = flexIndexes.reduce((sum, index) => sum + Math.max(0.0001, items[index].node.grow ?? 1), 0);
  const justify = node.justify ?? 'start';
  let cursor = isRow ? inner.x : inner.y;
  if (flexIndexes.length === 0) {
    if (justify === 'center') cursor += Math.max(0, remaining) / 2;
    else if (justify === 'end') cursor += Math.max(0, remaining);
  }
  const between = flexIndexes.length === 0 && justify === 'between' && items.length > 1
    ? Math.max(0, remaining) / (items.length - 1)
    : 0;

  items.forEach((item, index) => {
    const flexible = flexIndexes.includes(index);
    const main = flexible && growSum > 0
      ? Math.max(0, remaining) * Math.max(0.0001, item.node.grow ?? 1) / growSum
      : mainOf(index);
    let cross = crossOf(index);
    const crossLength = parseLength(isRow ? item.node.height : item.node.width, theme);
    const align = node.align ?? 'start';
    if (crossLength.mode === 'fill' || (align === 'stretch' && crossLength.mode === 'auto')) {
      cross = isRow ? inner.h : inner.w;
    }
    let crossOffset = 0;
    if (align === 'center') crossOffset = ((isRow ? inner.h : inner.w) - cross) / 2;
    else if (align === 'end') crossOffset = (isRow ? inner.h : inner.w) - cross;
    const itemRect: UiRect = isRow
      ? { x: cursor, y: inner.y + crossOffset, w: main, h: cross }
      : { x: inner.x + crossOffset, y: cursor, w: cross, h: main };
    const itemKey = `${key}/${item.node.id}${item.suffix === '' ? '' : `#${item.suffix}`}`;
    place(item.node, itemRect, itemKey, key, ctx, item.data);
    cursor += main + gap + between;
  });
}

/**
 * overlay：所有子节点叠在同一块区域上，按九宫格锚点 + 偏移落位。
 * 没有锚点就等于左上角对齐（再叠 `offset`），要居中就写 `anchor: { x: 'center', y: 'center' }`。
 */
function placeOverlay(items: readonly RepeatItem[], inner: UiRect, key: string, ctx: Ctx): void {
  const theme = ctx.theme;
  items.forEach((item) => {
    const node = item.node;
    const size = intrinsic(node, inner.w, inner.h, ctx, item.data);
    const width = parseLength(node.width, theme);
    const height = parseLength(node.height, theme);
    const w = width.mode === 'fill' ? inner.w : size.w;
    const h = height.mode === 'fill' ? inner.h : size.h;
    const anchor = node.anchor ?? {};
    const offset = node.offset ?? {};
    let x = inner.x;
    let y = inner.y;
    if (anchor.x === 'center') x = inner.x + (inner.w - w) / 2;
    else if (anchor.x === 'right') x = inner.x + inner.w - w;
    if (anchor.y === 'center') y = inner.y + (inner.h - h) / 2;
    else if (anchor.y === 'bottom') y = inner.y + inner.h - h;
    x += anchor.dx ?? offset.x ?? 0;
    y += anchor.dy ?? offset.y ?? 0;
    const itemKey = `${key}/${node.id}${item.suffix === '' ? '' : `#${item.suffix}`}`;
    place(node, { x, y, w, h }, itemKey, key, ctx, item.data);
  });
}

function placeGrid(node: UiNode, items: readonly RepeatItem[], inner: UiRect, key: string, ctx: Ctx): void {
  const theme = ctx.theme;
  const grid = node.grid ?? {};
  const gapValue = parseLength(grid.gap ?? node.gap, theme);
  const gap = gapValue.mode === 'px' ? gapValue.value : 0;
  const minCell = grid.minCell ?? 64;
  const columns = Math.max(1, grid.columns ?? Math.floor((inner.w + gap) / (minCell + gap)));
  const cellW = Math.max(0, (inner.w - gap * (columns - 1)) / columns);
  const cellH = grid.cellHeight ?? Math.max(0, ...items.map((item) => intrinsic(item.node, cellW, inner.h, ctx, item.data).h));
  items.forEach((item, index) => {
    const column = index % columns;
    const row = Math.floor(index / columns);
    const rect: UiRect = {
      x: inner.x + column * (cellW + gap),
      y: inner.y + row * (cellH + gap),
      w: cellW,
      h: cellH,
    };
    const itemKey = `${key}/${item.node.id}#${item.suffix}`;
    place(item.node, rect, itemKey, key, ctx, item.data);
  });
}

/** 稳定哈希：FNV-1a 32 位，够做"同输入同产物"的账本。 */
export function hashPlan(input: string): string {
  let hash = 0x811c9dc5;
  for (let index = 0; index < input.length; index++) {
    hash ^= input.charCodeAt(index);
    hash = Math.imul(hash, 0x01000193);
  }
  return (hash >>> 0).toString(16).padStart(8, '0');
}

function planHash(screen: UiScreen, viewport: { w: number; h: number }, frames: readonly UiFrame[]): string {
  const payload = JSON.stringify({
    screen: screen.id,
    theme: screen.theme,
    viewport: [viewport.w, viewport.h],
    frames: frames.map((frame) => [
      frame.key, frame.tag, frame.rect.x, frame.rect.y, frame.rect.w, frame.rect.h,
      frame.style, frame.text ?? '', frame.attrs ?? {}, frame.control ?? {},
    ]),
  });
  return hashPlan(payload);
}

export function verdictOf(issues: readonly UiIssue[]): UiVerdict {
  if (issues.some((entry) => entry.severity === 'fail')) return 'fail';
  if (issues.length > 0) return 'warn';
  return 'pass';
}

export interface LayoutOptions {
  readonly viewport: { readonly w: number; readonly h: number };
  readonly data?: UiData;
  readonly measure?: UiMeasure;
  readonly translate?: (key: string) => string;
}

/**
 * 烘焙一屏：校验 → 布局 → 门禁 → 账本。
 *
 * `data` 缺省时用配方里的 `fixtures.default`；没有 fixture 的屏只能在烘焙脚本里
 * 显式给数据，否则绑定全空、门禁会报一串 `ui/bind-missing`——这是有意的。
 */
export function bakeScreen(screen: UiScreen, theme: UiTheme, options: LayoutOptions): UiPlan {
  const measure = options.measure ?? estimateMeasure;
  const data = options.data ?? screen.fixtures?.default ?? {};
  const validation = validateScreen(screen, theme);
  const ctx: Ctx = {
    theme,
    measure,
    translate: options.translate,
    frames: [],
    issues: validation.map((entry) => ({ ...entry, screen: screen.id })),
    order: 0,
  };

  const viewport = { w: Math.max(1, Math.round(options.viewport.w)), h: Math.max(1, Math.round(options.viewport.h)) };
  const root: UiNode = screen.pointer
    ? { ...screen.root, style: { pointer: screen.pointer, ...screen.root.style } }
    : screen.root;
  const rootRect: UiRect = { x: 0, y: 0, w: viewport.w, h: viewport.h };
  if (isVisible(root, data)) {
    place(root, rootRect, root.id, null, ctx, data);
  }

  const frames = ctx.frames;
  const gates = runUiGates({ screen: screen.id, theme, viewport, frames, data, measure });
  const issues = [...ctx.issues.map((entry) => ({ ...entry, screen: screen.id })), ...gates];
  return {
    screen: screen.id,
    theme: theme.id,
    viewport,
    frames,
    issues,
    verdict: verdictOf(issues),
    hash: planHash(screen, viewport, frames),
  };
}