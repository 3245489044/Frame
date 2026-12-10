/**
 * 静态校验：**配方还没算布局就先判对错**。
 *
 * 这一层只做"能不看数据就判定"的事：schema、id 唯一、kind、token 是否存在、
 * 控件动作是否写了、节点预算。数据相关的问题（绑定取不到值、文字截断、对比度）
 * 必须等布局算出来才知道，归门禁管（`gates.ts`）。
 */

import type { UiCondition, UiIssue, UiNode, UiScreen, UiStyle, UiTheme } from './types.js';
import { parseColor, parseLength } from './tokens.js';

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

function spaceTokens(node: UiNode, theme: UiTheme, out: UiIssue[], screen: string): void {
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
  conditionPath(node.visibleWhen, id, out, screen.id);
  spaceTokens(node, theme, out, screen.id);

  if ((kind === 'text' || kind === 'button') && !node.text && !node.control?.action) {
    out.push({ code: 'ui/missing-text', severity: 'warn', screen: screen.id, node: id, detail: '文本节点没有 text 规格' });
  }
  if (kind === 'button' && !node.control?.action) {
    out.push({ code: 'ui/missing-action', severity: 'fail', screen: screen.id, node: id, detail: '按钮没有 control.action' });
  }
  if ((kind === 'input' || kind === 'select') && !node.control?.action) {
    out.push({ code: 'ui/missing-action', severity: 'fail', screen: screen.id, node: id, detail: '输入控件没有 control.action' });
  }
  if (kind === 'select' && !(node.control?.options?.length)) {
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

export function validateScreen(screen: UiScreen, theme: UiTheme): UiIssue[] {
  const out: UiIssue[] = [];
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