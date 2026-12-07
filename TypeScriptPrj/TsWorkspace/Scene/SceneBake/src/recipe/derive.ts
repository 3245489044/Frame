/**
 * 派生层（derive）：让节点参数与落点之间可以互相引用，而不是各写一份数字。
 *
 * 解决的问题很具体：角色配方里「颈甲半径 = 头宽 × 1.35」「发盖半轴 = 颅骨半轴 × 1.05」
 * 「长发从头顶垂到脖子」这类关系，此前只能由人先把乘出来的数字算好再填进去。头一改，
 * 这些数字全部失配，于是每改一次头围就要重算七八处形状——这正是「反复调参」的机器形态。
 *
 * 写法（只出现在字符串里，不新增 JSON 结构）：
 *
 * ```json
 * { "id": "gorget", "kind": "lathe",
 *   "params": { "profile": [[0, "@loc.gorgetAt.origin.1"], ["@head.size.0 * 0.66", 1.48]] } }
 * ```
 *
 * 语法：`@节点id.参数名` / `@loc.落点名.字段.索引` / `@bone.骨点名.分量`，后接任意多层 `.索引` 或 `[索引]`，
 * 配合 `+ - * / ( )` 与数字。求值顺序按依赖自动排序（迭代到不动点），引用成环或引用
 * 不存在的键都直接抛错，不做静默兜底——静默兜底会让「改了却没生效」变成看不见的 bug。
 */

import type { SceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";

type Json = unknown;
type Lookup = ReadonlyMap<string, Record<string, unknown>>;

/** 已知函数算子：参数已求值为数字；参数数不足抛错，不静默兜底。 */
const KNOWN_FUNCTIONS: Readonly<Record<string, (args: number[]) => number>> = {
  clamp: (a) => {
    need(a, 3, "clamp");
    return Math.min(Math.max(a[0] as number, a[1] as number), a[2] as number);
  },
  lerp: (a) => {
    need(a, 3, "lerp");
    const t = Math.min(Math.max(a[2] as number, 0), 1);
    return (a[0] as number) + ((a[1] as number) - (a[0] as number)) * t;
  },
  min: (a) => (a.length >= 2 ? Math.min(...a) : arity("min", a.length)),
  max: (a) => (a.length >= 2 ? Math.max(...a) : arity("max", a.length)),
  abs: (a) => {
    need(a, 1, "abs");
    return Math.abs(a[0] as number);
  },
  /** cond(条件, 真值, 假值)：条件 >0.5 取真值，否则取假值。 */
  cond: (a) => {
    need(a, 3, "cond");
    return (a[0] as number) > 0.5 ? (a[1] as number) : (a[2] as number);
  },
  sqrt: (a) => {
    need(a, 1, "sqrt");
    const x = a[0] as number;
    if (x < 0) throw new SceneBakeError("derive/value-invalid", `sqrt 定义域为非负，实际: ${x}`, { op: "sqrt", x });
    return Math.sqrt(x);
  },
  floor: (a) => {
    need(a, 1, "floor");
    return Math.floor(a[0] as number);
  },
  ceil: (a) => {
    need(a, 1, "ceil");
    return Math.ceil(a[0] as number);
  },
  round: (a) => {
    need(a, 1, "round");
    return Math.round(a[0] as number);
  },
  pow: (a) => {
    need(a, 2, "pow");
    return Math.pow(a[0] as number, a[1] as number);
  },
  sign: (a) => {
    need(a, 1, "sign");
    return Math.sign(a[0] as number);
  },
  /** step(edge, x)：x < edge 取 0，否则取 1（阶跃）。 */
  step: (a) => {
    need(a, 2, "step");
    return (a[1] as number) < (a[0] as number) ? 0 : 1;
  },
  /** smoothstep(e0, e1, x)：在 [e0,e1] 间做 Hermite 平滑插值，结果 clamp 到 [0,1]。 */
  smoothstep: (a) => {
    need(a, 3, "smoothstep");
    const e0 = a[0] as number;
    const e1 = a[1] as number;
    const x = a[2] as number;
    if (e1 === e0) return x >= e0 ? 1 : 0;
    const t = Math.min(1, Math.max(0, (x - e0) / (e1 - e0)));
    return t * t * (3 - 2 * t);
  },
};

function need(args: number[], count: number, name: string): void {
  if (args.length !== count) throw new SceneBakeError("derive/arity", `${name} 需要 ${count} 个参数，实际 ${args.length}`, { name, args: args.length });
}

function arity(name: string, actual: number): never {
  throw new SceneBakeError("derive/arity", `${name} 至少需要 2 个参数，实际 ${actual}`, { name, args: actual });
}

interface ExpressionResult {
  readonly ok: boolean;
  readonly value: number;
}

interface Cursor extends ExpressionResult {
  readonly next: number;
}

function isExpression(value: Json): value is string {
  return typeof value === "string" && value.includes("@");
}

/** 引用求值：`id` + 路径段（字符串是键，数字是数组下标）。 */
function lookupRef(
  nodes: Lookup,
  locs: Lookup,
  bones: Lookup | undefined,
  id: string,
  path: readonly (string | number)[],
): number | undefined {
  let cursor: Json;
  let rest: readonly (string | number)[];

  if (id === "bone") {
    // `@bone.ankleL.1`：全身唯一的坐标来源。骨点表由 skeleton 段展开，
    // 不参与节点枚举，因此它是个「命名空间」而不是节点。
    const bone = bones?.get("_table");
    if (!bone) return undefined;
    cursor = bone;
    rest = path;
  } else if (id === "loc") {
    // `@loc.<规则名>.origin.1`：把形状锚在骨架上，而不是在配方里再抄一份坐标。
    const ruleId = path[0];
    const rule = typeof ruleId === "string" ? locs.get(ruleId) : undefined;
    if (!rule) return undefined;
    cursor = rule;
    rest = path.slice(1);
  } else {
    const params = nodes.get(id);
    if (!params) return undefined;
    cursor = params;
    rest = path;
  }

  for (const segment of rest) {
    if (cursor === null || typeof cursor !== "object") return undefined;
    if (typeof segment === "number") {
      if (!Array.isArray(cursor)) return undefined;
      cursor = cursor[segment];
    } else {
      if (Array.isArray(cursor)) return undefined;
      cursor = (cursor as Record<string, unknown>)[segment];
    }
  }
  return typeof cursor === "number" && Number.isFinite(cursor) ? cursor : undefined;
}

function parseRef(source: string, start: number, nodes: Lookup, locs: Lookup, bones: Lookup | undefined): Cursor {
  let cursor = start + 1;
  const idMatch = /^[A-Za-z0-9_-]+/.exec(source.slice(cursor));
  if (!idMatch) {
    throw new SceneBakeError("derive/syntax", `引用缺少节点 id: …${source.slice(start, start + 8)}`, { source, start });
  }
  const id = idMatch[0];
  cursor += id.length;

  const path: (string | number)[] = [];
  for (;;) {
    if (source[cursor] === ".") {
      const word = /^[A-Za-z0-9_-]+/.exec(source.slice(cursor + 1));
      if (!word) {
        throw new SceneBakeError("derive/syntax", `引用路径为空: @${id}.${source.slice(cursor + 1)}`, { source, id });
      }
      path.push(/^\d+$/.test(word[0]) ? Number(word[0]) : word[0]);
      cursor += 1 + word[0].length;
      continue;
    }
    if (source[cursor] === "[") {
      const close = source.indexOf("]", cursor);
      const body = close < 0 ? "" : source.slice(cursor + 1, close);
      const index = Number(body);
      if (close < 0 || body.length === 0 || !Number.isInteger(index) || index < 0) {
        throw new SceneBakeError("derive/syntax", `引用下标非法: @${id}[${body}]`, { source, id });
      }
      path.push(index);
      cursor = close + 1;
      continue;
    }
    break;
  }

  if (path.length === 0) {
    throw new SceneBakeError("derive/syntax", `引用必须指到具体参数: @${id}`, { source, id });
  }
  const value = lookupRef(nodes, locs, bones, id, path);
  return { ok: value !== undefined, value: value ?? Number.NaN, next: cursor };
}

/** 递归下降求值：四则运算、括号、一元负号、函数算子与条件分支。 */
function evaluate(source: string, nodes: Lookup, locs: Lookup, bones: Lookup | undefined): ExpressionResult {
  let cursor = 0;
  let unresolved = false;

  function skip(): void {
    while (cursor < source.length && /\s/.test(source[cursor])) cursor++;
  }

  function expression(): number {
    let value = term();
    for (;;) {
      skip();
      const op = source[cursor];
      if (op !== "+" && op !== "-") return value;
      cursor++;
      const right = term();
      value = op === "+" ? value + right : value - right;
    }
  }

  function term(): number {
    let value = factor();
    for (;;) {
      skip();
      const op = source[cursor];
      if (op !== "*" && op !== "/") return value;
      cursor++;
      const right = factor();
      value = op === "*" ? value * right : value / right;
    }
  }

  /** 解析函数名；命中已知算子则吃括号内逗号分隔参数，否则回退为普通标识符报错。 */
  function factor(): number {
    skip();
    const fnMatch = /^[A-Za-z][A-Za-z0-9_]*/.exec(source.slice(cursor));
    if (fnMatch) {
      const name = fnMatch[0];
      const ahead = source.slice(cursor + name.length);
      if (ahead.startsWith("(")) {
        const fn = KNOWN_FUNCTIONS[name];
        if (!fn) {
          throw new SceneBakeError("derive/syntax", `未知函数: ${name}（表达式: ${source}）`, { source, name });
        }
        cursor += name.length + 1; // 跳过名称与左括号
        const args: number[] = [];
        for (;;) {
          skip();
          if (source[cursor] === ")") {
            cursor++;
            break;
          }
          args.push(expression());
          skip();
          if (source[cursor] === ",") {
            cursor++;
            continue;
          }
          if (source[cursor] !== ")") {
            throw new SceneBakeError("derive/syntax", `函数参数分隔符非法: ${source}`, { source, name });
          }
          cursor++;
          break;
        }
        return fn(args);
      }
    }

    if (source[cursor] === "@") {
      const ref = parseRef(source, cursor, nodes, locs, bones);
      cursor = ref.next;
      if (!ref.ok) {
        unresolved = true;
        return Number.NaN;
      }
      return ref.value;
    }
    if (source[cursor] === "(") {
      cursor++;
      const value = expression();
      skip();
      if (source[cursor] !== ")") {
        throw new SceneBakeError("derive/syntax", `括号未闭合: ${source}`, { source });
      }
      cursor++;
      return value;
    }
    if (source[cursor] === "-") {
      cursor++;
      return -factor();
    }
    const match = /^\d*\.?\d+(?:[eE][+-]?\d+)?/.exec(source.slice(cursor));
    if (!match) {
      throw new SceneBakeError("derive/syntax", `期望数字/引用，实际读到 "${source.slice(cursor, cursor + 6)}"（表达式: ${source}）`, { source });
    }
    cursor += match[0].length;
    return Number(match[0]);
  }

  const value = expression();
  skip();
  if (cursor < source.length) {
    throw new SceneBakeError("derive/syntax", `表达式尾部有多余字符 "${source.slice(cursor)}"（表达式: ${source}）`, { source });
  }
  if (unresolved) return { ok: false, value: Number.NaN };
  if (!Number.isFinite(value)) {
    throw new SceneBakeError("derive/value-invalid", `表达式结果不是有限数: ${source}`, { source, value });
  }
  return { ok: true, value };
}

interface PassResult {
  readonly value: Json;
  readonly pending: boolean;
}

interface Counter {
  count: number;
  resolved: number;
}

/** 是否还残留未解的表达式（数组/对象要递归查）。 */
function hasExpression(value: Json): boolean {
  if (isExpression(value)) return true;
  if (Array.isArray(value)) return value.some(hasExpression);
  if (value !== null && typeof value === "object") {
    return Object.values(value as Record<string, unknown>).some(hasExpression);
  }
  return false;
}

function resolveValue(value: Json, nodes: Lookup, locs: Lookup, bones: Lookup | undefined, pending: Counter): PassResult {
  if (isExpression(value)) {
    const result = evaluate(value, nodes, locs, bones);
    if (!result.ok) {
      pending.count += 1;
      return { value, pending: true };
    }
    pending.resolved += 1;
    return { value: result.value, pending: false };
  }
  if (Array.isArray(value)) {
    let anyPending = false;
    const resolved = value.map((item) => {
      const child = resolveValue(item, nodes, locs, bones, pending);
      if (child.pending) anyPending = true;
      return child.value;
    });
    return { value: resolved, pending: anyPending };
  }
  if (value !== null && typeof value === "object") {
    let anyPending = false;
    const resolved: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value as Record<string, unknown>)) {
      const child = resolveValue(item, nodes, locs, bones, pending);
      if (child.pending) anyPending = true;
      resolved[key] = child.value;
    }
    return { value: resolved, pending: anyPending };
  }
  return { value, pending: false };
}

export interface DeriveReport {
  readonly decl: SceneDecl;
  /** 解过表达式的落点规则表（派生可能改写 origin/from/to）。 */
  readonly locRules: Record<string, unknown> | undefined;
  /** 被求值的表达式条数。 */
  readonly expressionCount: number;
}

/**
 * 把 decl 与 locRules 里的 `@` 表达式全部解成数字。
 *
 * 返回新对象（不修改入参），保证同一份配方在任何机器上解出同样的数字——
 * 这是这个层能进烘焙管线的前提：派生必须是纯函数，不能读时间/随机/环境。
 */
export interface DeriveOptions {
  /**
   * 骨点表（`expandSkeleton` 的输出）。存在时 `@bone.*` 可解；不存在时引用它会
   * 落到 `derive/unresolved`，而不是静默当成 0——静默兜底会让模型悄悄歪掉。
   */
  readonly bones?: Record<string, unknown>;
}

export function resolveDerive(
  decl: SceneDecl,
  locRules?: Record<string, unknown>,
  options: DeriveOptions = {},
): DeriveReport {
  const nodes = decl.nodes as unknown as readonly { id?: unknown; params?: Record<string, unknown> }[];
  const nodeLookup = new Map<string, Record<string, unknown>>();
  for (const node of nodes) {
    if (typeof node.id === "string" && node.params) nodeLookup.set(node.id, node.params);
  }

  // `bone` 是保留命名空间。配方里若真有节点叫 bone，它的参数就会被骨点表顶掉，
  // 症状是「写了 @bone.kneeL.1 却解出别的数」，所以直接拒，不留猜的余地。
  if (options.bones && nodeLookup.has("bone")) {
    throw new SceneBakeError("derive/reserved-id", "节点 id `bone` 是保留命名空间（骨点表），请改名", {
      id: "bone",
    });
  }
  const bonesLookup: Lookup | undefined = options.bones
    ? new Map<string, Record<string, unknown>>([["_table", options.bones]])
    : undefined;

  const locLookup = new Map<string, Record<string, unknown>>();
  const locEntries = locRules ? Object.entries(locRules) : [];
  for (const [key, value] of locEntries) {
    if (value && typeof value === "object") locLookup.set(key, value as Record<string, unknown>);
  }

  const workingNodes = nodes.map((node) => ({
    ...node,
    params: node.params ? { ...node.params } : node.params,
  }));
  let workingLocs: Record<string, unknown> | undefined = locRules ? { ...locRules } : undefined;

  for (let pass = 0; pass <= nodes.length + locEntries.length + 2; pass++) {
    const counter: Counter = { count: 0, resolved: 0 };

    for (let index = 0; index < workingNodes.length; index++) {
      const params = workingNodes[index].params;
      if (!params) continue;
      const id = typeof nodes[index].id === "string" ? (nodes[index].id as string) : `#${index}`;
      const resolved: Record<string, unknown> = {};
      for (const [key, value] of Object.entries(params)) {
        resolved[key] = resolveValue(value, nodeLookup, locLookup, bonesLookup, counter).value;
      }
      workingNodes[index].params = resolved;
      // 只有整节点收敛后才登记进引用表：半解状态（部分分量仍是表达式）若被下游
      // 当成数字引用，链式依赖会停在一个看似成功、实则错数的中间态。
      if (!hasExpression(resolved)) nodeLookup.set(id, resolved);
    }

    if (workingLocs) {
      const resolvedLocs: Record<string, unknown> = {};
      for (const [key, value] of Object.entries(workingLocs)) {
        const child = resolveValue(value, nodeLookup, locLookup, bonesLookup, counter);
        resolvedLocs[key] = child.value;
        if (!child.pending && value && typeof value === "object") {
          locLookup.set(key, child.value as Record<string, unknown>);
        }
      }
      workingLocs = resolvedLocs;
    }

    if (counter.count === 0) {
      return {
        decl: { ...decl, nodes: workingNodes } as unknown as SceneDecl,
        locRules: workingLocs,
        expressionCount: counter.resolved,
      };
    }
  }

  const stuck: string[] = [];
  for (const node of workingNodes) {
    if (!node.params) continue;
    for (const [key, value] of Object.entries(node.params)) {
      if (hasExpression(value)) stuck.push(`${String(node.id)}.${key} = ${JSON.stringify(value).slice(0, 120)}`);
    }
  }
  throw new SceneBakeError(
    "derive/unresolved",
    `派生表达式无法收敛（引用成环或引用了不存在的参数）：${stuck.slice(0, 6).join("；")}`,
    { stuck },
  );
}
