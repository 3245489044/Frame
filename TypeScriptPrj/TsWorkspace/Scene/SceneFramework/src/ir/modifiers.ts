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

export interface ModifierDecl {
  /** 可选实例 id（诊断定位用；同一栈内唯一）。 */
  readonly id?: string;
  readonly op: string;
  readonly params?: Readonly<Record<string, unknown>>;
  /** `false` = 保留在栈里但不执行（Blender 的显示器开关）。 */
  readonly enabled?: boolean;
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
  readonly note?: string;
}

export class ModifierError extends Error {
  readonly code: "modifier/unknown-op" | "modifier/duplicate-op" | "modifier/order-conflict" | "modifier/conflict";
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
      this.schemaOf(decl.op);
      if (decl.id !== undefined) {
        if (seenIds.has(decl.id)) {
          throw new ModifierError("modifier/conflict", `修改器实例 id 重复: ${decl.id}`, decl.op);
        }
        seenIds.add(decl.id);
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