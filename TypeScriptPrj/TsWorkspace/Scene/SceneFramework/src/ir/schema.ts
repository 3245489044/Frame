/**
 * 统一属性契约（IR 内核 · RNA 层）。
 *
 * 一份 `PropField` / `PropSchema` 是参数的唯一语义声明；读端校验、计划期审计、
 * 行码镜像对拍、文档投影都从这份声明派生，不再在多个包里各写一份解析与匹配。
 *
 * 与 Blender RNA 的对应：属性声明本身是类型系统（type / 范围 / 缺省 / 角色），
 * 而不是一段只供人阅读的注释。`parseFieldType` 负责把历史遗留的类型描述串
 * （如 `"number | [rx,ry][]"`）一次性投影成结构化的 `FieldType`——遗留串只作为
 * codec 层的输入形态，不再进入任何语义分支。
 */

export type FieldType =
  | { readonly kind: "number" }
  | { readonly kind: "string" }
  | { readonly kind: "boolean" }
  | { readonly kind: "object" }
  | { readonly kind: "literal"; readonly value: string }
  | { readonly kind: "tuple"; readonly length?: number }
  | { readonly kind: "array"; readonly item: FieldType | null }
  | { readonly kind: "union"; readonly options: readonly FieldType[] };

/** 参数在管线里的角色：基面 / 修饰 / 槽位 / 元信息。决定 lowering 去向与审计口径。 */
export type FieldRole = "base" | "modifier" | "slot" | "meta";

export interface PropField {
  /** 规范名（诊断里显示的就是它）。 */
  readonly name: string;
  /** 结构化类型。 */
  readonly type: FieldType;
  /** 旧口径的类型文案（诊断兼容用，例如 `"number | number[]"`）。 */
  readonly typeText?: string;
  /** 别名（schema 里偶尔把两个参数写在一行，如 `capStart/capEnd`）。 */
  readonly aliases?: readonly string[];
  /** 唯一缺省源（有则读取器必须从它取缺省，不再自行写一份）。 */
  readonly default?: unknown;
  /** 嵌套对象元素的字段声明（`object` / `object[]` 递归审计用；缺省不做深层审计）。 */
  readonly fields?: readonly PropField[];
  readonly min?: number;
  readonly max?: number;
  readonly unit?: "m" | "rad" | "deg" | "ratio";
  readonly role?: FieldRole;
  readonly note?: string;
}

export interface PropSchema {
  readonly kind: string;
  readonly fields: readonly PropField[];
}

export interface SchemaAuditIssue {
  readonly code: "unknown-param" | "type-mismatch";
  readonly key: string;
  readonly message: string;
  readonly expected?: string;
  readonly actual?: string;
}

export interface SchemaAuditOptions {
  /** 不属于任何单个 kind、但写在 params 里合法的声明层键（如 mirror / ops / modifiers）。 */
  readonly layerKeys?: ReadonlySet<string>;
  /** 允许点列参数使用「曲线/段/公式」描述对象（见 SPEC_KEYS）。 */
  readonly specObject?: (value: unknown) => boolean;
}

// ─── 类型解析（遗留类型串 → FieldType）─────────────────────────────

function parseAlternative(part: string): FieldType | null {
  const literal = /^"([^"]*)"$/.exec(part);
  if (literal) return { kind: "literal", value: literal[1] as string };
  if (/^[A-Za-z]{2,}$/.test(part)) {
    if (part === "number") return { kind: "number" };
    if (part === "string") return { kind: "string" };
    if (part === "boolean") return { kind: "boolean" };
    if (part === "object") return { kind: "object" };
    return null;
  }
  if (part.endsWith("[]")) {
    const base = part.slice(0, -2).trim();
    if (base === "number") return { kind: "array", item: { kind: "number" } };
    if (base === "object") return { kind: "array", item: { kind: "object" } };
    // 嵌套数组先递归（`[x,y][][]` = tuple[][]，不能落进下面的单层元组分支：
    // `"[x,y][]".slice(1,-1)` = `x,y][` 里含逗号，会被误判成 array<tuple> 把二维环列表判错）。
    if (base.endsWith("[]")) {
      const nestedDeep = parseAlternative(base);
      if (nestedDeep !== null) return { kind: "array", item: nestedDeep };
    }
    if (base.startsWith("[") && base.endsWith("]")) {
      const inner = base.slice(1, -1).trim();
      // `[x,y][]` 是「数字元组数组」；嵌套如 `[x,y][][]` 走上面的递归。
      const tupleItem: FieldType = inner.length === 0 || inner.includes(",")
        ? { kind: "tuple" }
        : (parseAlternative(inner) ?? { kind: "number" });
      return { kind: "array", item: tupleItem };
    }
    const nested = parseAlternative(base);
    if (nested !== null) return { kind: "array", item: nested };
    return { kind: "array", item: null };
  }
  if (part.startsWith("[") && part.endsWith("]")) {
    const inner = part.slice(1, -1).trim();
    if (inner.length === 0) return { kind: "tuple" };
    // 元组写法（`[x,y,z]` / `[rx,ry]`）只约定「全数字数组」，元素数交给读取器。
    return { kind: "tuple" };
  }
  if (part.startsWith("{") && part.endsWith("}")) return { kind: "object" };
  return null;
}

/**
 * 把历史类型描述串解析成 `FieldType` 联合；任何一支看不懂则整体返回 `null`
 * （= 该参数不做类型审计，保持旧口径的容错性）。
 */
export function parseFieldType(text: string): FieldType | null {
  const parts = text.split("|").map((item) => item.trim()).filter((item) => item.length > 0);
  if (parts.length === 0) return null;
  const options: FieldType[] = [];
  for (const part of parts) {
    const parsed = parseAlternative(part);
    if (parsed === null) return null;
    options.push(parsed);
  }
  return options.length === 1 ? options[0]! : { kind: "union", options };
}

/** 值是否符合结构化类型。 */
export function matchesFieldType(value: unknown, type: FieldType): boolean {
  switch (type.kind) {
    case "number":
      return typeof value === "number" && Number.isFinite(value);
    case "string":
      return typeof value === "string";
    case "boolean":
      return typeof value === "boolean";
    case "object":
      return typeof value === "object" && value !== null && !Array.isArray(value);
    case "literal":
      return value === type.value;
    case "tuple":
      // 定点元组 `[x,y,z]`：只要求「是个全数字数组」，长度交给读取器（各 kind 下限不同）。
      return Array.isArray(value) && value.every((item) => typeof item === "number" && Number.isFinite(item));
    case "array": {
      if (!Array.isArray(value)) return false;
      if (type.item === null) return true;
      return value.every((item) => matchesFieldType(item, type.item as FieldType));
    }
    case "union":
      return type.options.some((option) => matchesFieldType(value, option));
  }
}

/** 同一类型里是否包含允许「曲线/段/公式」对象替代的数组/元组形态。 */
export function acceptsSpecObject(type: FieldType): boolean {
  switch (type.kind) {
    case "array":
    case "tuple":
      return true;
    case "union":
      return type.options.some((option) => acceptsSpecObject(option));
    default:
      return false;
  }
}

/** 值的人类可读描述（诊断用；与历史输出保持同一措辞）。 */
export function describeFieldValue(value: unknown): string {
  if (value === null) return "null";
  if (Array.isArray(value)) return `数组(${value.length})`;
  if (typeof value === "string") return `字符串 "${value}"`;
  if (typeof value === "number") return `数字 ${value}`;
  if (typeof value === "boolean") return `布尔 ${String(value)}`;
  if (typeof value === "object") return "对象";
  return typeof value;
}

// ─── 注册表（每个 kind 一份 schema，唯一真源）─────────────────────────

export class PropSchemaRegistry {
  private readonly schemas = new Map<string, PropSchema>();
  private readonly fields = new Map<string, Map<string, PropField>>();

  register(schema: PropSchema): void {
    if (this.schemas.has(schema.kind)) {
      throw new Error(`PropSchemaRegistry: 重复注册 kind "${schema.kind}"`);
    }
    const table = new Map<string, PropField>();
    for (const field of schema.fields) {
      for (const name of [field.name, ...(field.aliases ?? [])]) {
        if (table.has(name)) {
          throw new Error(`PropSchemaRegistry: kind "${schema.kind}" 参数 "${name}" 重复声明`);
        }
        table.set(name, field);
      }
    }
    this.schemas.set(schema.kind, schema);
    this.fields.set(schema.kind, table);
  }

  has(kind: string): boolean {
    return this.schemas.has(kind);
  }

  get(kind: string): PropSchema | undefined {
    return this.schemas.get(kind);
  }

  require(kind: string): PropSchema {
    const schema = this.schemas.get(kind);
    if (!schema) throw new Error(`PropSchemaRegistry: 未注册 kind "${kind}"`);
    return schema;
  }

  kinds(): string[] {
    return [...this.schemas.keys()];
  }

  field(kind: string, name: string): PropField | undefined {
    return this.fields.get(kind)?.get(name);
  }

  /** 该 kind 接受的全部参数名（规范名 + 别名），排序后返回。 */
  paramNames(kind: string): string[] {
    return [...(this.fields.get(kind)?.keys() ?? [])].sort();
  }

  /**
   * 计划期审计：未知参数名 + 顶层值类型。嵌套数组的对象元素（如 `parts[]`）
   * 若该参数声明为 object 数组，可由调用方另行递归审计。
   */
  audit(kind: string, params: Readonly<Record<string, unknown>>, options: SchemaAuditOptions = {}): SchemaAuditIssue[] {
    const table = this.fields.get(kind);
    if (!table) return [];
    const issues: SchemaAuditIssue[] = [];
    const layerKeys = options.layerKeys ?? new Set<string>();

    const unknown = Object.keys(params)
      .filter((key) => !table.has(key) && !layerKeys.has(key))
      .sort();
    for (const key of unknown) {
      const near = closestFieldName(key, table.keys());
      issues.push({
        code: "unknown-param",
        key,
        message: near === null ? key : `${key}（是不是 "${near}"？）`,
      });
    }

    for (const [key, value] of Object.entries(params)) {
      const field = table.get(key);
      if (!field || value === null || value === undefined) continue;
      this.auditValue(key, value, field.type, field.typeText, field.fields, options, issues);
    }
    return issues;
  }

  /**
   * 递归审计一个值（顶层参数与 `parts[i]` / `parts[i].field` 共用同一套类型判据）：
   * - 声明为 `object[]` 且带 `fields` 时：逐元素检查是否对象，并审计其声明的嵌套字段；
   * - 否则按 `matchesFieldType` 判类型，`specObject` 允许公式/曲线对象替代数组/元组。
   */
  private auditValue(
    keyPath: string,
    value: unknown,
    type: FieldType,
    typeText: string | undefined,
    nested: readonly PropField[] | undefined,
    options: SchemaAuditOptions,
    issues: SchemaAuditIssue[],
  ): void {
    if (type.kind === "array" && type.item?.kind === "object" && Array.isArray(value)) {
      value.forEach((item, index) => {
        const itemPath = `${keyPath}[${index}]`;
        if (item === null || typeof item !== "object" || Array.isArray(item)) {
          issues.push(this.mismatch(itemPath, "object", item, "object"));
          return;
        }
        if (!nested) return;
        const row = item as Record<string, unknown>;
        const declared = new Map<string, PropField>();
        for (const field of nested) {
          for (const name of [field.name, ...(field.aliases ?? [])]) declared.set(name, field);
        }
        for (const [name, nestedValue] of Object.entries(row)) {
          if (nestedValue === null || nestedValue === undefined) continue;
          const field = declared.get(name);
          if (!field) {
            const near = closestFieldName(name, declared.keys());
            issues.push({
              code: "unknown-param",
              key: `${itemPath}.${name}`,
              message: near === null ? `${itemPath}.${name}` : `${itemPath}.${name}（是不是 "${near}"？）`,
            });
            continue;
          }
          this.auditValue(`${itemPath}.${name}`, nestedValue, field.type, field.typeText, field.fields, options, issues);
        }
      });
      return;
    }
    if (matchesFieldType(value, type)) return;
    if (options.specObject && options.specObject(value) && acceptsSpecObject(type)) return;
    issues.push(this.mismatch(keyPath, typeText ?? formatFieldType(type), value));
  }

  private mismatch(key: string, expected: string, value: unknown, expectedForMessage = expected): SchemaAuditIssue {
    return {
      code: "type-mismatch",
      key,
      expected,
      actual: describeFieldValue(value),
      message: `参数 ${key} 应为 ${expectedForMessage}，实际 ${describeFieldValue(value)}`,
    };
  }
}

export function formatFieldType(type: FieldType): string {
  switch (type.kind) {
    case "number":
    case "string":
    case "boolean":
    case "object":
      return type.kind;
    case "literal":
      return `"${type.value}"`;
    case "tuple":
      return type.length === undefined ? "[]" : `[${type.length}]`;
    case "array":
      return type.item === null ? "any[]" : `${formatFieldType(type.item)}[]`;
    case "union":
      return type.options.map((option) => formatFieldType(option)).join(" | ");
  }
}

function closestFieldName(name: string, candidates: Iterable<string>): string | null {
  let best: string | null = null;
  let bestDistance = 3;
  for (const candidate of candidates) {
    const distance = editDistance(name, candidate);
    if (distance < bestDistance) {
      best = candidate;
      bestDistance = distance;
    }
  }
  return best;
}

function editDistance(a: string, b: string): number {
  const rows = a.length + 1;
  const cols = b.length + 1;
  const table: number[][] = Array.from({ length: rows }, () => new Array<number>(cols).fill(0));
  for (let i = 0; i < rows; i++) table[i]![0] = i;
  for (let j = 0; j < cols; j++) table[0]![j] = j;
  for (let i = 1; i < rows; i++) {
    for (let j = 1; j < cols; j++) {
      const cost = a[i - 1] === b[j - 1] ? 0 : 1;
      table[i]![j] = Math.min(
        table[i - 1]![j]! + 1,
        table[i]![j - 1]! + 1,
        table[i - 1]![j - 1]! + cost,
      );
    }
  }
  return table[a.length]![b.length]!;
}

/** 从历史 `{ kind, params: {name, type, note}[] }` 形态构造一份结构化 schema。 */
export function legacySchemaToPropSchema(legacy: {
  readonly kind: string;
  readonly params: readonly { readonly name: string; readonly type: string; readonly note?: string }[];
}): PropSchema {
  const fields: PropField[] = [];
  for (const item of legacy.params) {
    const names = item.name.split("/").map((piece) => piece.trim()).filter((piece) => piece.length > 0);
    const primary = names[0] ?? item.name;
    for (const name of names) {
      const type = parseFieldType(item.type);
      fields.push({
        name,
        type: type ?? { kind: "array", item: null },
        typeText: item.type,
        ...(item.note === undefined ? {} : { note: item.note }),
      });
    }
  }
  return { kind: legacy.kind, fields };
}