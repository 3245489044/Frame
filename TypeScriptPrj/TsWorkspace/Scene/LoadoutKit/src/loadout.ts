/**
 * LoadoutKit — 引擎无关的装机规则内核（配件槽位 / 兼容 / 前置 / 互斥 / 预算）。
 *
 * 全部纯函数式：目录（`ModCatalog`）、槽位规格（`BuildSpec`）、武器外观分类（`lookOf`）
 * 都由调用方注入，框架不认识任何具体武器、枪型或配件。
 *
 * 数值派生不在这里：乘算/加算落到哪种武器字段是宿主的事（各作品字段口径不同），
 * 框架只负责"方案里装了什么、是否合法、拆一个要连带拆哪些"。
 */

/** 装机方案：槽位 → 配件 id；缺省表示空槽。槽位是字符串，具体词表由宿主定义。 */
export type WeaponBuild = Record<string, string | undefined>;

/** 配件的最小规则字段；其余（名称、图标、数值）由宿主自己的定义携带。 */
export interface LoadoutModDef {
  readonly id: string;
  readonly slot: string;
  /** 适配的武器外观分类（如步枪/手枪/霰弹），按 `lookOf(weapon)` 比对。 */
  readonly fit: readonly string[];
  /** 类别兼容（如 ar/smg/dmr…）；与 `fit` 是 OR 关系，命中其一即可。缺省只看 `fit`。 */
  readonly fitCategories?: readonly string[];
  /** 改装预算点数。 */
  readonly points: number;
  /** 需要已装的配件 id（如战术件要导轨护木）。 */
  readonly requires?: readonly string[];
  /** 互斥配件 id（双向生效）。 */
  readonly excludes?: readonly string[];
}

export type ModCatalog = Readonly<Record<string, LoadoutModDef>>;

export interface BuildSpec {
  readonly slots: readonly string[];
  readonly budget: number;
  /** 空槽时的默认件（例如原厂瞄具），让 optic 永远有值。 */
  readonly defaults: WeaponBuild;
}

export type BuildReason =
  | 'unknown-attachment'
  | 'incompatible'
  | 'wrong-slot'
  | 'missing-prerequisite'
  | 'conflict'
  | 'over-budget';

export interface BuildResult {
  readonly ok: boolean;
  readonly build: WeaponBuild;
  readonly reason?: BuildReason;
}

export interface LoadoutRulesOptions {
  readonly catalog: ModCatalog;
  specOf: (weapon: string) => BuildSpec;
  /** 武器 → 外观分类；只用于 `fit` 比对。 */
  lookOf: (weapon: string) => string;
  /** 武器 → 类别（ar/smg/dmr…）；用于 `fitCategories` 比对。缺省回落 `lookOf`。 */
  categoryOf?: (weapon: string) => string;
}

export class LoadoutRules {
  constructor(private readonly options: LoadoutRulesOptions) {}

  /** 把默认件合并进方案，让默认槽位永远有值。 */
  resolve(weapon: string, build: WeaponBuild): WeaponBuild {
    return { ...this.options.specOf(weapon).defaults, ...build };
  }

  /** 方案里每个非空槽的 id（含默认件），按槽序。 */
  ids(weapon: string, build: WeaponBuild): string[] {
    const resolved = this.resolve(weapon, build);
    const out: string[] = [];
    for (const slot of this.options.specOf(weapon).slots) {
      const id = resolved[slot];
      if (id) out.push(id);
    }
    return out;
  }

  /** 方案里每个非空槽的定义（目录里查不到的跳过）。 */
  defs(weapon: string, build: WeaponBuild): LoadoutModDef[] {
    const out: LoadoutModDef[] = [];
    for (const id of this.ids(weapon, build)) {
      const def = this.options.catalog[id];
      if (def) out.push(def);
    }
    return out;
  }

  /** 已用改装点数（含默认件）。 */
  points(weapon: string, build: WeaponBuild): number {
    return this.defs(weapon, build).reduce((sum, def) => sum + def.points, 0);
  }

  /** 返回全部问题（不短路），UI 可以一次列全。单趟遍历：槽位/兼容共用一份 installed。 */
  validate(weapon: string, build: WeaponBuild): BuildReason[] {
    const spec = this.options.specOf(weapon);
    const look = this.options.lookOf(weapon);
    const category = this.options.categoryOf?.(weapon) ?? look;
    const resolved = this.resolve(weapon, build);
    const reasons: BuildReason[] = [];
    const installed = new Set<string>();

    for (const slot of Object.keys(resolved)) {
      const id = resolved[slot];
      if (!id) continue;
      if (!spec.slots.includes(slot)) {
        // 多出来的槽位不算"已装"：否则会拿它去比 requires/excludes，报出假的互斥。
        reasons.push('wrong-slot');
        continue;
      }
      const def = this.options.catalog[id];
      if (!def) {
        reasons.push('unknown-attachment');
        continue;
      }
      installed.add(id);
      if (def.slot !== slot) reasons.push('wrong-slot');
      const compatible = def.fit.includes(look) || def.fitCategories?.includes(category);
      if (!compatible) reasons.push('incompatible');
    }

    for (const id of installed) {
      const def = this.options.catalog[id];
      if (!def?.requires) continue;
      for (const need of def.requires) {
        if (!installed.has(need)) reasons.push('missing-prerequisite');
      }
    }

    // 互斥两两检查：任一方声明即可（excludes 双向生效）。
    const ids = [...installed];
    for (let i = 0; i < ids.length; i++) {
      for (let j = i + 1; j < ids.length; j++) {
        const a = this.options.catalog[ids[i]!];
        const b = this.options.catalog[ids[j]!];
        if (a?.excludes?.includes(ids[j]!) || b?.excludes?.includes(ids[i]!)) reasons.push('conflict');
      }
    }

    if (this.points(weapon, build) > spec.budget) reasons.push('over-budget');
    return [...new Set(reasons)];
  }

  /** 装一件：失败时原样返回旧方案，不产生部分写入。 */
  equip(weapon: string, build: WeaponBuild, slot: string, id: string): BuildResult {
    if (!this.options.specOf(weapon).slots.includes(slot)) return { ok: false, build, reason: 'wrong-slot' };
    const next: WeaponBuild = { ...build, [slot]: id };
    const reasons = this.validate(weapon, next);
    if (reasons.length > 0) return { ok: false, build, reason: reasons[0] };
    return { ok: true, build: next };
  }

  /** 卸一件：空槽时是无操作，便于 UI 无脑调用。 */
  unequip(weapon: string, build: WeaponBuild, slot: string): BuildResult {
    const next: WeaponBuild = { ...build };
    delete next[slot];
    const reasons = this.validate(weapon, next);
    if (reasons.length > 0) return { ok: false, build, reason: reasons[0] };
    return { ok: true, build: next };
  }

  /**
   * 卸下某槽时连带要卸的槽：谁 `requires` 了被卸件，谁就得一起下来
   * （否则 validate 报 missing-prerequisite，卸件会永远失败——卸导轨把激光锁死）。
   * `ids` 是"从枪上取下来的东西"，由调用方负责放回仓库/背包。
   */
  dropWithDependents(weapon: string, build: WeaponBuild, slot: string): { build: WeaponBuild; ids: string[] } {
    const next: WeaponBuild = { ...build };
    const dropped = new Set<string>();
    const id = next[slot];
    if (id) dropped.add(id);
    delete next[slot];

    // 传递闭包：A 被卸 → 依赖 A 的 B 也要卸 → 依赖 B 的 C 也要卸。
    for (;;) {
      let grew = false;
      for (const other of this.options.specOf(weapon).slots) {
        const otherId = next[other];
        if (!otherId) continue;
        const def = this.options.catalog[otherId];
        if (!def?.requires?.some((need) => dropped.has(need))) continue;
        dropped.add(otherId);
        delete next[other];
        grew = true;
      }
      if (!grew) break;
    }

    return { build: next, ids: [...dropped] };
  }
}

export function createLoadoutRules(options: LoadoutRulesOptions): LoadoutRules {
  return new LoadoutRules(options);
}
