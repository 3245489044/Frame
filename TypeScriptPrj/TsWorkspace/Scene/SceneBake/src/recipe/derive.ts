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

/**
 * 表达式值：标量或向量。
 *
 * 向量只由引用产生（`@loc.x.origin` / `@node.size`），不需要新的字面量语法；
 * 运算一律按分量（标量自动广播），这样「沿落点取偏移再乘系数」不需要先拆下标。
 */
type Value = number | readonly number[];

/** 已知函数算子：参数已求值；参数数/维度不足抛错，不静默兜底。 */
const KNOWN_FUNCTIONS: Readonly<Record<string, (args: Value[], source: string) => Value>> = {
  clamp: (a, source) => {
    need(a, 3, "clamp");
    const [x, lo, hi] = scalars(a, "clamp", source);
    return Math.min(Math.max(x as number, lo as number), hi as number);
  },
  lerp: (a, source) => {
    need(a, 3, "lerp");
    const [from, to, t] = scalars(a, "lerp", source);
    const tt = Math.min(Math.max(t as number, 0), 1);
    return (from as number) + ((to as number) - (from as number)) * tt;
  },
  min: (a, source) => (a.length >= 2 ? Math.min(...scalars(a, "min", source)) : arity("min", a.length)),
  max: (a, source) => (a.length >= 2 ? Math.max(...scalars(a, "max", source)) : arity("max", a.length)),
  abs: (a, source) => {
    need(a, 1, "abs");
    return Math.abs(scalars(a, "abs", source)[0] as number);
  },
  /** cond(条件, 真值, 假值)：条件 >0.5 取真值，否则取假值。 */
  cond: (a, source) => {
    need(a, 3, "cond");
    const [condition, whenTrue, whenFalse] = scalars(a, "cond", source);
    return (condition as number) > 0.5 ? (whenTrue as number) : (whenFalse as number);
  },
  sqrt: (a, source) => {
    need(a, 1, "sqrt");
    const x = scalars(a, "sqrt", source)[0] as number;
    if (x < 0) throw new SceneBakeError("derive/value-invalid", `sqrt 定义域为非负，实际: ${x}`, { op: "sqrt", x });
    return Math.sqrt(x);
  },
  floor: (a, source) => {
    need(a, 1, "floor");
    return Math.floor(scalars(a, "floor", source)[0] as number);
  },
  ceil: (a, source) => {
    need(a, 1, "ceil");
    return Math.ceil(scalars(a, "ceil", source)[0] as number);
  },
  round: (a, source) => {
    need(a, 1, "round");
    return Math.round(scalars(a, "round", source)[0] as number);
  },
  pow: (a, source) => {
    need(a, 2, "pow");
    const [base, exponent] = scalars(a, "pow", source);
    return Math.pow(base as number, exponent as number);
  },
  sign: (a, source) => {
    need(a, 1, "sign");
    return Math.sign(scalars(a, "sign", source)[0] as number);
  },
  /** step(edge, x)：x < edge 取 0，否则取 1（阶跃）。 */
  step: (a, source) => {
    need(a, 2, "step");
    const [edge, x] = scalars(a, "step", source);
    return (x as number) < (edge as number) ? 0 : 1;
  },
  /** smoothstep(e0, e1, x)：在 [e0,e1] 间做 Hermite 平滑插值，结果 clamp 到 [0,1]。 */
  smoothstep: (a, source) => {
    need(a, 3, "smoothstep");
    const [e0, e1, x] = scalars(a, "smoothstep", source);
    if (e1 === e0) return (x as number) >= (e0 as number) ? 1 : 0;
    const t = Math.min(1, Math.max(0, ((x as number) - (e0 as number)) / ((e1 as number) - (e0 as number))));
    return t * t * (3 - 2 * t);
  },
  /** dot(a, b)：两个同维向量点积，返回标量。 */
  dot: (a, source) => {
    need(a, 2, "dot");
    const left = vectorOf(a[0]!, "dot", source);
    const right = vectorOf(a[1]!, "dot", source);
    if (left.length !== right.length) {
      throw new SceneBakeError(
        "derive/value-invalid",
        `dot 两侧维度不一致: ${left.length} vs ${right.length}（表达式: ${source}）`,
        { op: "dot", source },
      );
    }
    let sum = 0;
    for (let i = 0; i < left.length; i++) sum += (left[i] as number) * (right[i] as number);
    return sum;
  },
  /** length(v)：向量模长；标量按绝对值处理。 */
  length: (a, source) => {
    need(a, 1, "length");
    const value = a[0]!;
    if (typeof value === "number") return Math.abs(value);
    return Math.hypot(...value);
  },
};

function need(args: readonly Value[], count: number, name: string): void {
  if (args.length !== count) throw new SceneBakeError("derive/arity", `${name} 需要 ${count} 个参数，实际 ${args.length}`, { name, args: args.length });
}

function arity(name: string, actual: number): never {
  throw new SceneBakeError("derive/arity", `${name} 至少需要 2 个参数，实际 ${actual}`, { name, args: actual });
}

/** 向量判别（`Array.isArray` 对 `readonly number[]` 不收窄，统一走这个判别式）。 */
function isVectorValue(value: Value): value is readonly number[] {
  return Array.isArray(value);
}

/** 只吃标量的算子：遇到向量显式报错，不做隐式降维。 */
function scalars(args: readonly Value[], name: string, source: string): number[] {
  return args.map((arg) => {
    if (isVectorValue(arg)) {
      throw new SceneBakeError(
        "derive/value-invalid",
        `${name} 只接受标量，实际是 ${arg.length} 维向量（表达式: ${source}）`,
        { name, source },
      );
    }
    return arg;
  });
}

/** 点积/模长等需要向量形态的算子：标量视为一维向量。 */
function vectorOf(value: Value, name: string, source: string): readonly number[] {
  if (isVectorValue(value)) return value;
  throw new SceneBakeError(
    "derive/value-invalid",
    `${name} 需要向量参数（引用形如 @loc.x.origin），实际是标量（表达式: ${source}）`,
    { name, source },
  );
}

function applyScalar(a: number, b: number, op: "+" | "-" | "*" | "/", source: string): number {
  switch (op) {
    case "+":
      return a + b;
    case "-":
      return a - b;
    case "*":
      return a * b;
    case "/":
      if (b === 0) {
        throw new SceneBakeError("derive/value-invalid", `除零分量（表达式: ${source}）`, { op, source });
      }
      return a / b;
  }
}

/**
 * 二元运算：逐分量语义，标量自动广播。
 *
 * 两个标量仍走标量通路——既有配方的数值与误差形态必须逐位不变。
 */
function binary(left: Value, right: Value, op: "+" | "-" | "*" | "/", source: string): Value {
  if (!isVectorValue(left) && !isVectorValue(right)) return applyScalar(left, right, op, source);
  if (isVectorValue(left) && isVectorValue(right) && left.length !== right.length) {
    throw new SceneBakeError(
      "derive/value-invalid",
      `${op} 两侧维度不一致: ${left.length} vs ${right.length}（表达式: ${source}）`,
      { op, source },
    );
  }
  const dim = isVectorValue(left) ? left.length : (right as readonly number[]).length;
  const out: number[] = [];
  for (let index = 0; index < dim; index++) {
    out.push(
      applyScalar(
        isVectorValue(left) ? (left[index] as number) : left,
        isVectorValue(right) ? (right[index] as number) : right,
        op,
        source,
      ),
    );
  }
  return out;
}

/** 一元取负：逐分量取反，形状保持不变。 */
function negate(value: Value): Value {
  return isVectorValue(value) ? value.map((item) => -item) : -value;
}

/** 终值校验：向量逐分量必须是有限数（空向量视为非法）。 */
function finiteOrThrow(value: Value, source: string): void {
  if (typeof value === "number") {
    if (!Number.isFinite(value)) {
      throw new SceneBakeError("derive/value-invalid", `表达式结果不是有限数: ${source}`, { source, value });
    }
    return;
  }
  if (value.length === 0) {
    throw new SceneBakeError("derive/value-invalid", `表达式结果是空向量: ${source}`, { source, value });
  }
  for (const item of value) {
    if (!Number.isFinite(item)) {
      throw new SceneBakeError("derive/value-invalid", `表达式结果含非有限分量: ${source}`, { source, value });
    }
  }
}


interface ExpressionResult {
  readonly ok: boolean;
  readonly value: Value;
}

interface Cursor extends ExpressionResult {
  readonly next: number;
}

function isExpression(value: Json): value is string {
  return typeof value === "string" && value.includes("@");
}

/** 引用求值：`id` + 路径段（字符串是键，数字是数组下标）。终点原样返回（数字/数组/对象）。 */
function lookupRef(
  nodes: Lookup,
  locs: Lookup,
  bones: Lookup | undefined,
  vars: Lookup | undefined,
  id: string,
  path: readonly (string | number)[],
): Json {
  let cursor: Json;
  let rest: readonly (string | number)[];

  if (id === "var") {
    // `@var.len`：配方级常量。尺寸只写一次，所有派生位置引用它。
    const table = vars?.get("_table");
    if (!table) return undefined;
    cursor = table;
    rest = path;
  } else if (id === "bone") {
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
  if (typeof cursor === "number") return Number.isFinite(cursor) ? cursor : undefined;
  if (Array.isArray(cursor) || (cursor !== null && typeof cursor === "object")) return cursor;
  return undefined;
}

function parseRef(
  source: string,
  start: number,
  nodes: Lookup,
  locs: Lookup,
  bones: Lookup | undefined,
  vars: Lookup | undefined,
): Cursor {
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
  const raw = lookupRef(nodes, locs, bones, vars, id, path);
  // 算术上下文接受标量与「纯数字向量」；对象、混合数组按未解处理，由裸引用通路透传。
  const value = numericValue(raw);
  return { ok: value !== undefined, value: value ?? Number.NaN, next: cursor };
}

/** 引用终点能否当数值用：有限数，或全由有限数组成的非空数组。 */
function numericValue(raw: Json): Value | undefined {
  if (typeof raw === "number") return Number.isFinite(raw) ? raw : undefined;
  if (Array.isArray(raw)) {
    if (raw.length === 0) return undefined;
    for (const item of raw) {
      if (typeof item !== "number" || !Number.isFinite(item)) return undefined;
    }
    return raw as readonly number[];
  }
  return undefined;
}

/** 裸引用：整条表达式就是一个 `@id.path`，无运算符/函数调用，可整体透传向量/对象。 */
const BARE_REF = /^@[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+|\[\d+\])*$/;

function isBareRef(value: string): boolean {
  return BARE_REF.test(value.trim());
}

/** 裸引用整体取值：命中返回原始数组/对象/数字，未命中返回 undefined。 */
function lookupBareRef(
  source: string,
  nodes: Lookup,
  locs: Lookup,
  bones: Lookup | undefined,
  vars: Lookup | undefined,
): Json {
  const trimmed = source.trim();
  const body = trimmed.slice(1);
  const dot = body.search(/[.\[]/);
  const id = dot < 0 ? body : body.slice(0, dot);
  const rest = dot < 0 ? "" : body.slice(dot);
  const path: (string | number)[] = [];
  for (let i = 0; i < rest.length; ) {
    if (rest[i] === ".") {
      const word = /^[A-Za-z0-9_-]+/.exec(rest.slice(i + 1));
      if (!word) return undefined;
      path.push(/^\d+$/.test(word[0]) ? Number(word[0]) : word[0]);
      i += 1 + word[0].length;
      continue;
    }
    if (rest[i] === "[") {
      const close = rest.indexOf("]", i);
      const inner = close < 0 ? "" : rest.slice(i + 1, close);
      const index = Number(inner);
      if (close < 0 || inner.length === 0 || !Number.isInteger(index) || index < 0) return undefined;
      path.push(index);
      i = close + 1;
      continue;
    }
    return undefined;
  }
  return lookupRef(nodes, locs, bones, vars, id, path);
}

/** 递归下降求值：四则运算、括号、一元负号、函数算子与条件分支。 */
function evaluate(
  source: string,
  nodes: Lookup,
  locs: Lookup,
  bones: Lookup | undefined,
  vars: Lookup | undefined,
): ExpressionResult {
  let cursor = 0;
  let unresolved = false;

  function skip(): void {
    while (cursor < source.length && /\s/.test(source[cursor])) cursor++;
  }

  function expression(): Value {
    let value = term();
    for (;;) {
      skip();
      const op = source[cursor];
      if (op !== "+" && op !== "-") return value;
      cursor++;
      const right = term();
      value = binary(value, right, op, source);
    }
  }

  function term(): Value {
    let value = factor();
    for (;;) {
      skip();
      const op = source[cursor];
      if (op !== "*" && op !== "/") return value;
      cursor++;
      const right = factor();
      value = binary(value, right, op, source);
    }
  }

  /** 解析函数名；命中已知算子则吃括号内逗号分隔参数，否则回退为普通标识符报错。 */
  function factor(): Value {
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
        const args: Value[] = [];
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
        return fn(args, source);
      }
    }

    if (source[cursor] === "@") {
      const ref = parseRef(source, cursor, nodes, locs, bones, vars);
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
      return negate(factor());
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
  finiteOrThrow(value, source);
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

function resolveValue(
  value: Json,
  nodes: Lookup,
  locs: Lookup,
  bones: Lookup | undefined,
  vars: Lookup | undefined,
  pending: Counter,
): PassResult {
  if (isExpression(value)) {
    // 裸引用整体透传：`@node.vec` 不带运算符时把数组/对象原样传给下游向量参数；
    // 带下标或参与运算的引用仍走标量求值通路。
    if (isBareRef(value)) {
      const raw = lookupBareRef(value, nodes, locs, bones, vars);
      if (raw === undefined) {
        pending.count += 1;
        return { value, pending: true };
      }
      pending.resolved += 1;
      return { value: raw, pending: false };
    }
    const result = evaluate(value, nodes, locs, bones, vars);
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
      const child = resolveValue(item, nodes, locs, bones, vars, pending);
      if (child.pending) anyPending = true;
      return child.value;
    });
    return { value: resolved, pending: anyPending };
  }
  if (value !== null && typeof value === "object") {
    let anyPending = false;
    const resolved: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value as Record<string, unknown>)) {
      const child = resolveValue(item, nodes, locs, bones, vars, pending);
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
 * 求值一个只依赖 `@var` 常量的数字表达式（repeat 的 count 用）。
 * 不依赖节点/落点，避免在展开阶段引入第二套求值语义。
 */
export function evaluateVariableExpression(source: string, vars: Record<string, unknown>): number {
  const resolved = resolveVarChain(vars);
  const varsLookup: Lookup = new Map<string, Record<string, unknown>>([["_table", resolved]]);
  const result = evaluate(source, new Map(), new Map(), undefined, varsLookup);
  if (!result.ok) {
    throw new SceneBakeError("derive/unresolved", `repeat 计数表达式无法求值: ${source}`, { source });
  }
  if (typeof result.value !== "number") {
    throw new SceneBakeError("derive/value-invalid", `repeat 计数必须是标量: ${source}`, { source });
  }
  return result.value;
}
/** 先把 vars 内部的 @var.* 引用链求值到不动点（与 resolveDerive 同一套迭代），再返回纯量表。 */
function resolveVarChain(vars: Record<string, unknown> | undefined): Record<string, unknown> {
  if (!vars) return {};
  const table = { ...vars };
  let changed = true;
  let guard = 0;
  while (changed && guard < 32) {
    changed = false;
    guard += 1;
    for (const [key, value] of Object.entries(table)) {
      const lookup: Lookup = new Map<string, Record<string, unknown>>([["_table", table]]);
      const child = resolveValue(value, new Map(), new Map(), undefined, lookup, { count: 0, resolved: 0 });
      if (child.pending) continue;
      if (child.value !== table[key]) {
        table[key] = child.value;
        changed = true;
      }
    }
  }
  return table;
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
  /**
   * 配方级常量（`scene-recipe/v1` 的 `vars` 段）。`@var.len` 让尺寸只声明一次，
   * 几何尺寸与坐标都从它算出来，而不是把乘好的数字抄到每个 matrix 里。
   */
  readonly vars?: Record<string, unknown>;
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

  // `bone` / `var` 是保留命名空间。配方里若真有节点叫 bone，它的参数就会被骨点表顶掉，
  // 症状是「写了 @bone.kneeL.1 却解出别的数」，所以直接拒，不留猜的余地。
  for (const reserved of ["bone", "var"]) {
    if ((reserved === "bone" ? options.bones : options.vars) && nodeLookup.has(reserved)) {
      throw new SceneBakeError("derive/reserved-id", `节点 id \`${reserved}\` 是保留命名空间，请改名`, {
        id: reserved,
      });
    }
  }
  const bonesLookup: Lookup | undefined = options.bones
    ? new Map<string, Record<string, unknown>>([["_table", options.bones]])
    : undefined;
  const vars = options.vars ? { ...options.vars } : undefined;
  const varsLookup: Lookup | undefined = vars ? new Map<string, Record<string, unknown>>([["_table", vars]]) : undefined;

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
  // matrix 与 decl 内联落点同样是「坐标声明」，必须一起参与派生；否则 @var.len
  // 只能写进节点参数，照抄在 matrix 里的坐标仍然会随尺寸变化而失配。
  const workingMatrix = { ...((decl.matrix ?? {}) as unknown as Record<string, unknown>) };
  const workingDeclLocs = { ...(decl.locs as unknown as Record<string, unknown>) };
  const workingPlacements = decl.placements?.map((placement) => ({
    ...placement,
    transform: { ...placement.transform },
  }));
  // 曲线库（`decl.curves`）与 matrix/locs 同性质：控制点就是坐标声明，最常见的写法是
  // 引用骨点（`["@bone.hip.0", "@bone.hip.1", 0.02]`）。不在这里解，曲线层拿到的是字符串，
  // 报错会指向「分量必须有限」，根因却是「派生没扫到这张表」。
  const curvesSource = (decl as { curves?: unknown }).curves;
  let workingCurves: Record<string, unknown> | undefined =
    curvesSource && typeof curvesSource === "object" && !Array.isArray(curvesSource)
      ? { ...(curvesSource as Record<string, unknown>) }
      : undefined;
  const curveEntries = workingCurves ? Object.keys(workingCurves) : [];

  const varEntries = vars ? Object.keys(vars) : [];
  const matrixEntries = Object.keys(workingMatrix);
  const placementCount = workingPlacements?.length ?? 0;

  for (let pass = 0; pass <= nodes.length + locEntries.length + varEntries.length + matrixEntries.length + placementCount + curveEntries.length + 2; pass++) {
    const counter: Counter = { count: 0, resolved: 0 };

    if (vars) {
      for (const key of varEntries) {
        const child = resolveValue(vars[key], nodeLookup, locLookup, bonesLookup, varsLookup, counter);
        vars[key] = child.value;
      }
    }

    for (const key of matrixEntries) {
      workingMatrix[key] = resolveValue(
        workingMatrix[key],
        nodeLookup,
        locLookup,
        bonesLookup,
        varsLookup,
        counter,
      ).value;
    }

    for (const key of Object.keys(workingDeclLocs)) {
      workingDeclLocs[key] = resolveValue(
        workingDeclLocs[key],
        nodeLookup,
        locLookup,
        bonesLookup,
        varsLookup,
        counter,
      ).value;
    }

    if (workingCurves) {
      const resolvedCurves: Record<string, unknown> = {};
      for (const [key, value] of Object.entries(workingCurves)) {
        resolvedCurves[key] = resolveValue(value, nodeLookup, locLookup, bonesLookup, varsLookup, counter).value;
      }
      workingCurves = resolvedCurves;
    }

    if (workingPlacements) {
      for (const placement of workingPlacements) {        placement.transform = resolveValue(
          placement.transform,
          nodeLookup,
          locLookup,
          bonesLookup,
          varsLookup,
          counter,
        ).value as typeof placement.transform;
      }
    }

    for (let index = 0; index < workingNodes.length; index++) {
      const params = workingNodes[index].params;
      if (!params) continue;
      const id = typeof nodes[index].id === "string" ? (nodes[index].id as string) : `#${index}`;
      const resolved: Record<string, unknown> = {};
      for (const [key, value] of Object.entries(params)) {
        resolved[key] = resolveValue(value, nodeLookup, locLookup, bonesLookup, varsLookup, counter).value;
      }
      workingNodes[index].params = resolved;
      // 只有整节点收敛后才登记进引用表：半解状态（部分分量仍是表达式）若被下游
      // 当成数字引用，链式依赖会停在一个看似成功、实则错数的中间态。
      if (!hasExpression(resolved)) nodeLookup.set(id, resolved);
    }

    if (workingLocs) {
      const resolvedLocs: Record<string, unknown> = {};
      for (const [key, value] of Object.entries(workingLocs)) {
        const child = resolveValue(value, nodeLookup, locLookup, bonesLookup, varsLookup, counter);
        resolvedLocs[key] = child.value;
        if (!child.pending && value && typeof value === "object") {
          locLookup.set(key, child.value as Record<string, unknown>);
        }
      }
      workingLocs = resolvedLocs;
    }

    if (counter.count === 0) {
      return {
        decl: {
          ...decl,
          matrix: workingMatrix as unknown as SceneDecl["matrix"],
          locs: workingDeclLocs as unknown as SceneDecl["locs"],
          ...(workingPlacements ? { placements: workingPlacements } : {}),
          ...(workingCurves ? { curves: workingCurves } : {}),
          nodes: workingNodes,
        } as unknown as SceneDecl,
        locRules: workingLocs,
        expressionCount: counter.resolved,
      };
    }
  }

  const stuck: string[] = [];
  if (vars) {
    for (const [key, value] of Object.entries(vars)) {
      if (hasExpression(value)) stuck.push(`var.${key} = ${JSON.stringify(value).slice(0, 120)}`);
    }
  }
  for (const [key, value] of Object.entries(workingMatrix)) {
    if (hasExpression(value)) stuck.push(`matrix.${key} = ${JSON.stringify(value).slice(0, 120)}`);
  }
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
