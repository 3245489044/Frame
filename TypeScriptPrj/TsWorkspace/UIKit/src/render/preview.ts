/**
 * 预览：把绘制帧还原成一张静态 HTML。
 *
 * 这是 UI 版的 `preview.png`：提交前必须真的看一眼。因为帧就是绝对矩形，
 * 预览页和运行期 DOM 是同一份坐标，**看图等于看真实排版**，不会出现
 * "设计稿居中、运行期偏左"这种两套排版的问题。
 *
 * 与运行期一样按 `frame.parent` 嵌套：裁剪容器真的裁、滚动容器只显示视口那一段。
 */

import type { UiFrame, UiIssue, UiPlan, UiTheme } from '../spec/types.js';
import { transformCss, transformOriginCss } from './transform.js';

const ESCAPES: Readonly<Record<string, string>> = {
  '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
};

function escapeHtml(value: string): string {
  return value.replace(/[&<>"']/g, (char) => ESCAPES[char] ?? char);
}

function px(value: number | undefined): string {
  return value === undefined ? '0' : `${Math.round(value * 100) / 100}px`;
}

function frameStyle(frame: UiFrame, index: number, originX: number, originY: number): string {
  const style = frame.style;
  const parts: string[] = [
    'position:absolute',
    `left:${px(frame.rect.x - originX)}`,
    `top:${px(frame.rect.y - originY)}`,
    `width:${px(frame.rect.w)}`,
    `height:${px(frame.rect.h)}`,
    `z-index:${index}`,
    `background-color:${style.bg ?? 'transparent'}`,
  ];
  if (style.image) {
    parts.push(
      `background-image:url('${style.image.replace(/'/g, '%27')}')`,
      `background-size:${style.imageFit === 'contain' ? 'contain' : 'cover'}`,
      'background-position:center',
      'background-repeat:no-repeat',
    );
  }
  if (style.grid) {
    const grid = style.grid;
    const stepX = grid.cellW + grid.gap;
    const stepY = grid.cellH + grid.gap;
    parts.push(
      `background-image:linear-gradient(to right, ${grid.color} 0 1px, transparent 1px),linear-gradient(to bottom, ${grid.color} 0 1px, transparent 1px)`,
      `background-size:${stepX}px ${stepY}px, ${stepX}px ${stepY}px`,
      'background-repeat:repeat',
    );
  }
  if (style.color) parts.push(`color:${style.color}`);
  if (style.opacity !== undefined) parts.push(`opacity:${style.opacity}`);
  if (style.borderWidth && style.borderColor) parts.push(`border:${style.borderWidth}px solid ${style.borderColor}`);
  if (style.radius) parts.push(`border-radius:${style.radius}px`);
  if (style.shadow) parts.push(`box-shadow:${style.shadow}`);
  if (style.textShadow) parts.push(`text-shadow:${style.textShadow}`);
  if (style.fontSize) parts.push(`font-size:${style.fontSize}px`);
  if (style.lineHeight) parts.push(`line-height:${style.lineHeight}px`);
  if (style.fontWeight) parts.push(`font-weight:${style.fontWeight}`);
  if (style.letterSpacing) parts.push(`letter-spacing:${style.letterSpacing}em`);
  if (style.fontFamily) parts.push(`font-family:${style.fontFamily}`);
  if (style.uppercase) parts.push('text-transform:uppercase');
  // 变换与 DOM 共用同一段字符串，避免"预览转了、实机没转"。
  const css = transformCss(style.transform);
  const origin = transformOriginCss(style.transform);
  if (css) parts.push(`transform:${css}`);
  if (origin) parts.push(`transform-origin:${origin}`);
  parts.push('box-sizing:border-box', 'display:flex', 'align-items:center');
  if (frame.pad) parts.push(`padding:${frame.pad.map((value) => `${value}px`).join(' ')}`);
  parts.push(`justify-content:${style.align === 'center' ? 'center' : style.align === 'right' ? 'flex-end' : 'flex-start'}`);
  parts.push(`text-align:${style.align ?? 'left'}`);
  parts.push(`white-space:${frame.text?.includes('\n') ? 'pre-wrap' : 'nowrap'}`);
  const textLike = frame.tag === 'span' || frame.tag === 'button' || frame.tag === 'input' || frame.tag === 'select';
  if (frame.scroll || style.clip || (textLike && style.ellipsis)) parts.push('overflow:hidden');
  if (textLike && style.ellipsis) parts.push('text-overflow:ellipsis');
  return parts.join(';');
}

function frameHtml(
  frame: UiFrame,
  index: number,
  originX: number,
  originY: number,
  children: ReadonlyMap<string | null, readonly UiFrame[]>,
): string {
  const kids = children.get(frame.key) ?? [];
  const childOriginX = frame.rect.x + (frame.style.borderWidth ?? 0);
  const childOriginY = frame.rect.y + (frame.style.borderWidth ?? 0);
  const inner = kids
    .map((child, childIndex) => frameHtml(child, childIndex, childOriginX, childOriginY, children))
    .join('');
  const text = frame.text === undefined ? '' : escapeHtml(frame.text);
  return `<div data-node="${escapeHtml(frame.node)}" style="${frameStyle(frame, index, originX, originY)}">${text}${inner}</div>`;
}

export function renderScreenHtml(plan: UiPlan, theme: UiTheme): string {
  const byKey = new Map(plan.frames.map((frame) => [frame.key, frame]));
  const children = new Map<string | null, UiFrame[]>();
  for (const frame of plan.frames) {
    const parent = frame.parent !== null && byKey.has(frame.parent) ? frame.parent : null;
    const bucket = children.get(parent) ?? [];
    bucket.push(frame);
    children.set(parent, bucket);
  }
  for (const bucket of children.values()) bucket.sort((a, b) => a.order - b.order);
  const roots = [...(children.get(null) ?? [])].sort((a, b) => a.order - b.order);
  const body = roots.map((frame, index) => frameHtml(frame, index, 0, 0, children)).join('');
  return `<div class="ui-screen" data-screen="${escapeHtml(plan.screen)}" style="position:relative;width:${plan.viewport.w}px;height:${plan.viewport.h}px;background:${theme.colors.bg ?? '#070d0f'};overflow:hidden;font-family:${theme.font}">${body}</div>`;
}

function issueList(issues: readonly UiIssue[]): string {
  if (issues.length === 0) return '<li class="ok">无</li>';
  return issues.map((entry) => {
    const where = entry.node ? ` @${escapeHtml(entry.node)}` : '';
    return `<li class="${entry.severity}">[${escapeHtml(entry.code)}]${where} ${escapeHtml(entry.detail)}</li>`;
  }).join('');
}

/** 单屏独立预览页：出图/嵌入工单时用，不带预览表外壳。 */
export function renderScreenPage(plan: UiPlan, theme: UiTheme): string {
  return `<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8" /><title>${escapeHtml(plan.screen)} · ${plan.viewport.w}×${plan.viewport.h}</title>
<style>html,body{margin:0;padding:0;background:${theme.colors.bg ?? '#070d0f'};}</style></head>
<body>${renderScreenHtml(plan, theme)}</body></html>`;
}

export interface PreviewEntry {
  readonly plan: UiPlan;
  readonly label?: string;
}

export interface PreviewOptions {
  readonly title?: string;
  readonly theme: UiTheme;
}

/** 预览表：每屏一格，带 verdict、哈希与门禁明细。烘焙脚本产出的就是这一页。 */
export function renderPreviewPage(entries: readonly PreviewEntry[], options: PreviewOptions): string {
  const title = options.title ?? 'UI 预览表';
  const body = entries.map((entry) => {
    const label = entry.label ?? entry.plan.screen;
    return `<section>
  <header>
    <h2>${escapeHtml(label)}</h2>
    <span class="verdict ${entry.plan.verdict}">${entry.plan.verdict}</span>
    <span class="meta">${entry.plan.viewport.w}×${entry.plan.viewport.h} · ${entry.plan.frames.length} 帧 · #${entry.plan.hash}</span>
  </header>
  ${renderScreenHtml(entry.plan, options.theme)}
  <ul class="issues">${issueList(entry.plan.issues)}</ul>
</section>`;
  }).join('\n');
  const total = entries.reduce((sum, entry) => sum + entry.plan.issues.length, 0);
  return `<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8" /><title>${escapeHtml(title)}</title>
<style>
  body { margin: 0; padding: 24px; background: #05090a; color: #d9e8e4; font-family: Consolas, 'JetBrains Mono', monospace; }
  h1 { font-size: 18px; letter-spacing: .18em; margin: 0 0 6px; }
  .sub { color: #7d948f; font-size: 12px; margin-bottom: 20px; }
  section { margin: 0 0 28px; border: 1px solid rgba(121,226,196,.22); padding: 12px; }
  header { display: flex; align-items: baseline; gap: 12px; margin-bottom: 10px; }
  h2 { font-size: 14px; margin: 0; letter-spacing: .12em; }
  .verdict { font-size: 11px; padding: 1px 8px; border: 1px solid currentColor; }
  .verdict.pass { color: #6ee7a8; } .verdict.warn { color: #ffcc66; } .verdict.fail { color: #ff5b46; }
  .meta { color: #7d948f; font-size: 11px; }
  ul.issues { list-style: none; margin: 10px 0 0; padding: 0; font-size: 12px; }
  ul.issues li { padding: 2px 0; }
  ul.issues li.fail { color: #ff8a75; } ul.issues li.warn { color: #ffcc66; } ul.issues li.ok { color: #6ee7a8; }
  .advice { margin-top: 22px; color: #7d948f; font-size: 11px; line-height: 1.7; }
</style></head>
<body>
<h1>${escapeHtml(title)}</h1>
<div class="sub">${entries.length} 屏 · ${total} 条门禁 · 主题 ${escapeHtml(options.theme.id)}</div>
${body}
<div class="advice">看图先看三件事：① 有没有越界/贴边；② 文字是否被截；③ 可点块是否够大。<br/>
帧坐标就是运行期 DOM 的坐标，这一页与实机排版同源。</div>
</body></html>`;
}
