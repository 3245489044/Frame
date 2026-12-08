/**
 * 声明式组件装载器：Frame 只提供「怎么读、怎么算、怎么装」的通用能力，
 * 组件本体（轮胎、盖板、脚轮……）以 JSON 声明放在 Product/Mudules/components 下。
 *
 * 文件格式（component/v1）：
 *   {
 *     "schema": "component/v1", "id": "...", "version": 1, "note": "...",
 *     "params":  [ParamDecl...],
 *     "sockets": [{ "name": "...", "axis": "top|bottom|sideX±|sideZ±", "at": [u,v] }],
 *     "derive":  { "名": "@表达式" },        // 按声明顺序求值，可引用前面的派生量
 *     "parts":   [ 部件 | 重复组 | 分组 ]
 *   }
 *
 * 部件 = { "k":"c|w|p|t|l|e", "pos":[...], "mat":"...", 其余字段同 PartSpec }
 *       数值字段可以是 "@表达式"，表达式里可用参数名与 detail。
 * 重复组 = { "repeat": { "var":"i", "count":"@boltCount" }, "parts":[...], "minDetail"?:n }
 * 分组   = { "parts":[...], "minDetail"?:n }
 * 部件可写 "minDetail": 1|2 表示只在 ≥ 该明细档出现。
 *
 * 表达式支持：+ - * / %、比较、&& ||、三元 ?:、一元负号、
 *   函数 cos/sin/tan/sqrt/abs/min/max/round/floor/ceil/pow/clamp，常量 PI。
 */
import type { ParamDecl, ParamValues, PartSpec, Vec3 } from "./archetypeRuntime.js";
import { MATERIALS } from "./archetypeRuntime.js";
import { ComponentError, registerComponent, type ComponentSpec, type DetailLevel, type SocketDecl } from "./component.js";

const PART_KINDS = new Set(["c", "w", "p", "t", "l", "e"]);

// ─── 表达式 ──────────────────────────────────────────────────────

const FUNCS: Record<string, (...a: number[]) => number> = {
  cos: Math.cos,
  sin: Math.sin,
  tan: Math.tan,
  sqrt: Math.sqrt,
  abs: Math.abs,
  min: Math.min,
  max: Math.max,
  round: Math.round,
  floor: Math.floor,
  ceil: Math.ceil,
  pow: Math.pow,
  clamp: (v, lo, hi) => Math.min(hi, Math.max(lo, v)),
};

function tokenize(src: string): string[] {
  const out: string[] = [];
  let i = 0;
  while (i < src.length) {
    const ch = src[i];
    if (ch === " " || ch === "\t" || ch === "\n") {
      i += 1;
      continue;
    }
    if (/[0-9.]/.test(ch)) {
      let j = i;
      while (j < src.length && /[0-9.]/.test(src[j])) j += 1;
      out.push(src.slice(i, j));
      i = j;
      continue;
    }
    if (/[A-Za-z_]/.test(ch)) {
      let j = i;
      while (j < src.length && /[A-Za-z0-9_]/.test(src[j])) j += 1;
      out.push(src.slice(i, j));
      i = j;
      continue;
    }
    const two = src.slice(i, i + 2);
    if (["<=", ">=", "==", "!=", "&&", "||"].includes(two)) {
      out.push(two);
      i += 2;
      continue;
    }
    if ("+-*/%()<>,?:".includes(ch)) {
      out.push(ch);
      i += 1;
      continue;
    }
    throw new ComponentError("component/expr-syntax", `表达式非法字符 ${JSON.stringify(ch)}：${src}`, { src, at: i });
  }
  return out;
}

class ExprParser {
  private pos = 0;
  constructor(private readonly tokens: string[], private readonly src: string, private readonly scope: Record<string, unknown>) {}

  parse(): number {
    const v = this.ternary();
    if (this.pos !== this.tokens.length) this.fail(`多余记号 ${this.tokens[this.pos]}`);
    return v;
  }

  private fail(msg: string): never {
    throw new ComponentError("component/expr-syntax", `${msg}：${this.src}`, { src: this.src, at: this.pos });
  }

  private peek(): string | undefined {
    return this.tokens[this.pos];
  }

  private eat(tok: string): boolean {
    if (this.tokens[this.pos] === tok) {
      this.pos += 1;
      return true;
    }
    return false;
  }

  private ternary(): number {
    const cond = this.or();
    if (this.eat("?")) {
      const a = this.ternary();
      if (!this.eat(":")) this.fail("三元缺 :");
      const b = this.ternary();
      return cond !== 0 ? a : b;
    }
    return cond;
  }

  private or(): number {
    let v = this.and();
    while (this.eat("||")) {
      const r = this.and();
      v = v !== 0 || r !== 0 ? 1 : 0;
    }
    return v;
  }

  private and(): number {
    let v = this.eq();
    while (this.eat("&&")) {
      const r = this.eq();
      v = v !== 0 && r !== 0 ? 1 : 0;
    }
    return v;
  }

  private eq(): number {
    let v = this.rel();
    for (;;) {
      if (this.eat("==")) v = v === this.rel() ? 1 : 0;
      else if (this.eat("!=")) v = v === this.rel() ? 0 : 1;
      else return v;
    }
  }

  private rel(): number {
    let v = this.add();
    for (;;) {
      if (this.eat("<")) v = v < this.add() ? 1 : 0;
      else if (this.eat("<=")) v = v <= this.add() ? 1 : 0;
      else if (this.eat(">")) v = v > this.add() ? 1 : 0;
      else if (this.eat(">=")) v = v >= this.add() ? 1 : 0;
      else return v;
    }
  }

  private add(): number {
    let v = this.mul();
    for (;;) {
      if (this.eat("+")) v += this.mul();
      else if (this.eat("-")) v -= this.mul();
      else return v;
    }
  }

  private mul(): number {
    let v = this.unary();
    for (;;) {
      if (this.eat("*")) v *= this.unary();
      else if (this.eat("/")) v /= this.unary();
      else if (this.eat("%")) v %= this.unary();
      else return v;
    }
  }

  private unary(): number {
    if (this.eat("-")) return -this.unary();
    if (this.eat("+")) return this.unary();
    return this.primary();
  }

  private primary(): number {
    const tok = this.peek();
    if (tok === undefined) this.fail("表达式意外结束");
    if (tok === "(") {
      this.pos += 1;
      const v = this.ternary();
      if (!this.eat(")")) this.fail("缺 )");
      return v;
    }
    if (/^[0-9]/.test(tok) || /^[0-9]*\.$/.test(tok)) {
      this.pos += 1;
      const n = Number(tok);
      if (!Number.isFinite(n)) this.fail(`数字非法 ${tok}`);
      return n;
    }
    if (/^[A-Za-z_]/.test(tok)) {
      this.pos += 1;
      if (this.eat("(")) {
        const fn = FUNCS[tok];
        if (!fn) this.fail(`未注册函数 ${tok}`);
        const args: number[] = [];
        if (!this.eat(")")) {
          args.push(this.ternary());
          while (this.eat(",")) args.push(this.ternary());
          if (!this.eat(")")) this.fail("函数调用缺 )");
        }
        return fn(...args);
      }
      if (tok === "PI") return Math.PI;
      const raw = this.scope[tok];
      if (typeof raw === "boolean") return raw ? 1 : 0;
      if (typeof raw === "number" && Number.isFinite(raw)) return raw;
      this.fail(`未定义或非数字的标识符 ${tok}`);
    }
    return this.fail(`无法解析记号 ${tok}`);
  }
}

/** 求值一条表达式（不含前导 @）。 */
export function evalExpr(src: string, scope: Record<string, unknown> = {}): number {
  const v = new ExprParser(tokenize(src), src, scope).parse();
  if (!Number.isFinite(v)) throw new ComponentError("component/expr-value", `表达式结果非有限数：${src}`, { src, v });
  return v;
}

/** 递归把 "@..." 字符串解成数字；其它值原样返回。 */
export function resolveDeclValue(node: unknown, scope: Record<string, unknown>): unknown {
  if (typeof node === "string") return node.startsWith("@") ? evalExpr(node.slice(1), scope) : node;
  if (Array.isArray(node)) return node.map((v) => resolveDeclValue(v, scope));
  if (node && typeof node === "object") {
    const out: Record<string, unknown> = {};
    for (const [k, v] of Object.entries(node as Record<string, unknown>)) out[k] = resolveDeclValue(v, scope);
    return out;
  }
  return node;
}

// ─── 声明结构 ────────────────────────────────────────────────────

interface DeclRepeat {
  var?: string;
  count: number | string;
}
interface DeclGroup {
  minDetail?: number;
  /** 条件表达式（"@..."），求值为 0 时整组跳过。 */
  when?: number | string;
  repeat?: DeclRepeat;
  parts: unknown[];
}

export interface ComponentDecl {
  schema: string;
  id: string;
  version: number;
  note?: string;
  params: ParamDecl[];
  sockets: SocketDecl[];
  derive?: Record<string, unknown>;
  parts: unknown[];
}

export function isComponentDecl(v: unknown): v is ComponentDecl {
  return Boolean(v && typeof v === "object" && (v as ComponentDecl).schema === "component/v1" && typeof (v as ComponentDecl).id === "string");
}

function numberList(v: unknown, what: string, id: string): Vec3 {
  if (!Array.isArray(v) || v.length !== 3) {
    throw new ComponentError("component/decl-invalid", `${id} 的 ${what} 需为 3 元数组`, { id, what, v });
  }
  const out = v.map((n) => {
    if (typeof n !== "number" || !Number.isFinite(n)) {
      throw new ComponentError("component/decl-invalid", `${id} 的 ${what} 含非数字`, { id, what, v });
    }
    return n;
  });
  return out as unknown as Vec3;
}

function collectParts(entries: unknown[], scope: Record<string, unknown>, detail: DetailLevel, declId: string, out: PartSpec[], depth = 0): void {
  if (depth > 3) throw new ComponentError("component/decl-invalid", `${declId} 分组嵌套过深`, { id: declId });
  for (const entry of entries) {
    if (!entry || typeof entry !== "object") {
      throw new ComponentError("component/decl-invalid", `${declId} 的部件项不是对象`, { id: declId, entry });
    }
    const g = entry as DeclGroup & Record<string, unknown>;
    if (g.minDetail !== undefined && detail < g.minDetail) continue;
    if (g.when !== undefined) {
      const v = resolveDeclValue(g.when, scope);
      if (typeof v !== "number" || v === 0) continue;
    }
    if (g.parts) {
      if (g.repeat) {
        const count = resolveDeclValue(g.repeat.count, scope);
        if (typeof count !== "number" || !Number.isFinite(count) || count < 0) {
          throw new ComponentError("component/decl-invalid", `${declId} repeat.count 非数字`, { id: declId, count });
        }
        const varName = g.repeat.var ?? "i";
        const n = Math.round(count);
        for (let i = 0; i < n; i += 1) {
          collectParts(g.parts, { ...scope, [varName]: i, count: n }, detail, declId, out, depth + 1);
        }
      } else {
        collectParts(g.parts, scope, detail, declId, out, depth + 1);
      }
      continue;
    }
    const resolved = resolveDeclValue(g, scope) as PartSpec & Record<string, unknown>;
    // 配色：部件可写 "matFrom":"paint"，取同名参数里的材质键（参数应为枚举材质名）
    if (resolved.matFrom !== undefined) {
      const key = resolved.matFrom;
      if (typeof key !== "string") {
        throw new ComponentError("component/decl-invalid", `${declId} 的 matFrom 需为参数名`, { id: declId, matFrom: key });
      }
      const name = resolveDeclValue(scope[key], scope);
      if (typeof name !== "string" || !MATERIALS[name]) {
        throw new ComponentError("component/decl-invalid", `${declId} 的 matFrom 参数 ${key} 未给出合法材质名`, {
          id: declId,
          param: key,
          value: name,
        });
      }
      resolved.mat = name;
      delete resolved.matFrom;
    }
    const kind = resolved.k;
    if (typeof kind !== "string" || !PART_KINDS.has(kind)) {
      throw new ComponentError("component/decl-invalid", `${declId} 部件 k 非法`, { id: declId, k: kind });
    }
    if (typeof resolved.mat !== "string") {
      throw new ComponentError("component/decl-invalid", `${declId} 部件缺 mat`, { id: declId, part: resolved });
    }
    numberList(resolved.pos, "pos", declId);
    for (const key of ["size", "rot"] as const) {
      if (resolved[key] !== undefined) numberList(resolved[key], key, declId);
    }
    out.push(resolved);
  }
}

/** 声明 → ComponentSpec（不注册）。 */
export function compileComponentDecl(raw: unknown): ComponentSpec {
  if (!isComponentDecl(raw)) throw new ComponentError("component/decl-invalid", "不是 component/v1 声明", { raw });
  const decl = raw;
  if (!Array.isArray(decl.sockets) || decl.sockets.length === 0) {
    throw new ComponentError("component/decl-invalid", `${decl.id} 至少需要一个 socket`, { id: decl.id });
  }
  const sockets = decl.sockets.map((s) => {
    if (!s || typeof s.name !== "string" || typeof s.axis !== "string") {
      throw new ComponentError("component/decl-invalid", `${decl.id} socket 缺 name/axis`, { id: decl.id, s });
    }
    return { name: s.name, axis: s.axis, at: s.at ?? [0, 0] } as SocketDecl;
  });
  const params = Array.isArray(decl.params) ? decl.params : [];

  return {
    id: decl.id,
    version: decl.version ?? 1,
    params,
    sockets,
    build(values: ParamValues, detail: DetailLevel, sink): void {
      const scope: Record<string, unknown> = { ...values, detail };
      if (decl.derive) {
        for (const [name, value] of Object.entries(decl.derive)) scope[name] = resolveDeclValue(value, scope);
      }
      const parts: PartSpec[] = [];
      collectParts(decl.parts ?? [], scope, detail, decl.id, parts);
      for (const part of parts) sink.add(part);
    },
  };
}

/** 批量装载并注册；返回注册表里的 id 顺序。 */
export function loadComponentDecls(raws: unknown[]): string[] {
  const ids: string[] = [];
  for (const raw of raws) {
    const spec = compileComponentDecl(raw);
    registerComponent(spec);
    ids.push(spec.id);
  }
  return ids;
}
