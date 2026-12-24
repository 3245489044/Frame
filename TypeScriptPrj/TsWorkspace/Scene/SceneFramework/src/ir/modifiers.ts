/**
 * 修改器注册表（IR 内核 · 修饰层）。
 *
 * 对应 Blender 的 Modifier Stack：数据块（生成器产出的基面）与算子正交，
 * 每个 modifier 只声明自己的参数 schema、所属阶段（shape / topology / emit）与
 * 规范序位（`order`）；算子可以跨生成器复用，顺序不再散落在 builder / post / ops / mirror 四处。
 *
 * 关键约束：
 *  - `order` 是规范序，`normalize` 按它稳定排序；历史参数袋通过 canonical lowering
 *    展开成同一份栈（见 SceneBake 的 `bake/modifiers/lower.ts`），因此既有产物逐位不变；
 *  - `after` / `before` / `conflicts` 是显式顺序约束，违反即抛结构化错误，不靠注释；
 *  - `apply` 逐条执行，求值器只认栈，不认识任何 kind 特例。
 */

export type ModifierStage = "shape" | "topology" | "emit";

/**
 * 子对象选择谓词（纯数据；对应 3ds Max Mesh/Poly Select 与 Selection Sets）。
 *
 * 语义：一张逐顶点 mask（未命中 = 不可动），算子只对选中的元素生效。
 * 谓词是数据不是回调：`slot`（材质槽 id）、`attr`（命名 point 域属性区间）、`bbox`（世界/局部 AABB 轴区间）、
 * 以及 `all` / `any` / `not` 组合。缺省（不写 selection）= 全选，存量行为逐位不变。
 */
export type ModifierSelection =
  | { readonly by: "slot"; readonly id: string }
  | {
      readonly by: "attr";
      readonly name: string;
      readonly channel?: number;
      readonly min?: number;
      readonly max?: number;
    }
  | { readonly by: "bbox"; readonly axis: "x" | "y" | "z"; readonly min: number; readonly max: number }
  | { readonly all: readonly ModifierSelection[] }
  | { readonly any: readonly ModifierSelection[] }
  | { readonly not: ModifierSelection };

const SELECTION_BY_KEYS: Readonly<Record<string, readonly string[]>> = {
  slot: ["by", "id"],
  attr: ["by", "name", "channel", "min", "max"],
  bbox: ["by", "axis", "min", "max"],
};

function selectionInvalid(where: string, message: string): ModifierError {
  return new ModifierError("modifier/selection-invalid", `${where}: ${message}`, "selection");
}

/**
 * 校验并规范化选择谓词（纯数据、无副作用；非法结构抛 `modifier/selection-invalid`）。
 * 返回逐键拷贝的规范形态（去掉 `undefined` 可选键），保证进内容哈希的是稳定 JSON。
 */
export function parseModifierSelection(value: unknown, where = "selection"): ModifierSelection {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    throw selectionInvalid(where, "选择谓词必须是对象");
  }
  const v = value as Record<string, unknown>;
  const keys = Object.keys(v).filter((key) => v[key] !== undefined);
  if (keys.length === 0) throw selectionInvalid(where, "选择谓词不能为空对象");

  const combinators = ["all", "any", "not"].filter((key) => key in v);
  if (combinators.length > 0) {
    if (combinators.length > 1 || keys.length !== 1) {
      throw selectionInvalid(where, "组合谓词只能单独出现：{ all: [...] } / { any: [...] } / { not: {...} }");
    }
    const kind = combinators[0] as "all" | "any" | "not";
    const inner = v[kind];
    if (kind === "not") {
      return { not: parseModifierSelection(inner, `${where}.not`) };
    }
    if (!Array.isArray(inner) || inner.length === 0) {
      throw selectionInvalid(where, `${kind} 必须是非空谓词数组`);
    }
    const list = inner.map((item, index) => parseModifierSelection(item, `${where}.${kind}[${index}]`));
    return kind === "all" ? { all: list } : { any: list };
  }

  const by = v["by"];
  if (typeof by !== "string" || !(by in SELECTION_BY_KEYS)) {
    throw selectionInvalid(where, `by 只接受 slot / attr / bbox（或组合谓词 all / any / not），实际 ${String(by)}`);
  }
  const allowed = SELECTION_BY_KEYS[by] as readonly string[];
  for (const key of keys) {
    if (!allowed.includes(key)) throw selectionInvalid(where, `by="${by}" 不认识键 "${key}"（可用 ${allowed.join(" / ")}）`);
  }

  if (by === "slot") {
    const id = v["id"];
    if (typeof id !== "string" || id.length === 0) throw selectionInvalid(where, "slot.id 必须是非空字符串");
    return { by: "slot", id };
  }
  if (by === "bbox") {
    const axis = v["axis"];
    if (axis !== "x" && axis !== "y" && axis !== "z") {
      throw selectionInvalid(where, `bbox.axis 只接受 x / y / z，实际 ${String(axis)}`);
    }
    const min = v["min"];
    const max = v["max"];
    if (typeof min !== "number" || !Number.isFinite(min) || typeof max !== "number" || !Number.isFinite(max)) {
      throw selectionInvalid(where, "bbox.min / bbox.max 必须是有限数");
    }
    if (min > max) throw selectionInvalid(where, `bbox.min(${min}) 不能大于 bbox.max(${max})`);
    return { by: "bbox", axis, min, max };
  }

  // by === "attr"
  const name = v["name"];
  if (typeof name !== "string" || name.length === 0) throw selectionInvalid(where, "attr.name 必须是非空字符串");
  let channel: number | undefined;
  if (v["channel"] !== undefined) {
    if (typeof v["channel"] !== "number" || !Number.isInteger(v["channel"]) || v["channel"] < 0) {
      throw selectionInvalid(where, "attr.channel 必须是非负整数");
    }
    channel = v["channel"];
  }
  const min = v["min"];
  const max = v["max"];
  if (min !== undefined && (typeof min !== "number" || !Number.isFinite(min))) {
    throw selectionInvalid(where, "attr.min 必须是有限数");
  }
  if (max !== undefined && (typeof max !== "number" || !Number.isFinite(max))) {
    throw selectionInvalid(where, "attr.max 必须是有限数");
  }
  if (typeof min === "number" && typeof max === "number" && min > max) {
    throw selectionInvalid(where, `attr.min(${min}) 不能大于 attr.max(${max})`);
  }
  return {
    by: "attr",
    name,
    ...(channel !== undefined ? { channel } : {}),
    ...(typeof min === "number" ? { min } : {}),
    ...(typeof max === "number" ? { max } : {}),
  };
}

export interface ModifierDecl {
  /** 可选实例 id（诊断定位用；同一栈内唯一）。 */
  readonly id?: string;
  readonly op: string;
  readonly params?: Readonly<Record<string, unknown>>;
  /** `false` = 保留在栈里但不执行（Blender 的显示器开关）。 */
  readonly enabled?: boolean;
  /** 子对象选择谓词（缺省 = 全选）；仅 `supportsSelection: true` 的算子接受。 */
  readonly selection?: ModifierSelection;
}

/**
 * 历史参数袋适配器：声明本 modifier 在旧方言里由哪些参数键触发，以及如何把旧参数
 * 提取成 modifier 的 params。`extract` 返回 `undefined` 表示「本次未触发」。
 * 有了它，canonical lowering 由注册表统一遍历，不再在调用方手写 if 链。
 */
export interface ModifierLegacyAdapter {
  /** 旧参数袋里触发本 modifier 的键（诊断/文档用；extract 仍以实际判定为准）。 */
  readonly keys: readonly string[];
  extract(bag: Readonly<Record<string, unknown>>): Readonly<Record<string, unknown>> | undefined;
}

export interface ModifierSchema {
  readonly op: string;
  readonly stage: ModifierStage;
  /** 规范序位（小在前）；同一阶段的语义顺序由它锁定。 */
  readonly order: number;
  /** 必须排在哪些算子之后（若同一栈里出现了这些算子）。 */
  readonly after?: readonly string[];
  /** 必须排在哪些算子之前（若同一栈里出现了这些算子）。 */
  readonly before?: readonly string[];
  /** 与哪些算子互斥。 */
  readonly conflicts?: readonly string[];
  /** 旧方言参数袋 → 本 modifier 的 canonical lowering 适配器（缺省表示旧方言不触发本算子）。 */
  readonly legacy?: ModifierLegacyAdapter;
  /** 是否支持 `ModifierDecl.selection` 子对象选择谓词（缺省 false：声明了 selection 显式报错，不静默忽略）。 */
  readonly supportsSelection?: boolean;
  readonly note?: string;
}

export class ModifierError extends Error {
  readonly code:
    | "modifier/unknown-op"
    | "modifier/duplicate-op"
    | "modifier/order-conflict"
    | "modifier/conflict"
    | "modifier/selection-invalid"
    | "modifier/selection-unsupported";
  readonly op?: string;
  constructor(code: ModifierError["code"], message: string, op?: string) {
    super(message);
    this.name = "ModifierError";
    this.code = code;
    if (op !== undefined) this.op = op;
  }
}

export type ModifierApply<TValue, TContext = unknown> = (
  value: TValue,
  params: Readonly<Record<string, unknown>>,
  context: TContext,
) => TValue;

interface RegisteredModifier<TValue, TContext> {
  readonly schema: ModifierSchema;
  readonly apply: ModifierApply<TValue, TContext>;
}

export class ModifierRegistry<TValue, TContext = unknown> {
  private readonly entries = new Map<string, RegisteredModifier<TValue, TContext>>();

  define(schema: ModifierSchema, apply: ModifierApply<TValue, TContext>): this {
    if (this.entries.has(schema.op)) {
      throw new ModifierError("modifier/duplicate-op", `修改器 "${schema.op}" 重复注册`, schema.op);
    }
    this.entries.set(schema.op, { schema, apply });
    return this;
  }

  has(op: string): boolean {
    return this.entries.has(op);
  }

  schemaOf(op: string): ModifierSchema {
    const entry = this.entries.get(op);
    if (!entry) throw new ModifierError("modifier/unknown-op", `未知修改器 "${op}"`, op);
    return entry.schema;
  }

  list(stage?: ModifierStage): ModifierSchema[] {
    const all = [...this.entries.values()]
      .map((entry) => entry.schema)
      .filter((schema) => stage === undefined || schema.stage === stage);
    return all.sort((a, b) => a.order - b.order || (a.op < b.op ? -1 : a.op > b.op ? 1 : 0));
  }

  /** 校验并规范化栈：去掉 disabled、未知算子/顺序冲突/互斥直接报错、按规范序稳定排序。 */
  normalize(decls: readonly ModifierDecl[]): ModifierDecl[] {
    const active = decls.filter((decl) => decl.enabled !== false);
    const seenIds = new Set<string>();
    for (const decl of active) {
      const schema = this.schemaOf(decl.op);
      if (decl.id !== undefined) {
        if (seenIds.has(decl.id)) {
          throw new ModifierError("modifier/conflict", `修改器实例 id 重复: ${decl.id}`, decl.op);
        }
        seenIds.add(decl.id);
      }
      if (decl.selection !== undefined) {
        if (schema.supportsSelection !== true) {
          throw new ModifierError(
            "modifier/selection-unsupported",
            `修改器 "${decl.op}" 不支持 selection 选择谓词（未声明 supportsSelection）`,
            decl.op,
          );
        }
        parseModifierSelection(decl.selection, `${decl.id ?? decl.op}.selection`);
      }
    }
    const indexed = active.map((decl, index) => ({ decl, index, order: this.schemaOf(decl.op).order }));
    indexed.sort((a, b) => a.order - b.order || a.index - b.index);
    const ordered = indexed.map((item) => item.decl);

    const present = new Map<string, number[]>();
    ordered.forEach((decl, position) => {
      const list = present.get(decl.op) ?? [];
      list.push(position);
      present.set(decl.op, list);
    });

    ordered.forEach((decl, position) => {
      const schema = this.schemaOf(decl.op);
      for (const other of schema.after ?? []) {
        const positions = present.get(other) ?? [];
        if (positions.some((p) => p > position)) {
          throw new ModifierError(
            "modifier/order-conflict",
            `修改器顺序冲突: "${decl.op}" 必须排在 "${other}" 之后（规范序位 ${schema.order} vs ${this.schemaOf(other).order}）`,
            decl.op,
          );
        }
      }
      for (const other of schema.before ?? []) {
        const positions = present.get(other) ?? [];
        if (positions.some((p) => p < position)) {
          throw new ModifierError(
            "modifier/order-conflict",
            `修改器顺序冲突: "${decl.op}" 必须排在 "${other}" 之前（规范序位 ${schema.order} vs ${this.schemaOf(other).order}）`,
            decl.op,
          );
        }
      }
      for (const other of schema.conflicts ?? []) {
        if (present.has(other)) {
          throw new ModifierError("modifier/conflict", `修改器互斥: "${decl.op}" 不能与 "${other}" 同栈`, decl.op);
        }
      }
    });
    return ordered;
  }

  /** 按规范序逐条施加；空栈返回原值。 */
  apply(value: TValue, decls: readonly ModifierDecl[], context: TContext): TValue {
    let current = value;
    for (const decl of this.normalize(decls)) {
      const entry = this.entries.get(decl.op)!;
      current = entry.apply(current, decl.params ?? {}, context);
    }
    return current;
  }

  /**
   * 旧方言参数袋 → 修改器栈（canonical lowering）。
   * 遍历注册表里声明了 `legacy` 的算子，按规范序收集命中的声明并走同一套 `normalize`
   * （因此互斥/顺序约束对旧方言同样生效）；调用方不再手写按字段展开的 if 链。
   */
  lowerLegacy(bag: Readonly<Record<string, unknown>>): ModifierDecl[] {
    const decls: ModifierDecl[] = [];
    for (const schema of this.list()) {
      if (!schema.legacy) continue;
      const params = schema.legacy.extract(bag);
      if (params !== undefined) decls.push({ op: schema.op, params });
    }
    return this.normalize(decls);
  }
}