/**
 * 取件策略（通用）：角色存在性、候选池、形状筛选、洗牌轮换游标。
 *
 * 本模块不记账、不挂点；轮换顺序由调用方注入的 rng 决定，
 * 同一 rng 序列必须得到同一轮换顺序。
 */

/** 随机数源：返回 [0, 1)。 */
export type RandomFn = () => number;

/** 角色 → 候选 id 列表的来源（包、件池均可满足）。 */
export interface RolePoolSource {
  readonly roles: Readonly<Record<string, readonly string[]>>;
}

/** 形状筛选端口：由调用方提供"是否符合形状"与"形状缓存键"。 */
export interface SelectionFilter<TShape> {
  readonly matches: (id: string, shape: TShape) => boolean;
  readonly key: (shape: TShape) => string;
}

/** 某角色组里符合形状的候选 id（空组返回空数组）。 */
export function rolePoolOf<TShape>(
  source: RolePoolSource,
  role: string,
  shape: TShape,
  filter: SelectionFilter<TShape>,
): readonly string[] {
  const all = (source.roles as Readonly<Record<string, readonly string[]>>)[role];
  if (!all || all.length === 0) return [];
  return all.filter((id) => filter.matches(id, shape));
}

/** 角色可用性：包里真的注册了该角色组才让装配层去抽。 */
export function roleExistsOf<TShape>(
  source: RolePoolSource,
  role: string,
  shape: TShape,
  filter: SelectionFilter<TShape>,
): boolean {
  return rolePoolOf(source, role, shape, filter).length > 0;
}

/** 洗牌：确定性（用调用方注入的 rng），保证同一种子同一次顺序。 */
function shuffle(list: readonly string[], rng: RandomFn): string[] {
  const out = [...list];
  for (let i = out.length - 1; i > 0; i -= 1) {
    const j = Math.min(i, Math.floor(rng() * (i + 1)));
    const a = out[i]!;
    out[i] = out[j]!;
    out[j] = a;
  }
  return out;
}

/**
 * 取件器：按 key 维护轮换游标与洗牌顺序。
 * 同一个 key 上连续调用一定拿到不同的件，直到整组轮完再从头。
 */
export class Selection<TShape = unknown> {
  private readonly cursors = new Map<string, number>();
  private readonly orders = new Map<string, readonly string[]>();
  private readonly used = new Set<string>();

  constructor(
    private readonly source: RolePoolSource,
    private readonly rng: RandomFn,
    private readonly filter: SelectionFilter<TShape>,
  ) {}

  /** 一个角色里符合形状的件（纯形状筛选，不记账）。 */
  eligible(role: string, shape: TShape): readonly string[] {
    return rolePoolOf(this.source, role, shape, this.filter);
  }

  cycleFrom(key: string, list: readonly string[]): string | undefined {
    if (list.length === 0) return undefined;
    let order = this.orders.get(key);
    if (!order) {
      order = shuffle(list, this.rng);
      this.orders.set(key, order);
    }
    const cursor = this.cursors.get(key) ?? 0;
    const picked = order[cursor % order.length]!;
    this.cursors.set(key, cursor + 1);
    this.used.add(picked);
    return picked;
  }

  cycle(role: string, shape: TShape): string | undefined {
    return this.cycleFrom(`${role}@${this.filter.key(shape)}`, this.eligible(role, shape));
  }

  /** 单件角色的取法：轮换同样用它，只是调用点只有一次。 */
  one(role: string, shape: TShape): string | undefined {
    return this.cycle(role, shape);
  }

  /** 本会话已上场的件种。 */
  usedModels(): ReadonlySet<string> {
    return this.used;
  }

  /** 某角色组内尚未上场的候选件；用于收尾补位，优先盘活闲置件。 */
  unusedPool(role: string, shape: TShape): readonly string[] {
    return this.eligible(role, shape).filter((id) => !this.used.has(id));
  }
}