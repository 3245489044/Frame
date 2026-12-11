/**
 * 静态校验：**配方还没算布局就先判对错**。
 *
 * 这一层只做"能不看数据就判定"的事：schema、id 唯一、kind、token 是否存在、
 * 控件动作是否写了、节点预算。数据相关的问题（绑定取不到值、文字截断、对比度）
 * 必须等布局算出来才知道，归门禁管（`gates.ts`）。
 */

import type { UiComponents, UiCondition, UiIssue, UiRigs, UiNode, UiScreen, UiStyle, UiTheme } from '../spec/types.js';
import { parseColor, parseLength } from '../spec/tokens.js';
import { resolveScreen } from '../expand/components.js';
import { resolveLayers } from '../expand/layers.js';
import { collectAssetRefs } from '../expand/assets.js';

const KINDS = new Set(['box', 'text', 'bar', 'rule', 'list', 'grid', 'button', 'input', 'select', 'spacer']);
const DEPTH_LIMIT = 12;

function styleTokens(style: UiStyle | undefined, theme: UiTheme, nodeId: string, out: UiIssue[], screen: string): void {
  if (!style) return;
  const push = (code: string, detail: string): void => {
    out.push({ code, severity: 'fail', screen, node: nodeId, detail });
  };
  const colorKeys = ['bg', 'color', 'border', 'fill', 'track'] as const;
  for (const key of colorKeys) {
    const value = style[key];
    if (value === undefined || typeof value !== 'string') continue;
    if (theme.colors[value] !== undefined) continue;
    if (parseColor(value)) continue;
    push('ui/unknown-token', `颜色 ${key}='${value}' 既不在主题里也不是合法颜色`);
  }
  if (style.font !== undefined && theme.type[style.font] === undefined) {
    push('ui/unknown-token', `字级 '${style.font}' 未在主题登记`);
  }
  if (style.shadow !== undefined && theme.shadow?.[style.shadow] === undefined) {
    push('ui/unknown-token', `阴影 '${style.shadow}' 未在主题登记`);
  }
  if (style.textShadow !== undefined && theme.textShadow?.[style.textShadow] === undefined) {
    push('ui/unknown-token', `文字阴影 '${style.textShadow}' 未在主题登记`);
  }
  if (style.transform !== undefined) {
    const t = style.transform;
    const origin = t.origin;
    if (origin !== undefined && typeof origin === 'object') {
      for (const key of ['x', 'y'] as const) {
        const value = origin[key];
        if (typeof value !== 'number' || !Number.isFinite(value) || value < 0 || value > 1) {
          push('ui/bad-transform', `transform.origin.${key} 必须是 0..1 的比例，收到 ${String(value)}`);
        }
      }
    } else if (origin !== undefined && !['center', 'top-left', 'top', 'bottom'].includes(origin)) {
      push('ui/bad-transform', `transform.origin 只接受 center/top-left/top/bottom 或 {x,y}，收到 '${String(origin)}'`);
    }
    if (typeof t.scale === 'number' && (!Number.isFinite(t.scale) || t.scale <= 0)) {
      push('ui/bad-transform', `transform.scale 必须 > 0，收到 ${t.scale}`);
    }
    if (typeof t.rotate === 'number' && !Number.isFinite(t.rotate)) {
      push('ui/bad-transform', `transform.rotate 必须是有限角度，收到 ${t.rotate}`);
    }
  }
  if (style.image !== undefined) {
    // 只认能离线复现的两种来源：内嵌 data URI 与 http(s)。相对路径在预览页/运行期是两套根。
    const image = style.image;
    if (typeof image === 'string') {
      if (!/^(data:image\/|https?:\/\/)/.test(image)) {
        push('ui/bad-image', `背景图只接受 data:image/* 或 http(s) URL，收到 '${image.slice(0, 32)}…'`);
      }
    } else if (typeof image?.bind !== 'string' || image.bind.length === 0) {
      push('ui/bad-image', '背景图绑定缺少 bind 路径');
    }
  }
  if (style.imageFit !== undefined && style.imageFit !== 'cover' && style.imageFit !== 'contain') {
    push('ui/bad-image', `imageFit 只接受 cover/contain，收到 '${String(style.imageFit)}'`);
  }
  if (style.radius !== undefined) {
    if (typeof style.radius === 'string' && style.radius.startsWith('rad:')) {
      const index = Number(style.radius.slice(4));
      if (!Number.isFinite(index) || index < 0 || index >= theme.radius.length) {
        push('ui/unknown-token', `圆角刻度 '${style.radius}' 超出主题 ${theme.radius.length} 档`);
      }
    } else if (parseLength(style.radius, theme).mode !== 'px') {
      push('ui/unknown-token', `圆角只接受 px 或 rad:N，收到 '${String(style.radius)}'`);
    }
  }
}

function spaceTokens(
  node: Pick<UiNode, 'id' | 'gap' | 'padding' | 'grid' | 'width' | 'height'>,
  theme: UiTheme,
  out: UiIssue[],
  screen: string,
): void {
  const check = (value: unknown): void => {
    if (typeof value !== 'string' || !value.startsWith('sp:')) return;
    const index = Number(value.slice(3));
    if (!Number.isFinite(index) || index < 0 || index >= theme.space.length) {
      out.push({
        code: 'ui/unknown-token', severity: 'fail', screen, node: node.id,
        detail: `间距刻度 '${value}' 超出主题 ${theme.space.length} 档`,
      });
    }
  };
  check(node.gap);
  if (Array.isArray(node.padding)) node.padding.forEach(check);
  else check(node.padding);
  check(node.grid?.gap);
  check(node.width);
  check(node.height);
}

function conditionPath(condition: UiCondition | undefined, nodeId: string, out: UiIssue[], screen: string): void {
  if (!condition) return;
  if (!condition.path) {
    out.push({ code: 'ui/bad-condition', severity: 'fail', screen, node: nodeId, detail: '条件缺 path' });
  }
  conditionPath(condition.not, nodeId, out, screen);
}

/** 遍历节点树；重复模板（repeat.item）单独算一棵子树。 */
function walk(
  node: UiNode,
  depth: number,
  screen: UiScreen,
  theme: UiTheme,
  seen: Map<string, number>,
  out: UiIssue[],
): number {
  const id = String(node.id ?? '');
  let count = 1;
  if (id === '') {
    out.push({ code: 'ui/missing-id', severity: 'fail', screen: screen.id, node: '?', detail: '节点缺 id' });
  } else {
    const previous = seen.get(id);
    if (previous !== undefined) {
      out.push({
        code: 'ui/duplicate-id', severity: 'fail', screen: screen.id, node: id,
        detail: `同屏重复 id（第 ${previous + 1} 次出现）`,
      });
    }
    seen.set(id, (previous ?? 0) + 1);
  }
  const kind = node.kind ?? 'box';
  if (node.use) {
    out.push({
      code: 'ui/unresolved-component', severity: 'fail', screen: screen.id, node: id,
      detail: `节点仍引用组件 "${node.use}"：校验前必须先 resolveScreen，或给 bakeScreen 传 components`,
    });
  }
  if (node.layer !== undefined) {
    out.push({
      code: 'ui/unresolved-layer', severity: 'fail', screen: screen.id, node: id,
      detail: `节点仍引用骨架 "${node.layer}"：校验前必须先 resolveLayers，或给 bakeScreen 传 layers`,
    });
  }
  if (node.fit !== undefined) {
    const fit = node.fit;
    if (typeof fit.w !== 'number' || typeof fit.h !== 'number'
      || !Number.isFinite(fit.w) || !Number.isFinite(fit.h) || fit.w <= 0 || fit.h <= 0) {
      out.push({
        code: 'ui/bad-fit', severity: 'fail', screen: screen.id, node: id,
        detail: `fit 的 w/h 必须是正数，收到 ${String(fit.w)}×${String(fit.h)}`,
      });
    }
    if (fit.mode !== undefined && fit.mode !== 'contain' && fit.mode !== 'cover') {
      out.push({
        code: 'ui/bad-fit', severity: 'fail', screen: screen.id, node: id,
        detail: `fit.mode 只接受 contain/cover，收到 '${String(fit.mode)}'`,
      });
    }
  }
  if (!KINDS.has(kind)) {
    out.push({ code: 'ui/bad-kind', severity: 'fail', screen: screen.id, node: id, detail: `未知 kind '${kind}'` });
  }
  if (depth > DEPTH_LIMIT) {
    out.push({
      code: 'ui/depth', severity: 'warn', screen: screen.id, node: id,
      detail: `嵌套 ${depth} 层，超过 ${DEPTH_LIMIT} 层后更难维护`,
    });
  }
  styleTokens(node.style, theme, id, out, screen.id);
  for (const state of Object.values(node.states ?? {})) {
    styleTokens(state.style, theme, id, out, screen.id);
    conditionPath(state.when, id, out, screen.id);
  }
  for (const entry of node.responsive ?? []) {
    conditionPath(entry.when, id, out, screen.id);
    styleTokens(entry.style, theme, id, out, screen.id);
    spaceTokens({ ...node, ...entry, id }, theme, out, screen.id);
    if (entry.grid?.cellColor !== undefined && typeof entry.grid.cellColor === 'string') {
      if (theme.colors[entry.grid.cellColor] === undefined && !parseColor(entry.grid.cellColor)) {
        out.push({ code: 'ui/unknown-token', severity: 'fail', screen: screen.id, node: id, detail: `格线色 '${entry.grid.cellColor}' 未登记` });
      }
    }
  }
  conditionPath(node.visibleWhen, id, out, screen.id);
  conditionPath(node.control?.disabledWhen, id, out, screen.id);
  conditionPath(node.interaction?.disabledWhen, id, out, screen.id);
  spaceTokens(node, theme, out, screen.id);

  const grid = node.grid;
  if (grid?.cellColor !== undefined && typeof grid.cellColor === 'string') {
    if (theme.colors[grid.cellColor] === undefined && !parseColor(grid.cellColor)) {
      out.push({ code: 'ui/unknown-token', severity: 'fail', screen: screen.id, node: id, detail: `格线色 '${grid.cellColor}' 未登记` });
    }
  }
  if (grid?.place !== undefined && (grid.columns === undefined || grid.cellHeight === undefined)) {
    out.push({
      code: 'ui/bad-grid', severity: 'fail', screen: screen.id, node: id,
      detail: 'grid.place 需要同时写 columns 与 cellHeight，否则落格尺寸不可复现',
    });
  }
  if (node.scroll !== undefined && node.scroll !== 'y' && node.scroll !== 'x' && node.scroll !== 'both') {
    out.push({ code: 'ui/bad-scroll', severity: 'fail', screen: screen.id, node: id, detail: `scroll 只接受 y/x/both，收到 '${String(node.scroll)}'` });
  }
  if (node.interaction && !node.interaction.action && !node.interaction.actionBind) {
    out.push({ code: 'ui/missing-action', severity: 'fail', screen: screen.id, node: id, detail: 'interaction 没有 action' });
  }
  if (node.interaction?.value !== undefined && node.interaction.value.trim() === '') {
    out.push({ code: 'ui/bad-bind', severity: 'fail', screen: screen.id, node: id, detail: 'interaction.value 是空路径' });
  }

  if ((kind === 'text' || kind === 'button') && !node.text && !node.control?.action && !node.control?.actionBind) {
    out.push({ code: 'ui/missing-text', severity: 'warn', screen: screen.id, node: id, detail: '文本节点没有 text 规格' });
  }
  if (kind === 'button' && !node.control?.action && !node.control?.actionBind) {
    out.push({ code: 'ui/missing-action', severity: 'fail', screen: screen.id, node: id, detail: '按钮没有 control.action' });
  }
  if ((kind === 'input' || kind === 'select') && !node.control?.action && !node.control?.actionBind) {
    out.push({ code: 'ui/missing-action', severity: 'fail', screen: screen.id, node: id, detail: '输入控件没有 control.action' });
  }
  if (kind === 'select' && !(node.control?.options?.length) && node.control?.optionsBind === undefined) {
    out.push({ code: 'ui/missing-options', severity: 'fail', screen: screen.id, node: id, detail: 'select 没有 options' });
  }
  if (kind === 'bar') {
    if (!node.bar?.value) {
      out.push({ code: 'ui/missing-bind', severity: 'fail', screen: screen.id, node: id, detail: 'bar 缺 value 绑定' });
    }
    if (node.bar?.thickness !== undefined && node.bar.thickness <= 0) {
      out.push({ code: 'ui/bad-size', severity: 'fail', screen: screen.id, node: id, detail: 'bar.thickness 必须 > 0' });
    }
  }
  if (node.repeat) {
    if (!node.repeat.bind) {
      out.push({ code: 'ui/missing-bind', severity: 'fail', screen: screen.id, node: id, detail: 'repeat 缺 bind' });
    }
    count += walk(node.repeat.item, depth + 1, screen, theme, seen, out);
  }
  for (const child of node.children ?? []) {
    count += walk(child, depth + 1, screen, theme, seen, out);
  }
  return count;
}

export function validateScreen(
  screen: UiScreen,
  theme: UiTheme,
  components?: UiComponents,
  layers?: UiRigs,
): UiIssue[] {
  const out: UiIssue[] = [];
  const resolved = components ? resolveScreen(screen, components) : null;
  if (resolved) {
    out.push(...resolved.issues);
    screen = resolved.screen;
  }
  const expanded = layers ? resolveLayers(screen, layers) : null;
  if (expanded) {
    out.push(...expanded.issues);
    screen = expanded.screen;
  }
  if (screen.schema !== 'ui-screen/v1') {
    out.push({ code: 'ui/schema', severity: 'fail', screen: screen.id ?? '?', detail: `schema 应为 ui-screen/v1，收到 '${String(screen.schema)}'` });
  }
  if (screen.theme !== theme.id) {
    out.push({
      code: 'ui/theme-mismatch', severity: 'fail', screen: screen.id,
      detail: `配方声明主题 '${screen.theme}'，装载的是 '${theme.id}'`,
    });
  }
  const count = walk(screen.root, 0, screen, theme, new Map(), out);
  for (const id of collectAssetRefs(screen)) {
    if (!screen.assets || !(id in screen.assets)) {
      out.push({
        code: 'ui/unknown-asset', severity: 'fail', screen: screen.id,
        detail: `引用了不存在的图片资源 "${id}"（assets 里没有这一条）`,
      });
    }
  }
  for (const [id, url] of Object.entries(screen.assets ?? {})) {
    if (typeof url !== 'string' || !/^(data:|https?:)/.test(url)) {
      out.push({
        code: 'ui/bad-asset', severity: 'fail', screen: screen.id,
        detail: `资源 "${id}" 不是 data:/http(s): URL`,
      });
    }
  }
  const budget = screen.budget?.nodes ?? 220;
  if (count > budget) {
    out.push({
      code: 'ui/budget', severity: count > budget * 2 ? 'fail' : 'warn', screen: screen.id,
      detail: `节点 ${count} 个，超过预算 ${budget} 个`,
    });
  }
  for (const color of Object.values(theme.colors)) {
    if (!parseColor(color)) {
      out.push({ code: 'ui/bad-token-color', severity: 'fail', screen: screen.id, detail: `主题色 '${color}' 不可解析` });
    }
  }
  return out;
}

/** 供烘焙脚本一次性校验主题本身（不需要屏）。 */
export function validateTheme(theme: UiTheme): UiIssue[] {
  const out: UiIssue[] = [];
  if (theme.schema !== 'ui-theme/v1') {
    out.push({ code: 'ui/schema', severity: 'fail', screen: 'theme', detail: `主题 schema 应为 ui-theme/v1` });
  }
  for (const [name, color] of Object.entries(theme.colors)) {
    if (!parseColor(color)) {
      out.push({ code: 'ui/bad-token-color', severity: 'fail', screen: 'theme', detail: `色 token '${name}' 不可解析：'${color}'` });
    }
  }
  if (!theme.type.body) {
    out.push({ code: 'ui/missing-token', severity: 'fail', screen: 'theme', detail: '缺少 body 字级' });
  }
  if (theme.space.length === 0) {
    out.push({ code: 'ui/missing-token', severity: 'fail', screen: 'theme', detail: '间距刻度为空' });
  }
  return out;
}