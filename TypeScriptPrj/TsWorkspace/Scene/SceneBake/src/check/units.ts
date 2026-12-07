/**
 * 声明级校验：单位口径与死键。
 *
 * 这两类错误此前只能靠「烘焙出来看着不对」发现，因为它们既不是语法错、也不是预算超：
 *
 * 1. **单位**：`ellipsoid.size` 是三轴**直径**（内部除以 2），而 `domeShell.radius`、
 *    `skullCap.radii` 收的是**半轴**。于是 `"radius": "@shoulderR.size.0 * 1.10"` 会把
 *    一个直径当半径用——肩甲直接大一倍，而配方本身完全合法。判据不是「读代码猜」，
 *    而是「半径类字段引用 `.size.n` 时必须显式 ×0.5 或 /2」：写成 `* 0.5 * 1.10`
 *    就说明作者知道自己在换算。
 * 2. **死键**：`locRules` 里登记了规则，但没有任何节点引用它（`node.loc`）。
 *    改名 `boot` → `sabaton` 之后旧规则留在原地，报告照样是 pass，
 *    但「这一条规则到底生不生效」已经无从判断。
 *
 * 两者都产出 warning：它们不影响可交付性，但必须在报告里可见，
 * 否则「参数对了但单位错了」会被下一次改动再次复现。
 */

import type { Diagnostic, SceneDecl } from "scene-framework";

/** 半轴语义的字段：引用别人的 `size`（直径）时必须显式换算。 */
const HALF_EXTENT_PARAMS: Readonly<Record<string, readonly string[]>> = {
  domeShell: ["radius", "height", "flange", "lip"],
  skullCap: ["radii"],
  crownRing: ["radius"],
  boot: ["shaftTopWidth", "shaftDepth"],
};

const SIZE_REFERENCE = /@[A-Za-z0-9_-]+\.size(\.[0-9])?/;
const HALF_FACTOR = /(\*\s*0\.5|\*\s*1\s*\/\s*2|\)\s*\/\s*2|r\s*\/\s*2)/;

/** 递归收集参数里的字符串（数组/对象都走一遍），返回 `路径 → 表达式`。 */
function strings(value: unknown, path: string, out: Map<string, string>): void {
  if (typeof value === "string") {
    out.set(path, value);
    return;
  }
  if (Array.isArray(value)) {
    value.forEach((item, index) => strings(item, `${path}[${index}]`, out));
    return;
  }
  if (value && typeof value === "object") {
    for (const [key, item] of Object.entries(value as Record<string, unknown>)) {
      strings(item, `${path}.${key}`, out);
    }
  }
}

/**
 * 单位检查：半径类字段引用 `.size.n` 却没做半轴换算 → `props/param-unit`。
 *
 * 只看**声明里还带表达式**的节点：派生层已经把数字解成常量，那时信息已丢，
 * 所以这项校验必须发生在 `resolveDerive` 之前（`load.ts` 的装载期）。
 */
export function checkParamUnits(decl: SceneDecl): Diagnostic[] {
  const diagnostics: Diagnostic[] = [];
  for (const node of decl.nodes) {
    const fields = HALF_EXTENT_PARAMS[node.kind];
    if (!fields) continue;
    const collected = new Map<string, string>();
    strings(node.params ?? {}, `${node.id}.params`, collected);
    for (const [path, expression] of collected) {
      const field = path.split(".").pop() ?? "";
      const root = field.replace(/\[[0-9]+\]$/, "");
      if (!fields.includes(root)) continue;
      if (!SIZE_REFERENCE.test(expression)) continue;
      if (HALF_FACTOR.test(expression)) continue;
      diagnostics.push({
        severity: "warning",
        code: "props/param-unit",
        message:
          `${node.id} 的 ${root} 是半轴口径，却直接引用了直径表达式 "${expression}"——` +
          `显式 ×0.5（如 "@shoulderR.size.0 * 0.5 * 1.10"）才说明换算成立`,
        path,
        nodeId: node.id,
      });
    }
  }
  return diagnostics;
}

/**
 * 死键检查：`locRules` 里没有任何节点 `loc` 引用的规则 → `recipe/loc-rule-dead`。
 *
 * 只判「有没有节点用它」。规则之间互相引用（`@loc.x.*`）不算使用：
 * 引用的前提是那条规则本身有落点，否则表达式解出的是空集合。
 */
export function checkLocRuleUsage(decl: SceneDecl, locRules: unknown): Diagnostic[] {
  if (!locRules || typeof locRules !== "object" || Array.isArray(locRules)) return [];
  const used = new Set<string>();
  for (const node of decl.nodes) used.add(node.loc);
  for (const placement of decl.placements ?? []) used.add(placement.id);

  const diagnostics: Diagnostic[] = [];
  for (const key of Object.keys(locRules as Record<string, unknown>)) {
    if (used.has(key)) continue;
    diagnostics.push({
      severity: "warning",
      code: "recipe/loc-rule-dead",
      message: `locRules.${key} 没有任何节点引用（node.loc 里没有这个名字）——改名或删除，别留悬空的规则`,
      path: `locRules.${key}`,
    });
  }
  return diagnostics;
}
