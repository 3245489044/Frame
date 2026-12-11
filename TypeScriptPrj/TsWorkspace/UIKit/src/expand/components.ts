/**
 * 组件展开：把 `{ "use": "panel", "params": {…}, "children": [...] }` 换成模板实参化后的节点树。
 *
 * 为什么要放在引擎里而不是烘焙脚本里：产品运行期也要画同一棵树，
 * 如果只在烘焙时展开，运行期就得再写一份等价逻辑——两份实现迟早漂移。
 *
 * 规则（刻意做窄，够用即可）：
 * - `{{name}}` 插值：整串命中时保留原始类型（`"{{pad}}"` → `"sp:4"`、`"{{n}}"` → `4`）；
 *   混在文本里按字符串拼接；取不到的参数记 `ui/param-missing`（warn）并留空。
 * - `{ "slot": "body" }` 占位：替换成实例的 `slots.body`，`children` 等价于 `slots.body`。
 * - 实例上的 `style` 与模板根 `style` 合并（实例优先），尺寸类字段实例直接覆盖。
 * - 展开后的节点 id 统一加实例前缀 `<实例id>/`，屏内两处复用同一组件不会撞 id。
 * - 组件嵌套组件是允许的，但同一个组件不能出现在自己的展开栈里（`ui/component-cycle`）。
 */

import type { UiComponent, UiComponents, UiIssue, UiNode, UiScreen } from '../spec/types.js';

const WHOLE = /^\{\{\s*([\w.-]+)\s*\}\}$/;
const INLINE = /\{\{\s*([\w.-]+)\s*\}\}/g;

interface SubstResult {
  readonly value: unknown;
  readonly missing: readonly string[];
}

function substitute(value: unknown, params: Readonly<Record<string, unknown>>): SubstResult {
  const missing = new Set<string>();
  const walk = (input: unknown): unknown => {
    if (typeof input === 'string') {
      const whole = WHOLE.exec(input);
      if (whole) {
        if (whole[1] in params) return params[whole[1]];
        missing.add(whole[1]);
        return '';
      }
      return input.replace(INLINE, (_, key: string) => {
        if (key in params) return String(params[key]);
        missing.add(key);
        return '';
      });
    }
    if (Array.isArray(input)) return input.map(walk);
    if (input !== null && typeof input === 'object') {
      const out: Record<string, unknown> = {};
      for (const [key, entry] of Object.entries(input as Record<string, unknown>)) out[key] = walk(entry);
      return out;
    }
    return input;
  };
  return { value: walk(value), missing: [...missing] };
}

/**
 * 把模板里的 `slot` 占位**就地摊平**成实例内容。
 *
 * 刻意不包一层容器：多套一层 flex 盒子会让孩子失去收缩能力，
 * 固定高度面板（dialog）就会直接越界，所以槽位只作纯占位，不吃布局。
 */
function fillSlots(node: UiNode, slots: Readonly<Record<string, readonly UiNode[]>>): UiNode {
  if (!node.children) return node;
  const children = node.children.flatMap((child): UiNode[] => {
    if (child.slot) return [...(slots[child.slot] ?? [])];
    return [fillSlots(child, slots)];
  });
  return { ...node, children };
}

function prefixIds(node: UiNode, prefix: string): UiNode {
  const children = node.children?.map((child) => prefixIds(child, prefix));
  return { ...node, id: `${prefix}${node.id}`, children };
}

/** 尺寸/布局类字段：实例写了的直接覆盖模板根。 */
const OVERRIDE_KEYS = [
  'width', 'height', 'minWidth', 'maxWidth', 'minHeight', 'maxHeight',
  'padding', 'gap', 'flow', 'align', 'justify', 'grow', 'visibleWhen', 'responsive', 'anchor', 'offset', 'z',
] as const;

export interface ResolveResult {
  readonly screen: UiScreen;
  readonly issues: readonly UiIssue[];
}

export function resolveScreen(screen: UiScreen, components?: UiComponents): ResolveResult {
  if (!components || Object.keys(components).length === 0) {
    if (!hasUse(screen.root)) return { screen, issues: [] };
  }
  const issues: UiIssue[] = [];
  const table = components ?? {};

  const expand = (node: UiNode, stack: readonly string[]): UiNode[] => {
    if (!node.use) {
      const children = node.children?.flatMap((child) => expand(child, stack));
      return [{ ...node, children }];
    }

    const component: UiComponent | undefined = table[node.use];
    if (!component) {
      issues.push({
        code: 'ui/unknown-component',
        severity: 'fail',
        screen: screen.id,
        node: node.id,
        detail: `use="${node.use}" 不在组件表里（已注册：${Object.keys(table).join(', ') || '无'}）`,
      });
      return [];
    }
    if (stack.includes(component.id)) {
      issues.push({
        code: 'ui/component-cycle',
        severity: 'fail',
        screen: screen.id,
        node: node.id,
        detail: `组件循环引用：${[...stack, component.id].join(' → ')}`,
      });
      return [];
    }

    const params = { ...(component.params ?? {}), ...(node.params ?? {}) };
    const { value, missing } = substitute(component.root, params);
    if (missing.length > 0) {
      issues.push({
        code: 'ui/param-missing',
        severity: 'warn',
        screen: screen.id,
        node: node.id,
        detail: `组件 ${component.id} 缺少参数：${missing.join(', ')}`,
      });
    }

    const slots: Record<string, readonly UiNode[]> = {
      ...(node.slots ?? {}),
      ...(node.children ? { body: node.children } : {}),
    };
    const filled = fillSlots(value as UiNode, slots);

    const overrides: Record<string, unknown> = {};
    for (const key of OVERRIDE_KEYS) {
      const entry = (node as unknown as Record<string, unknown>)[key];
      if (entry !== undefined) overrides[key] = entry;
    }
    const merged: UiNode = {
      ...filled,
      ...(overrides as Partial<UiNode>),
      style: { ...(filled.style ?? {}), ...(node.style ?? {}) },
    };

    const prefix = `${node.id}/`;
    const renamed = prefixIds(merged, prefix);
    return expand(renamed, [...stack, component.id]);
  };

  const roots = expand(screen.root, []);
  const root = roots.length === 1
    ? roots[0]
    : { ...screen.root, use: undefined, children: roots, id: screen.root.id };

  return { screen: { ...screen, root }, issues };
}

function hasUse(node: UiNode): boolean {
  if (node.use) return true;
  return (node.children ?? []).some((child) => hasUse(child));
}