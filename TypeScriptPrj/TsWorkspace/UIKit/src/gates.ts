/**
 * 门禁：帧算出来之后才成立的判据。
 *
 * 与 SceneBake 的 `check/*` 同一个思路——**结论要能被机器复现**，不是"看起来还行"：
 * - `ui/overflow`：子帧越出父容器内容区（排版溢出，通常意味着尺寸写死或文案太长）
 * - `ui/contrast`：文字与背景的 WCAG 对比度不足
 * - `ui/tap-target`：可点区域小于 44×44（触屏最小命中）
 * - `ui/overlap`：两个可点区域大面积重叠（点哪个都说不清）
 * - `ui/grid-overlap`：固定网格里两件物品压在同一格
 * - `ui/text-clip`：关掉省略号后文字仍被裁掉
 * - `ui/text-truncated`：折行被 maxLines 截断（警告，说明原文没显示全）
 * - `ui/offscreen`：帧落到视口外（滚动/裁剪容器的后代除外）
 * - `ui/empty`：屏没有画出任何帧
 */

import type { UiData, UiFrame, UiIssue, UiMeasure, UiTheme } from './types.js';
import { estimateMeasure } from './measure.js';
import { composite, contrastRatio, parseColor, readPath } from './tokens.js';

export interface UiGateInput {
  readonly screen: string;
  readonly theme: UiTheme;
  readonly viewport: { readonly w: number; readonly h: number };
  readonly frames: readonly UiFrame[];
  readonly data: UiData;
  /** 与布局同一把尺子；缺省用确定性估算器。 */
  readonly measure?: UiMeasure;
  /** 单屏绘制帧上限；缺省 260。 */
  readonly budget?: number;
}

const EPS = 0.75;
const MIN_TAP = 44;
const HARD_TAP = 28;
const FRAME_BUDGET = 260;

function isInteractive(frame: UiFrame): boolean {
  if (frame.control) {
    return frame.control.kind !== 'text' && frame.control.kind !== 'range' && !frame.control.disabled;
  }
  return frame.interaction !== undefined;
}

function area(rect: { w: number; h: number }): number {
  return Math.max(0, rect.w) * Math.max(0, rect.h);
}

function intersection(a: UiFrame['rect'], b: UiFrame['rect']): number {
  const w = Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x);
  const h = Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y);
  return w > 0 && h > 0 ? w * h : 0;
}

function cellOverlap(a: NonNullable<UiFrame['gridPlace']>, b: NonNullable<UiFrame['gridPlace']>): boolean {
  return a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
}

/** 有效背景：自身有 bg 就用自身，否则向上找最近的不透明背景，再退到主题底色。 */
function effectiveBg(frame: UiFrame, byKey: Map<string, UiFrame>, theme: UiTheme): ReturnType<typeof parseColor> {
  const base = parseColor(theme.colors.bg ?? '#000000') ?? { r: 0, g: 0, b: 0, a: 1 };
  const stack: string[] = [];
  let cursor: UiFrame | undefined = frame;
  while (cursor) {
    stack.push(cursor.style.bg ?? '');
    cursor = cursor.parent ? byKey.get(cursor.parent) : undefined;
  }
  let result = base;
  for (const value of stack.reverse()) {
    if (!value) continue;
    const parsed = parseColor(value);
    if (parsed) result = composite(parsed, result);
  }
  return result;
}

function chainOf(frame: UiFrame, byKey: Map<string, UiFrame>): UiFrame[] {
  const out: UiFrame[] = [];
  let cursor = frame.parent ? byKey.get(frame.parent) : undefined;
  while (cursor) {
    out.push(cursor);
    cursor = cursor.parent ? byKey.get(cursor.parent) : undefined;
  }
  return out;
}

/** `a` 是否是 `b` 的祖先：卡片里的按钮与卡片本身不算"重叠"。 */
function isAncestor(a: UiFrame, b: UiFrame, byKey: Map<string, UiFrame>): boolean {
  let cursor = b.parent ? byKey.get(b.parent) : undefined;
  while (cursor) {
    if (cursor.key === a.key) return true;
    cursor = cursor.parent ? byKey.get(cursor.parent) : undefined;
  }
  return false;
}

/** 被滚动/裁剪容器包住的帧：超出部分根本点不到，不能和外面的兄弟算重叠。 */
function clippedByContainer(frame: UiFrame, byKey: Map<string, UiFrame>): boolean {
  let cursor = frame.parent ? byKey.get(frame.parent) : undefined;
  while (cursor) {
    if (cursor.scroll !== undefined || cursor.style.clip) return true;
    cursor = cursor.parent ? byKey.get(cursor.parent) : undefined;
  }
  return false;
}

export function runUiGates(input: UiGateInput): UiIssue[] {
  const { screen, theme, viewport, frames } = input;
  const measure = input.measure ?? estimateMeasure;
  const out: UiIssue[] = [];
  const byKey = new Map(frames.map((frame) => [frame.key, frame]));

  if (frames.length === 0) {
    out.push({ code: 'ui/empty', severity: 'fail', screen, detail: '这一屏没有画出任何帧（根节点可能被 visibleWhen 关掉）' });
  }

  for (const frame of frames) {
    if (!Number.isFinite(frame.rect.x) || !Number.isFinite(frame.rect.y)
      || !Number.isFinite(frame.rect.w) || !Number.isFinite(frame.rect.h)) {
      out.push({
        code: 'ui/bad-frame', severity: 'fail', screen, node: frame.node,
        detail: `帧坐标不是有限数：(${frame.rect.x}, ${frame.rect.y}, ${frame.rect.w}×${frame.rect.h})`,
      });
      continue;
    }
    if (frame.kind === 'spacer') continue;
    const chain = chainOf(frame, byKey);
    // 滚动/裁剪容器里的内容越出视口是设计意图：它不是缺陷，不能按 offscreen 报。
    const inScroller = chain.some((entry) => entry.scroll !== undefined);
    const clippedByAncestor = chain.some((entry) => entry.style.clip);

    if (!inScroller && (frame.rect.x < -1 || frame.rect.y < -1
      || frame.rect.x + frame.rect.w > viewport.w + 1
      || frame.rect.y + frame.rect.h > viewport.h + 1)) {
      out.push({
        code: 'ui/offscreen', severity: 'warn', screen, node: frame.node,
        detail: `帧落在视口外：(${frame.rect.x}, ${frame.rect.y}, ${frame.rect.w}×${frame.rect.h}) > ${viewport.w}×${viewport.h}`,
      });
    }

    const parent = frame.parent ? byKey.get(frame.parent) : undefined;
    if (parent && !parent.style.clip && !parent.scroll && !inScroller && !clippedByAncestor && frame.kind !== 'bar') {
      const overX = frame.rect.x + frame.rect.w - (parent.inner.x + parent.inner.w);
      const overY = frame.rect.y + frame.rect.h - (parent.inner.y + parent.inner.h);
      const underX = parent.inner.x - frame.rect.x;
      const underY = parent.inner.y - frame.rect.y;
      const worst = Math.max(overX, overY, underX, underY);
      if (worst > EPS) {
        out.push({
          code: 'ui/overflow', severity: worst > 8 ? 'fail' : 'warn', screen, node: frame.node,
          detail: `越出父容器 ${parent.node} ${Math.round(worst * 10) / 10}px`,
        });
      }
    }

    const isText = frame.kind === 'text' || frame.kind === 'button';
    if (isText && frame.text) {
      const fg = frame.style.color ? parseColor(frame.style.color) : null;
      const bg = effectiveBg(frame, byKey, theme);
      if (fg && bg) {
        const size = frame.style.fontSize ?? 14;
        const weight = frame.style.fontWeight ?? 400;
        const large = size >= 24 || (size >= 18.66 && weight >= 700);
        const ratio = contrastRatio(composite(fg, bg), bg);
        const min = large ? 3 : 4.5;
        if (ratio < min) {
          out.push({
            code: 'ui/contrast', severity: 'fail', screen, node: frame.node,
            detail: `对比度 ${ratio.toFixed(2)} < ${min}（字号 ${size}px）`,
          });
        }
      }
      if (!frame.style.ellipsis && !frame.text.includes('\n')) {
        const measured = measure(frame.text, {
          size: frame.style.fontSize ?? 14,
          weight: frame.style.fontWeight ?? 400,
          family: frame.style.fontFamily ?? 'monospace',
          spacing: frame.style.letterSpacing ?? 0,
        }) + [...frame.text].length * (frame.style.letterSpacing ?? 0) * (frame.style.fontSize ?? 14);
        if (measured > frame.inner.w + 1) {
          out.push({
            code: 'ui/text-clip', severity: 'fail', screen, node: frame.node,
            detail: `文字宽 ${Math.round(measured)}px 超过可用宽 ${Math.round(frame.inner.w)}px 且未开省略`,
          });
        }
      }
      if (frame.truncated) {
        out.push({
          code: 'ui/text-truncated', severity: 'warn', screen, node: frame.node,
          detail: `文字超过 ${frame.text.split('\n').length} 行上限，已按 maxLines 截断`,
        });
      }
    }

    if (isInteractive(frame)) {
      const minSide = Math.min(frame.rect.w, frame.rect.h);
      if (minSide < HARD_TAP) {
        out.push({
          code: 'ui/tap-target', severity: 'fail', screen, node: frame.node,
          detail: `可点区域 ${Math.round(frame.rect.w)}×${Math.round(frame.rect.h)}，短边 < ${HARD_TAP}px`,
        });
      } else if (minSide < MIN_TAP) {
        out.push({
          code: 'ui/tap-target', severity: 'warn', screen, node: frame.node,
          detail: `可点区域短边 ${Math.round(minSide)}px < ${MIN_TAP}px`,
        });
      }
    }
  }

  const interactive = frames.filter(isInteractive);
  for (let i = 0; i < interactive.length; i++) {
    for (let j = i + 1; j < interactive.length; j++) {
      const a = interactive[i];
      const b = interactive[j];
      if (a.key === b.key || isAncestor(a, b, byKey) || isAncestor(b, a, byKey)) continue;
      if (clippedByContainer(a, byKey) || clippedByContainer(b, byKey)) continue;
      const overlap = intersection(a.rect, b.rect);
      const smaller = Math.min(area(a.rect), area(b.rect));
      if (overlap > 1 && smaller > 0 && overlap / smaller > 0.3) {
        out.push({
          code: 'ui/overlap', severity: 'fail', screen, node: a.node,
          detail: `与 ${b.node} 重叠 ${Math.round((overlap / smaller) * 100)}%`,
        });
      }
    }
  }

  // 固定网格里两件物品压在同一格，命中与拖拽都会说不清。
  const gridded = frames.filter((frame) => frame.gridPlace !== undefined);
  for (let i = 0; i < gridded.length; i++) {
    for (let j = i + 1; j < gridded.length; j++) {
      const a = gridded[i];
      const b = gridded[j];
      if (a.parent !== b.parent) continue;
      if (cellOverlap(a.gridPlace!, b.gridPlace!)) {
        out.push({
          code: 'ui/grid-overlap', severity: 'fail', screen, node: a.node,
          detail: `与 ${b.node} 落在同一格 (${a.gridPlace!.x},${a.gridPlace!.y},${a.gridPlace!.w}×${a.gridPlace!.h})`,
        });
      }
    }
  }

  const budget = input.budget ?? FRAME_BUDGET;
  if (frames.length > budget) {
    out.push({
      code: 'ui/frame-budget', severity: frames.length > budget * 2 ? 'fail' : 'warn', screen,
      detail: `绘制帧 ${frames.length} 个，超过预算 ${budget}`,
    });
  }

  return out;
}

/** 组合屏 + 样本数据时用：把 fixture 缺的路径一次列出来，避免逐条读 bind-missing。 */
export function missingBinds(screen: string, data: UiData, paths: readonly string[]): UiIssue[] {
  return paths
    .filter((path) => readPath(data, path) === undefined)
    .map((path) => ({
      code: 'ui/bind-missing', severity: 'warn' as const, screen, detail: `样本数据缺 '${path}'`,
    }));
}
