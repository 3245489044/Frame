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
  UiGridPlace,
  UiIssue,
  UiNode,
  UiOption,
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
  UiComponents,
  UiAssets,
  UiResolvedTransform,
  UiFitSpec,
  UiRigs,
} from '../spec/types.js';
import { resolveScreen } from '../expand/components.js';
import { resolveLayers } from '../expand/layers.js';
import { resolveAsset } from '../expand/assets.js';
import {
  color,
  formatValue,
  imageValue,
  numberValue,
  parseLength,
  readPath,
  radiusOf,
  space,
  stroke,
  typeToken,
} from '../spec/tokens.js';
import { estimateMeasure, wrapText } from './measure.js';
import { fontOfPaint, textWidth, widthFn } from './text.js';
import { lineHeightRaw, DEFAULT_TRANSFORM_SCALE } from '../spec/constants.js';
import { originRatio, matrixOf, multiply, aabb, isIdentity, IDENTITY, type Mat2D } from './transform.js';
import { validateScreen } from '../check/validate.js';
import { runUiGates } from '../check/gates.js';

interface Ctx {
  readonly theme: UiTheme;
  readonly measure: UiMeasure;
  readonly translate?: (key: string) => string;
  readonly frames: UiFrame[];
  readonly issues: UiIssue[];
  /** 图片资源表：样式里的 `asset:<id>` 在这里解析成真 URL。 */
  readonly assets?: UiAssets;
  /** 当前祖先变换的累积矩阵；`place` 进出时压栈/弹栈。 */
  matrix: Mat2D;
  order: number;
}

interface Size {
  readonly w: number;
  readonly h: number;
}

/**
 * `fit` 的缩放倍数：设计盒子等比贴进槽位。
 * 取 0 表示不可用（尺寸非法/槽位塌成 0），调用方按"没有 fit"处理。
 */
function fitScaleOf(fit: UiFitSpec, slot: UiRect): number {
  if (!(fit.w > 0) || !(fit.h > 0)) return 0;
  const sx = slot.w / fit.w;
  const sy = slot.h / fit.h;
  const scale = fit.mode === 'cover' ? Math.max(sx, sy) : Math.min(sx, sy);
  return Number.isFinite(scale) && scale > 0 ? scale : 0;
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

/**
 * 响应式覆盖：视口条件成立时按声明顺序把布局/样式字段叠上去。
 * 面板三栏在窄屏切单栏只需要一条 `responsive`，不必复制整棵子树。
 */
function applyResponsive(node: UiNode, data: UiData): UiNode {
  const list = node.responsive;
  if (!list || list.length === 0) return node;
  let merged = node;
  for (const entry of list) {
    if (!evalCondition(entry.when, data)) continue;
    const { when: _when, style, ...rest } = entry;
    merged = {
      ...merged,
      ...rest,
      ...(style ? { style: { ...merged.style, ...style } } : {}),
    };
  }
  return merged;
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

/**
 * 图片取值：先按数据绑定算出字符串，再解析 `asset:<id>`。
 * 资源缺失时返回 `undefined`（该帧不画图），静态校验会报 `ui/unknown-asset`。
 */
function imageOf(spec: UiStyle['image'], data: UiData, assets?: UiAssets): string | undefined {
  const raw = imageValue(spec, data);
  const resolved = resolveAsset(raw, assets);
  return typeof resolved === 'string' ? resolved : undefined;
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
    opacity: numberValue(style.opacity, data),
    fontSize: type.size,
    lineHeight: type.line,
    fontWeight: style.weight ?? type.weight,
    letterSpacing: style.spacing ?? type.spacing,
    fontFamily: type.family,
    align: style.align ?? 'left',
    shadow,
    textShadow: style.textShadow ? theme.textShadow?.[style.textShadow] : undefined,
    transition: style.transition,
    image: imageOf(style.image, data, ctx.assets),
    imageFit: style.image ? style.imageFit ?? 'cover' : undefined,
    transform: transformOf(style.transform, data),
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

/**
 * 解析变换：角度与倍数可绑数据，锚点走九宫格简写或比例坐标。
 * 没写或写成"等价于不动"（0° / 1×）时返回 undefined——省掉 CSS 里的无用 `transform`，
 * 也让未变换的屏保持与加这个能力之前**逐字节一致**的帧。
 */
function transformOf(spec: UiStyle['transform'], data: UiData): UiResolvedTransform | undefined {
  if (!spec) return undefined;
  const rotate = numberValue(spec.rotate, data) ?? 0;
  const scale = numberValue(spec.scale, data) ?? DEFAULT_TRANSFORM_SCALE;
  if (!Number.isFinite(rotate) || !Number.isFinite(scale)) return undefined;
  if (rotate === 0 && scale === DEFAULT_TRANSFORM_SCALE) return undefined;
  if (scale <= 0) return undefined;
  const { ox, oy } = originRatio(spec.origin);
  return { rotate, scale, ox, oy };
}

/** 单条/折行文本的固有尺寸（不含 padding）；`truncated` 表示末行被 maxLines 截断。 */
function textSize(
  node: UiNode,
  paint: UiPaintStyle,
  ctx: Ctx,
  data: UiData,
  availW: number,
): { size: Size; truncated: boolean } {
  const { text } = textOf(node.text, ctx, data);
  const font = fontOfPaint(paint);
  const line = paint.lineHeight ?? lineHeightRaw(font.size);
  const widthOf = widthFn(font, ctx.measure);
  if (!node.text?.wrap) {
    return { size: { w: widthOf(text), h: line }, truncated: false };
  }
  const maxLines = node.text.maxLines ?? 3;
  const wrapped = wrapText(text, Math.max(1, availW), font, widthOf, maxLines);
  const lines = truncateLines(wrapped.lines, wrapped.truncated);
  const maxLineWidth = lines.reduce((max, value) => Math.max(max, widthOf(value)), 0);
  return { size: { w: maxLineWidth, h: line * lines.length }, truncated: wrapped.truncated };
}

/** 截断时在末行补省略号：布局、DOM、预览三处读到的是同一串字。 */
function truncateLines(lines: readonly string[], truncated: boolean): readonly string[] {
  if (!truncated || lines.length === 0) return lines;
  const copy = [...lines];
  copy[copy.length - 1] = `${copy[copy.length - 1]}…`;
  return copy;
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

function intrinsic(nodeInput: UiNode, availW: number, availH: number, ctx: Ctx, data: UiData): Size {
  const node = applyResponsive(nodeInput, data);
  if (!isVisible(node, data)) return { w: 0, h: 0 };
  const theme = ctx.theme;
  const kind = node.kind ?? 'box';
  const pad = paddingOf(node, theme);
  const paint = paintStyle(node, resolveStyle(node, data), ctx, data);
  // 边框在 border-box 里占掉内区：内容尺寸、折行宽度、子帧原点都要把它算进去。
  const border = paint.borderWidth ?? 0;
  const insetL = pad.left + border;
  const insetR = pad.right + border;
  const insetT = pad.top + border;
  const insetB = pad.bottom + border;
  const width = parseLength(node.width, theme);
  const height = parseLength(node.height, theme);
  const minW = lengthOf(node.minWidth, theme, availW, 0);
  const maxW = lengthOf(node.maxWidth, theme, availW, Number.POSITIVE_INFINITY);
  const minH = lengthOf(node.minHeight, theme, availH, 0);
  const maxH = lengthOf(node.maxHeight, theme, availH, Number.POSITIVE_INFINITY);
  const outerW = width.mode === 'px' ? width.value : width.mode === 'pct' ? availW * width.value : undefined;
  const outerH = height.mode === 'px' ? height.value : height.mode === 'pct' ? availH * height.value : undefined;
  // 先过 min/max 再排版：`width:100% + maxWidth:460` 的折行/网格列数必须按 460 算。
  const effectiveW = outerW !== undefined ? clamp(outerW, minW, maxW) : undefined;
  const effectiveH = outerH !== undefined ? clamp(outerH, minH, maxH) : undefined;
  const innerAvailW = effectiveW !== undefined
    ? Math.max(0, effectiveW - insetL - insetR)
    : Math.max(0, Math.min(availW, maxW) - insetL - insetR);
  const innerAvailH = effectiveH !== undefined
    ? Math.max(0, effectiveH - insetT - insetB)
    : Math.max(0, Math.min(availH, maxH) - insetT - insetB);
  let content: Size = { w: 0, h: 0 };

  switch (kind) {
    case 'text':
      content = textSize(node, paint, ctx, data, innerAvailW).size;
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
      const textW = label === '' ? 0 : textWidth(label, fontOfPaint(paint), ctx.measure);
      const control = node.control;
      const minControlW = control?.kind === 'range' ? space(theme, 12) : control?.kind === 'select' ? space(theme, 16) : 0;
      content = {
        w: Math.max(textW, minControlW),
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

  let w = content.w + insetL + insetR;
  let h = content.h + insetT + insetB;
  if (effectiveW !== undefined) w = effectiveW;
  if (effectiveH !== undefined) h = effectiveH;
  w = clamp(w, minW, maxW);
  h = clamp(h, minH, maxH);
  return { w: Math.max(0, round2(w)), h: Math.max(0, round2(h)) };
}

function lengthOf(value: unknown, theme: UiTheme, base: number, fallback: number): number {
  const parsed = parseLength(value as number | string | undefined, theme);
  if (parsed.mode === 'px') return parsed.value;
  if (parsed.mode === 'pct') return base * parsed.value;
  return fallback;
}

interface GridMetrics {
  readonly columns: number;
  readonly rows: number;
  readonly cellW: number;
  readonly cellH: number;
  readonly gap: number;
}

/** 网格的列宽/行高/间距只在这里算一次：布局、格线、落格三处共用。 */
function gridMetrics(
  node: UiNode,
  innerW: number,
  innerH: number,
  ctx: Ctx,
  data: UiData,
  items: readonly RepeatItem[],
): GridMetrics {
  const theme = ctx.theme;
  const grid = node.grid ?? {};
  const gapValue = parseLength(grid.gap ?? node.gap, theme);
  const gap = gapValue.mode === 'px' ? gapValue.value : 0;
  const minCell = grid.minCell ?? 64;
  const declaredColumns = numberValue(grid.columns, data);
  const columns = Math.max(1, declaredColumns ?? Math.floor((innerW + gap) / (minCell + gap)));
  const cellW = Math.max(0, (innerW - gap * (columns - 1)) / columns);
  const cellH = grid.cellHeight ?? Math.max(
    0,
    ...items.map((item) => intrinsic(item.node, cellW, innerH, ctx, item.data).h),
  );
  const autoRows = Math.ceil(items.length / columns);
  const placedRows = items.reduce((max, item) => {
    const place = readPlace(node, item.data);
    return place ? Math.max(max, place.y + place.h) : max;
  }, 0);
  const rows = Math.max(autoRows, placedRows, numberValue(grid.rows, data) ?? 0);
  return { columns, rows, cellW, cellH, gap };
}

/** 固定网格的落位：取 `grid.place` 指向的对象，非法值按自动流处理。 */
function readPlace(node: UiNode, data: UiData): UiGridPlace | null {
  const path = node.grid?.place;
  if (!path) return null;
  const raw = readPath(data, path);
  if (raw === null || typeof raw !== 'object') return null;
  const value = raw as Record<string, unknown>;
  const pick = (key: string, fallback: number): number => {
    const numeric = Number(value[key]);
    return Number.isFinite(numeric) ? Math.max(0, Math.round(numeric)) : fallback;
  };
  return { x: pick('x', 0), y: pick('y', 0), w: Math.max(1, pick('w', 1)), h: Math.max(1, pick('h', 1)) };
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
    const items = childrenOf(node, data);
    if (items.length === 0) {
      // 空容器也要占住声明的行数，否则搜空的箱子会让整列塌成 0 高。
      const declaredRows = numberValue(node.grid?.rows, data) ?? 0;
      const cellH = node.grid?.cellHeight ?? 0;
      return {
        w: availW,
        h: declaredRows > 0 ? declaredRows * cellH + (declaredRows - 1) * gap : 0,
      };
    }
    const metrics = gridMetrics(node, availW, availH, ctx, data, items);
    return {
      w: availW,
      h: metrics.rows * metrics.cellH + Math.max(0, metrics.rows - 1) * metrics.gap,
    };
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
    interaction?: UiFrame['interaction'];
    scroll?: UiFrame['scroll'];
    gridPlace?: UiFrame['gridPlace'];
    truncated?: boolean;
    pad?: readonly [number, number, number, number];
    /** 自变换与累积矩阵；缺省即单位阵（未变换节点不付代价）。 */
    matrix?: { readonly own: Mat2D; readonly world: Mat2D };
  },
): UiFrame {
  const order = ctx.order++;
  const z = node.z;
  const isLeaf = node.kind === 'text' || node.kind === 'button' || node.kind === 'input' || node.kind === 'select';
  const box: UiRect = { x: round2(rect.x), y: round2(rect.y), w: round2(rect.w), h: round2(rect.h) };
  // 双盒子：`localBounds` 只含自身变换（判父容器溢出），`bounds` 含祖先（判出屏/重叠）。
  const own = extra.matrix?.own ?? IDENTITY;
  const world = extra.matrix?.world ?? IDENTITY;
  return {
    key,
    node: node.id,
    parent,
    tag,
    order: z !== undefined ? order + z * 1000 : order,
    rect: box,
    ...(isIdentity(own) ? {} : { localBounds: roundRect(aabb(box, own)) }),
    ...(isIdentity(world) ? {} : { bounds: roundRect(aabb(box, world)) }),
    inner: { x: round2(inner.x), y: round2(inner.y), w: round2(inner.w), h: round2(inner.h) },
    style,
    kind: node.kind ?? 'box',
    ...(isLeaf && extra.pad ? { pad: extra.pad } : {}),
    ...(node.scroll ? { scroll: node.scroll } : {}),
    ...(node.outOfFlow ? { outOfFlow: true } : {}),
    ...extra,
  };
}

function roundRect(rect: UiRect): UiRect {
  return { x: round2(rect.x), y: round2(rect.y), w: round2(rect.w), h: round2(rect.h) };
}

function actionOf(spec: { action: string; actionBind?: string }, data: UiData): string {
  if (!spec.actionBind) return spec.action;
  const bound = readPath(data, spec.actionBind);
  return bound === undefined || bound === null || bound === '' ? spec.action : String(bound);
}

function optionList(raw: unknown): readonly UiOption[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .filter((entry): entry is { value: unknown; label: unknown } => entry !== null && typeof entry === 'object')
    .map((entry) => ({ value: String(entry.value ?? ''), label: String(entry.label ?? '') }));
}

function controlOf(node: UiNode, data: UiData): UiFrame['control'] | undefined {
  const control = node.control;
  if (!control) return undefined;
  const action = actionOf(control, data);
  if (action === '') return undefined;
  const raw = control.value ? readPath(data, control.value) : undefined;
  const kind = node.kind === 'button'
    ? 'button'
    : control.kind ?? (node.kind === 'select' ? 'select' : 'text');
  const text = raw === undefined || raw === null ? '' : String(raw);
  return {
    action,
    kind,
    value: kind === 'range' ? Number(text) || 0 : text,
    min: control.min,
    max: control.max,
    step: control.step,
    placeholder: control.placeholderBind
      ? String(readPath(data, control.placeholderBind) ?? '')
      : control.placeholder,
    options: control.optionsBind ? optionList(readPath(data, control.optionsBind)) : control.options,
    disabled: control.disabledWhen ? evalCondition(control.disabledWhen, data) : false,
  };
}

function interactionOf(node: UiNode, data: UiData): UiFrame['interaction'] | undefined {
  const spec = node.interaction;
  if (!spec) return undefined;
  if (spec.disabledWhen && evalCondition(spec.disabledWhen, data)) return undefined;
  const action = actionOf(spec, data);
  if (action === '') return undefined;
  const raw = spec.value ? readPath(data, spec.value) : undefined;
  const value = raw === undefined || raw === null
    ? undefined
    : typeof raw === 'number' ? raw : String(raw);
  return { action, value, drag: spec.drag };
}

function place(
  nodeInput: UiNode,
  rect: UiRect,
  key: string,
  parent: string | null,
  ctx: Ctx,
  data: UiData,
  gridPlace?: UiGridPlace,
): void {
  const node = applyResponsive(nodeInput, data);
  if (!isVisible(node, data)) return;
  const theme = ctx.theme;
  const kind = node.kind ?? 'box';
  const style = resolveStyle(node, data);
  let paint = paintStyle(node, style, ctx, data);
  const pad = paddingOf(node, theme);
  const border = paint.borderWidth ?? 0;

  // 设计尺寸自适应：自身矩形只是「摆放槽」，子树改在 `fit.w × fit.h` 的设计坐标里排，
  // 再用一次绕中心的等比缩放把设计盒子贴回槽里。
  //
  // 关键点：缩放**进的是 paint.transform**，不是另开一条通路。这样几何（`matrixOf`）
  // 与 CSS（`transformCss`）读的是同一份数据，DOM 里不可能和计算出的包围盒对不上。
  // 代价是 fit 会强制中心锚点——设计盒子本来就居中放在槽里，中心才是它的自然支点。
  let box = rect;
  if (node.fit) {
    const fitScale = fitScaleOf(node.fit, rect);
    if (fitScale > 0) {
      box = {
        x: rect.x + (rect.w - node.fit.w) / 2,
        y: rect.y + (rect.h - node.fit.h) / 2,
        w: node.fit.w,
        h: node.fit.h,
      };
      const base = paint.transform;
      paint = {
        ...paint,
        transform: {
          rotate: base?.rotate ?? 0,
          scale: (base?.scale ?? DEFAULT_TRANSFORM_SCALE) * fitScale,
          ox: 0.5,
          oy: 0.5,
        },
      };
    }
  }

  const inner: UiRect = {
    x: box.x + border + pad.left,
    y: box.y + border + pad.top,
    w: Math.max(0, box.w - (border + pad.left) - (border + pad.right)),
    h: Math.max(0, box.h - (border + pad.top) - (border + pad.bottom)),
  };
  const tag: UiFrame['tag'] = kind === 'button' ? 'button'
    : kind === 'input' ? 'input'
      : kind === 'select' ? 'select'
        : kind === 'text' ? 'span' : 'div';

  const control = controlOf(node, data);
  const interaction = interactionOf(node, data);
  const attrs: Record<string, string> = { 'data-ui-key': key, 'data-ui-node': node.id, 'data-ui-kind': kind };
  if (node.role) attrs['data-ui-role'] = node.role;
  if (node.ariaLabel) {
    const label = readPath(data, node.ariaLabel);
    if (label !== undefined && label !== null) attrs['aria-label'] = String(label);
  }
  if (control) {
    if (control.disabled) attrs['data-ui-disabled'] = 'true';
    else {
      attrs['data-ui-action'] = control.action;
      if (control.value !== undefined) attrs['data-ui-value'] = String(control.value);
    }
  }
  if (interaction) {
    attrs['data-ui-action'] = interaction.action;
    if (interaction.value !== undefined) attrs['data-ui-value'] = String(interaction.value);
    if (interaction.drag) attrs['data-ui-drag'] = 'true';
  }

  let text: string | undefined;
  let truncated = false;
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
      const wrapped = wrapText(
        resolved.text,
        Math.max(1, inner.w),
        fontOfPaint(paint),
        widthFn(fontOfPaint(paint), ctx.measure),
        node.text.maxLines ?? 3,
      );
      text = truncateLines(wrapped.lines, wrapped.truncated).join('\n');
      truncated = wrapped.truncated;
    }
  }

  let gridItems: readonly RepeatItem[] | null = null;
  if (kind === 'grid' && node.grid?.showCells) {
    gridItems = childrenOf(node, data);
    const metrics = gridMetrics(node, inner.w, inner.h, ctx, data, gridItems);
    if (metrics.cellW > 0 && metrics.cellH > 0) {
      paint = {
        ...paint,
        grid: {
          cellW: round2(metrics.cellW),
          cellH: round2(metrics.cellH),
          gap: round2(metrics.gap),
          color: color(node.grid.cellColor ?? 'lineSoft', theme, data) ?? 'transparent',
        },
      };
    }
  }

  const ownMatrix = paint.transform
    ? matrixOf({ x: box.x, y: box.y, w: box.w, h: box.h }, paint.transform)
    : IDENTITY;
  const worldMatrix = isIdentity(ownMatrix) ? ctx.matrix : multiply(ctx.matrix, ownMatrix);
  const frame = frameOf(node, key, parent, box, inner, paint, ctx, tag, {
    text,
    attrs,
    control,
    interaction,
    truncated,
    ...(gridPlace ? { gridPlace } : {}),
    pad: [pad.top, pad.right, pad.bottom, pad.left],
    ...(isIdentity(ownMatrix) && isIdentity(worldMatrix) ? {} : { matrix: { own: ownMatrix, world: worldMatrix } }),
  });
  ctx.frames.push(frame);

  // 子树继承累积矩阵：祖先变换会算进每个后代的 `bounds`。
  const savedMatrix = ctx.matrix;
  ctx.matrix = worldMatrix;
  try {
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
  const items = gridItems ?? childrenOf(node, data);
  if (items.length === 0) return;

  if (flow === 'grid') {
    placeGrid(node, items, inner, key, ctx, data);
    return;
  }

  if (flow === 'overlay') {
    placeOverlay(items, inner, key, ctx);
    return;
  }

  const isRow = flow === 'row';
  const gap = gapOf(node, theme);
  // 响应式先合并再量：窄屏覆盖的 width/grow 必须参与主轴分配，不能等 place 时才生效。
  const defs = items.map((item) => applyResponsive(item.node, item.data));
  const sizes = defs.map((def, index) => intrinsic(def, inner.w, inner.h, ctx, items[index].data));
  const mainOf = (index: number): number => (isRow ? sizes[index].w : sizes[index].h);
  const crossOf = (index: number): number => (isRow ? sizes[index].h : sizes[index].w);
  const flexIndexes: number[] = [];
  let fixed = 0;
  defs.forEach((def, index) => {
    const length = parseLength(isRow ? def.width : def.height, theme);
    const grow = def.grow ?? 0;
    if (grow > 0 || length.mode === 'fill') flexIndexes.push(index);
    else fixed += mainOf(index);
  });
  const available = (isRow ? inner.w : inner.h) - gap * (items.length - 1);
  const remaining = available - fixed;
  const growSum = flexIndexes.reduce((sum, index) => sum + Math.max(0.0001, defs[index].grow ?? 1), 0);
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
    const def = defs[index];
    const flexible = flexIndexes.includes(index);
    const main = flexible && growSum > 0
      ? Math.max(0, remaining) * Math.max(0.0001, def.grow ?? 1) / growSum
      : mainOf(index);
    let cross = crossOf(index);
    const crossLength = parseLength(isRow ? def.height : def.width, theme);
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
  } finally {
    ctx.matrix = savedMatrix;
  }
}

/**
 * overlay：所有子节点叠在同一块区域上，按九宫格锚点 + 偏移落位。
 * 没有锚点就等于左上角对齐（再叠 `offset`），要居中就写 `anchor: { x: 'center', y: 'center' }`。
 */
function placeOverlay(items: readonly RepeatItem[], inner: UiRect, key: string, ctx: Ctx): void {
  const theme = ctx.theme;
  items.forEach((item) => {
    const node = applyResponsive(item.node, item.data);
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
    x += numberValue(anchor.dx, item.data) ?? numberValue(offset.x, item.data) ?? 0;
    y += numberValue(anchor.dy, item.data) ?? numberValue(offset.y, item.data) ?? 0;
    const itemKey = `${key}/${node.id}${item.suffix === '' ? '' : `#${item.suffix}`}`;
    place(node, { x, y, w, h }, itemKey, key, ctx, item.data);
  });
}

function placeGrid(
  node: UiNode,
  items: readonly RepeatItem[],
  inner: UiRect,
  key: string,
  ctx: Ctx,
  data: UiData,
): void {
  const metrics = gridMetrics(node, inner.w, inner.h, ctx, data, items);
  const fixed = node.grid?.place !== undefined;
  items.forEach((item, index) => {
    const placed = readPlace(node, item.data);
    if (fixed && !placed) {
      ctx.issues.push({
        code: 'ui/grid-unplaced',
        severity: 'warn',
        screen: '',
        node: item.node.id,
        detail: `落格路径 '${node.grid?.place}' 取不到 {x,y,w,h}，该条不落帧`,
      });
      return;
    }
    const cell: UiGridPlace = placed ?? {
      x: index % metrics.columns,
      y: Math.floor(index / metrics.columns),
      w: 1,
      h: 1,
    };
    const rect: UiRect = {
      x: inner.x + cell.x * (metrics.cellW + metrics.gap),
      y: inner.y + cell.y * (metrics.cellH + metrics.gap),
      w: metrics.cellW * cell.w + metrics.gap * (cell.w - 1),
      h: metrics.cellH * cell.h + metrics.gap * (cell.h - 1),
    };
    const itemKey = `${key}/${item.node.id}#${item.suffix}`;
    place(item.node, rect, itemKey, key, ctx, item.data, cell);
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
  /** 运行期关掉门禁；烘焙脚本保持默认开。 */
  readonly runGates?: boolean;
  /** 运行期不需要账本哈希；烘焙脚本保持默认开。 */
  readonly computeHash?: boolean;
  /** 组件表：给了就把屏里的 `use` 节点先展开再布局。 */
  readonly components?: UiComponents;
  /** 骨架表：给了就把屏里的 `layer` 节点先展开再布局。 */
  readonly layers?: UiRigs;
}

/** 静态校验一次，之后每次重绘只做布局。 */
export interface PreparedScreen {
  readonly screen: UiScreen;
  readonly theme: UiTheme;
  readonly issues: readonly UiIssue[];
}

export function prepareScreen(
  screen: UiScreen,
  theme: UiTheme,
  components?: UiComponents,
  layers?: UiRigs,
): PreparedScreen {
  const expanded = resolveScreen(screen, components);
  const withLayers = resolveLayers(expanded.screen, layers);
  const issues = [
    ...expanded.issues,
    ...withLayers.issues,
    ...validateScreen(withLayers.screen, theme, components, layers).map((entry) => ({ ...entry, screen: screen.id })),
  ];
  return { screen: withLayers.screen, theme, issues };
}

/**
 * 布局一屏：校验结果来自 `prepareScreen`，这里只算帧。
 *
 * `data` 缺省时用配方里的 `fixtures.default`；没有 fixture 的屏只能在烘焙脚本里
 * 显式给数据，否则绑定全空、门禁会报一串 `ui/bind-missing`——这是有意的。
 * 布局数据里注入保留命名空间 `$viewport` / `$screen`，配方据此做窄屏分支。
 */
export function layoutScreen(prepared: PreparedScreen, options: LayoutOptions): UiPlan {
  const { screen, theme } = prepared;
  const measure = options.measure ?? estimateMeasure;
  const viewport = {
    w: Math.max(1, Math.round(options.viewport.w)),
    h: Math.max(1, Math.round(options.viewport.h)),
  };
  const baseData = options.data ?? screen.fixtures?.default ?? {};
  const data: UiData = {
    ...baseData,
    $viewport: { w: viewport.w, h: viewport.h },
    $screen: { id: screen.id },
  };
  const ctx: Ctx = {
    theme,
    measure,
    translate: options.translate,
    frames: [],
    issues: prepared.issues.map((entry) => ({ ...entry, screen: screen.id })),
    assets: screen.assets,
    matrix: IDENTITY,
    order: 0,
  };

  const root: UiNode = screen.pointer
    ? { ...screen.root, style: { pointer: screen.pointer, ...screen.root.style } }
    : screen.root;
  const rootRect: UiRect = { x: 0, y: 0, w: viewport.w, h: viewport.h };
  if (isVisible(root, data)) {
    place(root, rootRect, root.id, null, ctx, data);
  }

  const frames = ctx.frames;
  const gates = options.runGates === false
    ? []
    : runUiGates({ screen: screen.id, theme, viewport, frames, data, measure, budget: screen.budget?.frames });
  const issues = [...ctx.issues.map((entry) => ({ ...entry, screen: screen.id })), ...gates];
  return {
    screen: screen.id,
    theme: theme.id,
    viewport,
    frames,
    issues,
    verdict: verdictOf(issues),
    hash: options.computeHash === false ? '' : planHash(screen, viewport, frames),
  };
}

/** 烘焙一屏：校验 → 布局 → 门禁 → 账本。脚本/测试入口保持不变。 */
export function bakeScreen(screen: UiScreen, theme: UiTheme, options: LayoutOptions): UiPlan {
  return layoutScreen(prepareScreen(screen, theme, options.components, options.layers), options);
}