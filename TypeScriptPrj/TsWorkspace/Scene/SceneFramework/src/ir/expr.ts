/**
 * 统一表达式内核（IR 内核 · 求值层）。
 *
 * 一个算子表 + 一套值语义（标量 / 纯数字向量，标量广播），服务三种历史方言：
 *   1. `@node.param.0 * 0.5` 这类字符串表达式（SceneBake derive、decl-prop `@var`）
 *      —— 走 `parseStringExpression` + `evaluateStringExpression`；
 *   2. `({i})` / `{i}` / `$name` 这类占位引用 —— 同一词法器识别，交给调用方的 resolver；
 *   3. `{ "mul": ["$len", 0.5] }` 这类受限算子树（spec DSL）—— 走 `evaluateAst`。
 *
 * 引用怎么查（节点参数 / 骨点 / 落点 / 变量表）属于调用方的作用域策略，内核只做
 * 「记号 → resolver → 数值/向量」这一步；运算符、函数、广播、除零、维度校验只有一份实现。
 *
 * 错误码（`ExprError.code`）刻意只分四类，由调用方映射到各自的历史错误码：
 *   syntax（语法/未知函数）、arity（参数个数）、value（定义域/维度/除零/非有限）、unresolved。
 */

export type ExprNumber = number | readonly number[];
export type ExprValue = ExprNumber | boolean;

export class ExprError extends Error {
  readonly code: "syntax" | "arity" | "value" | "unresolved";
  readonly op?: string;
  constructor(code: "syntax" | "arity" | "value" | "unresolved", message: string, op?: string) {
    super(message);
    this.name = "ExprError";
    this.code = code;
    if (op !== undefined) this.op = op;
  }
}

export interface ExprResolver {
  /**
   * 解析一个引用记号（原样传入，如 `@head.size[0]`、`$len`、`({i})`）。
   * 返回 `undefined` 表示「暂未解」；算术上下文只接受有限数或全有限数的非空数组。
   */
  resolve(token: string): unknown;
}

export type ResolverLike = ExprResolver | ((token: string) => unknown) | Readonly<Record<string, unknown>>;

export interface StringEvalOptions {
  /** 诊断文案里的源串（缺省 = source 本身）。 */
  readonly source?: string;
}

export interface StringEvalResult {
  readonly ok: boolean;
  readonly value: ExprNumber;
}

// ─── 值语义 ──────────────────────────────────────────────────────────

export function isVectorValue(value: ExprNumber): value is readonly number[] {
  return Array.isArray(value);
}

/** 引用终点能否当数值用：有限数，或全由有限数组成的非空数组。 */
export function numericValue(raw: unknown): ExprNumber | undefined {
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

function need(args: readonly ExprNumber[], count: number, name: string): void {
  if (args.length !== count) {
    throw new ExprError("arity", `${name} 需要 ${count} 个参数，实际 ${args.length}`, name);
  }
}

/** 只吃标量的算子：遇到向量显式报错，不做隐式降维。 */
function scalars(args: readonly ExprNumber[], name: string, source: string): number[] {
  return args.map((arg) => {
    if (isVectorValue(arg)) {
      throw new ExprError("value", `${name} 只接受标量，实际是 ${arg.length} 维向量（表达式: ${source}）`, name);
    }
    return arg;
  });
}

function vectorOf(value: ExprNumber, name: string, source: string): readonly number[] {
  if (isVectorValue(value)) return value;
  throw new ExprError("value", `${name} 需要向量参数，实际是标量（表达式: ${source}）`, name);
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
      if (b === 0) throw new ExprError("value", `除零分量（表达式: ${source}）`, op);
      return a / b;
  }
}

/** 二元运算：逐分量语义，标量自动广播；两个标量仍走标量通路（数值逐位不变）。 */
export function binaryOp(left: ExprNumber, right: ExprNumber, op: "+" | "-" | "*" | "/", source: string): ExprNumber {
  if (!isVectorValue(left) && !isVectorValue(right)) return applyScalar(left, right, op, source);
  if (isVectorValue(left) && isVectorValue(right) && left.length !== right.length) {
    throw new ExprError("value", `${op} 两侧维度不一致: ${left.length} vs ${right.length}（表达式: ${source}）`, op);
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

export function negateValue(value: ExprNumber): ExprNumber {
  return isVectorValue(value) ? value.map((item) => -item) : -value;
}

/** 终值校验：向量逐分量必须是有限数（空向量视为非法）。 */
export function finiteOrThrow(value: ExprNumber, source: string): void {
  if (typeof value === "number") {
    if (!Number.isFinite(value)) {
      throw new ExprError("value", `表达式结果不是有限数: ${source}`);
    }
    return;
  }
  if (value.length === 0) throw new ExprError("value", `表达式结果是空向量: ${source}`);
  for (const item of value) {
    if (!Number.isFinite(item)) throw new ExprError("value", `表达式结果含非有限分量: ${source}`);
  }
}

// ─── 标量算子表（字符串与算子树共用同一份实现）───────────────────────

type ScalarFn = (args: readonly ExprNumber[], source: string) => ExprNumber;

function arityAtLeast(name: string, count: number, args: readonly ExprNumber[]): void {
  if (args.length < count) {
    throw new ExprError("arity", `${name} 至少需要 ${count} 个参数，实际 ${args.length}`, name);
  }
}

export const EXPR_FUNCTIONS: Readonly<Record<string, ScalarFn>> = {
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
  min: (a, source) => {
    arityAtLeast("min", 2, a);
    return Math.min(...scalars(a, "min", source));
  },
  max: (a, source) => {
    arityAtLeast("max", 2, a);
    return Math.max(...scalars(a, "max", source));
  },
  abs: (a, source) => {
    need(a, 1, "abs");
    return Math.abs(scalars(a, "abs", source)[0] as number);
  },
  /** 字符串语法里的 cond(条件, 真值, 假值)：条件 >0.5 取真值（与历史 derive 口径一致）。 */
  cond: (a, source) => {
    need(a, 3, "cond");
    const [condition, whenTrue, whenFalse] = scalars(a, "cond", source);
    return (condition as number) > 0.5 ? (whenTrue as number) : (whenFalse as number);
  },
  sqrt: (a, source) => {
    need(a, 1, "sqrt");
    const x = scalars(a, "sqrt", source)[0] as number;
    if (x < 0) throw new ExprError("value", `sqrt 定义域为非负，实际: ${x}`, "sqrt");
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
  step: (a, source) => {
    need(a, 2, "step");
    const [edge, x] = scalars(a, "step", source);
    return (x as number) < (edge as number) ? 0 : 1;
  },
  smoothstep: (a, source) => {
    need(a, 3, "smoothstep");
    const [e0, e1, x] = scalars(a, "smoothstep", source);
    if (e1 === e0) return (x as number) >= (e0 as number) ? 1 : 0;
    const t = Math.min(1, Math.max(0, ((x as number) - (e0 as number)) / ((e1 as number) - (e0 as number))));
    return t * t * (3 - 2 * t);
  },
  dot: (a, source) => {
    need(a, 2, "dot");
    const left = vectorOf(a[0]!, "dot", source);
    const right = vectorOf(a[1]!, "dot", source);
    if (left.length !== right.length) {
      throw new ExprError("value", `dot 两侧维度不一致: ${left.length} vs ${right.length}（表达式: ${source}）`, "dot");
    }
    let sum = 0;
    for (let i = 0; i < left.length; i++) sum += (left[i] as number) * (right[i] as number);
    return sum;
  },
  length: (a, source) => {
    need(a, 1, "length");
    const value = a[0]!;
    if (typeof value === "number") return Math.abs(value);
    return Math.hypot(...value);
  },
  hypot: (a, source) => {
    arityAtLeast("hypot", 2, a);
    return Math.hypot(...scalars(a, "hypot", source));
  },
  atan2: (a, source) => {
    need(a, 2, "atan2");
    const [y, x] = scalars(a, "atan2", source);
    return Math.atan2(y as number, x as number);
  },
  /** 长度自适应计数：沿目标长度按步距切档（spec 方言的历史口径，lo 缺省 1、hi 缺省 ∞）。 */
  fit: (a, source) => {
    if (a.length < 2 || a.length > 4) {
      throw new ExprError("arity", `fit 需要 2–4 个参数，实际 ${a.length}`, "fit");
    }
    const values = scalars(a, "fit", source);
    const target = values[0] as number;
    const step = values[1] as number;
    const lo = values[2];
    const hi = values[3];
    if (step <= 0) throw new ExprError("value", "fit 的步距必须为正", "fit");
    const n = Math.round(target / step);
    return Math.min(hi ?? Infinity, Math.max(lo ?? 1, n));
  },
};

export const EXPR_FUNCTION_NAMES: readonly string[] = Object.freeze(Object.keys(EXPR_FUNCTIONS));

// ─── 字符串表达式：词法 + 递归下降 + 求值 ─────────────────────────────

type Token =
  | { readonly type: "num"; readonly value: number }
  | { readonly type: "ref"; readonly text: string }
  | { readonly type: "fn"; readonly name: string }
  | { readonly type: "op"; readonly value: "+" | "-" | "*" | "/" }
  | { readonly type: "(" | ")" | "," };

const REF_PATTERNS: readonly RegExp[] = [
  /^@[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+|\[\d+\])*/, // @node.param.0 / @var.len / @bone.hip[0]
  /^\$[A-Za-z_][A-Za-z0-9_]*/, // $param（spec / decl-prop 扁平命名空间）
  /^\(\{[A-Za-z_][A-Za-z0-9_]*\}\)/, // ({i})（decl-prop repeat 占位）
  /^\{[A-Za-z_][A-Za-z0-9_]*\}/, // {i}
];

function tokenize(source: string): Token[] {
  const tokens: Token[] = [];
  let cursor = 0;
  while (cursor < source.length) {
    const rest = source.slice(cursor);
    const ch = source[cursor]!;
    if (/\s/.test(ch)) {
      cursor += 1;
      continue;
    }
    // 引用记号必须先于 `(` / `{` 判定：`({i})` 与 `{i}` 是占位引用，不是括号分组。
    if (ch === "@" || ch === "$" || ch === "(" || ch === "{") {
      let matchedRef = false;
      for (const pattern of REF_PATTERNS) {
        const match = pattern.exec(rest);
        if (match) {
          tokens.push({ type: "ref", text: match[0] });
          cursor += match[0].length;
          matchedRef = true;
          break;
        }
      }
      if (matchedRef) continue;
    }
    if ("+-*/".includes(ch)) {
      tokens.push({ type: "op", value: ch as "+" | "-" | "*" | "/" });
      cursor += 1;
      continue;
    }
    if (ch === "(" || ch === ")" || ch === ",") {
      tokens.push({ type: ch });
      cursor += 1;
      continue;
    }
    const num = /^\d*\.?\d+(?:[eE][+-]?\d+)?/.exec(rest);
    if (num) {
      tokens.push({ type: "num", value: Number(num[0]) });
      cursor += num[0].length;
      continue;
    }
    const word = /^[A-Za-z][A-Za-z0-9_]*/.exec(rest);
    if (word) {
      const after = source.slice(cursor + word[0].length);
      if (/^\s*\(/.test(after)) {
        tokens.push({ type: "fn", name: word[0] });
        cursor += word[0].length;
        continue;
      }
      throw new ExprError("syntax", `非法标识符: ${word[0]}`);
    }
    throw new ExprError("syntax", `非法字符 "${ch}"`);
  }
  return tokens;
}

function toResolver(resolver: ResolverLike): ExprResolver {
  if (typeof resolver === "function") return { resolve: resolver };
  if (typeof (resolver as ExprResolver).resolve === "function") return resolver as ExprResolver;
  const table = resolver as Readonly<Record<string, unknown>>;
  return { resolve: (token) => table[token] };
}

const parseCache = new Map<string, Token[]>();

function tokensOf(source: string): Token[] {
  const cached = parseCache.get(source);
  if (cached) return cached;
  const tokens = tokenize(source);
  if (parseCache.size > 256) parseCache.clear();
  parseCache.set(source, tokens);
  return tokens;
}

/**
 * 求值字符串表达式。
 * - `ok:false` 表示存在暂未解析的引用（调用方决定是「迭代下一轮」还是报 `unresolved`）；
 * - 语法 / 个数 / 定义域错误直接抛 `ExprError`。
 */
export function evaluateStringExpression(
  source: string,
  resolverLike: ResolverLike,
  options: StringEvalOptions = {},
): StringEvalResult {
  const text = options.source ?? source;
  const resolver = toResolver(resolverLike);
  const tokens = tokensOf(source);
  let pos = 0;
  let unresolved = false;

  const peek = (): Token | undefined => tokens[pos];

  function expression(): ExprNumber {
    let value = term();
    for (;;) {
      const token = peek();
      if (!token || token.type !== "op" || (token.value !== "+" && token.value !== "-")) return value;
      pos += 1;
      const right = term();
      value = binaryOp(value, right, token.value, text);
    }
  }

  function term(): ExprNumber {
    let value = factor();
    for (;;) {
      const token = peek();
      if (!token || token.type !== "op" || (token.value !== "*" && token.value !== "/")) return value;
      pos += 1;
      const right = factor();
      value = binaryOp(value, right, token.value, text);
    }
  }

  function factor(): ExprNumber {
    const token = peek();
    if (!token) throw new ExprError("syntax", `表达式意外结束: ${text}`);
    if (token.type === "op" && token.value === "-") {
      pos += 1;
      return negateValue(factor());
    }
    if (token.type === "op" && token.value === "+") {
      pos += 1;
      return factor();
    }
    return primary();
  }

  function primary(): ExprNumber {
    const token = tokens[pos];
    if (!token) throw new ExprError("syntax", `表达式意外结束: ${text}`);
    if (token.type === "num") {
      pos += 1;
      return token.value;
    }
    if (token.type === "ref") {
      pos += 1;
      let raw: unknown;
      try {
        raw = resolver.resolve(token.text);
      } catch (error) {
        if (error instanceof ExprError && error.code === "unresolved") {
          unresolved = true;
          return Number.NaN;
        }
        throw error;
      }
      if (raw === undefined) {
        unresolved = true;
        return Number.NaN;
      }
      const numeric = numericValue(raw);
      if (numeric === undefined) {
        unresolved = true;
        return Number.NaN;
      }
      return numeric;
    }
    if (token.type === "fn") {
      pos += 1;
      const name = token.name;
      const open = tokens[pos];
      if (!open || open.type !== "(") throw new ExprError("syntax", `未知标识符（缺少括号）: ${name}`);
      pos += 1;
      const args: ExprNumber[] = [];
      if (peek()?.type === ")") {
        pos += 1;
      } else {
        for (;;) {
          args.push(expression());
          const sep = tokens[pos];
          if (!sep) throw new ExprError("syntax", `函数 ${name} 的参数列表未闭合: ${text}`);
          if (sep.type === ",") {
            pos += 1;
            continue;
          }
          if (sep.type === ")") {
            pos += 1;
            break;
          }
          throw new ExprError("syntax", `函数 ${name} 的参数分隔符非法: ${text}`, name);
        }
      }
      const fn = EXPR_FUNCTIONS[name];
      if (!fn) throw new ExprError("syntax", `未知函数: ${name}（表达式: ${text}）`, name);
      return fn(args, text);
    }
    if (token.type === "(") {
      pos += 1;
      const value = expression();
      const close = tokens[pos];
      if (!close || close.type !== ")") throw new ExprError("syntax", `括号未闭合: ${text}`);
      pos += 1;
      return value;
    }
    throw new ExprError("syntax", `期望数字/引用/函数，实际读到 "${token.type}"（表达式: ${text}）`);
  }

  const value = expression();
  if (pos < tokens.length) {
    throw new ExprError("syntax", `表达式尾部有多余记号（表达式: ${text}）`);
  }
  if (unresolved) return { ok: false, value: Number.NaN };
  finiteOrThrow(value, text);
  return { ok: true, value };
}

/** 严格求值：未解引用直接抛 `unresolved`（repeat 计数表达式用）。 */
export function evaluateNumericExpression(
  source: string,
  resolverLike: ResolverLike,
  options: StringEvalOptions = {},
): ExprNumber {
  const result = evaluateStringExpression(source, resolverLike, options);
  if (!result.ok) throw new ExprError("unresolved", `表达式无法求值（缺少引用）: ${options.source ?? source}`);
  return result.value;
}

/** 取表达式中出现的全部引用记号（依赖排序 / 反向索引用）。 */
export function referencedTokens(source: string): string[] {
  const out: string[] = [];
  for (const token of tokensOf(source)) {
    if (token.type === "ref") out.push(token.text);
  }
  return out;
}

// ─── 算子树方言（spec DSL：{ "mul": ["$len", 0.5] }）────────────────────

/**
 * 求值一个受限算子树（JSON 可往返）。
 * 数字原样；`"$name"` → resolver；单个键的对象 → 一个算子节点（add/sub/…/cond/fit）。
 * `cond` 是惰性的（只求值命中的分支）；`fit` 的 lo 缺省 1、hi 缺省 Infinity。
 */
export function evaluateAst(node: unknown, resolverLike: ResolverLike, source = "ast"): number {
  const resolver = toResolver(resolverLike);
  const value = evalAstScalar(node, resolver, source);
  if (!Number.isFinite(value)) throw new ExprError("value", `${source}: 结果非有限数`, source);
  return value;
}

function evalAstScalar(node: unknown, resolver: ExprResolver, source: string): number {
  if (typeof node === "number") {
    if (!Number.isFinite(node)) throw new ExprError("value", `${source}: 字面量必须为有限数`);
    return node;
  }
  if (typeof node === "boolean") throw new ExprError("value", `${source}: 布尔值不能参与数值运算`);
  if (typeof node === "string") {
    if (!node.startsWith("$")) throw new ExprError("value", `${source}: 字面字符串 "${node}" 不能当数字用`);
    const raw = resolver.resolve(node);
    const numeric = numericValue(raw);
    if (typeof numeric !== "number") throw new ExprError("unresolved", `${source}: 未定义或非数值的参数 ${node}`);
    return numeric;
  }
  if (node === null || Array.isArray(node) || typeof node !== "object") {
    throw new ExprError("syntax", `${source}: 非法表达式 ${JSON.stringify(node)}`);
  }
  const keys = Object.keys(node as Record<string, unknown>);
  if (keys.length !== 1) throw new ExprError("syntax", `${source}: 算子节点必须只有一个键，收到 ${keys.join(",")}`);
  const op = keys[0] as string;
  const raw = (node as Record<string, unknown>)[op];
  const args = Array.isArray(raw) ? raw : [raw];
  const ev = (): number[] => args.map((arg) => evalAstScalar(arg, resolver, source));

  switch (op) {
    case "add":
      return ev().reduce((sum, item) => sum + item, 0);
    case "sub": {
      const [a, b] = ev();
      return (a as number) - (b ?? 0);
    }
    case "mul":
      return ev().reduce((product, item) => product * item, 1);
    case "div": {
      const [a, b] = ev();
      if (b === 0) throw new ExprError("value", `${source}: 除以 0`, "div");
      return (a as number) / (b as number);
    }
    case "neg":
      return -(ev()[0] as number);
    case "cond": {
      const [condition, whenTrue, whenFalse] = args;
      return evalAstTruthy(condition, resolver, source)
        ? evalAstScalar(whenTrue, resolver, source)
        : evalAstScalar(whenFalse, resolver, source);
    }
    // spec 方言的 min/max 允许单参数（Math.min 口径），与 Mudules 侧内核保持一致。
    case "min":
      return Math.min(...ev());
    case "max":
      return Math.max(...ev());
    case "fit": {
      const [target, step, lo, hi] = ev() as [number, number, number | undefined, number | undefined];
      if (step <= 0) throw new ExprError("value", `${source}: fit 的步距必须为正`, "fit");
      const n = Math.round(target / step);
      return Math.min(hi ?? Infinity, Math.max(lo ?? 1, n));
    }
    default: {
      const fn = EXPR_FUNCTIONS[op];
      if (!fn) throw new ExprError("syntax", `${source}: 未知算子 "${op}"`, op);
      const result = fn(ev(), source);
      if (typeof result !== "number") throw new ExprError("value", `${source}: 算子 "${op}" 只返回标量`, op);
      return result;
    }
  }
}

/** 判据求值：布尔直接返回；`$name` 可为布尔参数；其余按数字非 0 为真。 */
export function evalAstTruthy(node: unknown, resolverLike: ResolverLike, source = "ast"): boolean {
  return evalAstTruthyImpl(node, toResolver(resolverLike), source);
}

function evalAstTruthyImpl(node: unknown, resolver: ExprResolver, source: string): boolean {
  if (typeof node === "boolean") return node;
  if (typeof node === "string" && node.startsWith("$")) {
    const raw = resolver.resolve(node);
    if (typeof raw === "boolean") return raw;
    return evalAstScalar(node, resolver, source) !== 0;
  }
  return evalAstScalar(node, resolver, source) !== 0;
}

/** 三分量向量求值（缺省补零）。 */
export function evaluateAstVec(node: unknown, resolverLike: ResolverLike, fallback: readonly [number, number, number] = [0, 0, 0], source = "ast"): [number, number, number] {
  if (node === undefined) return [fallback[0], fallback[1], fallback[2]];
  if (!Array.isArray(node) || node.length !== 3) {
    throw new ExprError("value", `${source}: 需要三分量向量，收到 ${JSON.stringify(node)}`);
  }
  const resolver = toResolver(resolverLike);
  return [
    evalAstScalar(node[0], resolver, source),
    evalAstScalar(node[1], resolver, source),
    evalAstScalar(node[2], resolver, source),
  ];
}