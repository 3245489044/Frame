/**
 * 种群规划器：把"每个区域允许多少敌人"算成一张可执行的投放清单。
 *
 * 只做算术，不碰场景、不碰 RNG、不碰时间：同一份输入永远得到同一份输出，
 * 于是可以在单元测试里断言"预算不会被超支""上限不会被突破""空场会回补"。
 * 真正的生成时机、生成点、生成间隔由 `PopulationDirector` 决定。
 */

import type { EcologyCap } from './types.js';

export interface PopulationSpecies {
  readonly id: string;
  /** 生成权重：越大越常被选中。 */
  readonly weight: number;
  /** 单只占用的生成预算。 */
  readonly budgetCost: number;
  readonly lane: 'air' | 'ground';
  readonly waveMin: number;
  readonly cap: EcologyCap;
}

export interface PopulationRegion {
  readonly id: string;
  /** 该区域可用的生成预算；与 `budgetCost` 同单位。 */
  readonly budget: number;
  /** 是否容纳空中单位。 */
  readonly air: boolean;
}

export interface PopulationRequest {
  readonly region: string;
  readonly species: string;
  /** 本次最多补多少只（0 = 不补）。 */
  readonly count: number;
}

/** 现状：区域 → 物种 → 当前存活数。缺项按 0 处理。 */
export type PopulationState = Readonly<Record<string, Readonly<Record<string, number>> | undefined>>;

export interface PlanInput {
  readonly regions: readonly PopulationRegion[];
  readonly species: readonly PopulationSpecies[];
  readonly state: PopulationState;
  /** 缺口小于该值就不补，压掉"刚死一只立刻刷一只"的抖动。 */
  readonly hysteresis?: number;
}

/**
 * 按预算做加权分配，再按种群上限与现状算缺口。
 *
 * 顺序保证确定性：物种按 id 升序参与分配，平票时 id 小的先拿。
 */
export function planPopulation(input: PlanInput): readonly PopulationRequest[] {
  const hysteresis = input.hysteresis ?? 1;
  const requests: PopulationRequest[] = [];
  const catalogue = [...input.species].sort((a, b) => (a.id < b.id ? -1 : 1));

  for (const region of input.regions) {
    const alive = input.state[region.id] ?? {};
    const candidates = catalogue.filter(
      (species) => species.cap.perRegion > 0 && (region.air || species.lane !== 'air'),
    );
    if (candidates.length === 0) continue;

    const capacity = Math.max(0, Math.floor(region.budget));
    const allocation = allocate(candidates, capacity);
    let spent = allocation.reduce((sum, entry) => sum + entry.budget, 0);

    for (const entry of allocation) {
      const species = entry.species;
      const current = alive[species.id] ?? 0;
      // waveMin 是"同屏最低保有量"，空场时优先满足它，其余按预算分配。
      const floor = Math.min(species.cap.perRegion, Math.max(species.waveMin, 0));
      const target = Math.max(entry.count, floor);
      const deficit = target - current;
      if (deficit < hysteresis) continue;
      const affordable = Math.floor((capacity - spent + entry.budget) / species.budgetCost);
      const count = Math.max(0, Math.min(deficit, affordable));
      if (count === 0) continue;
      spent += count * species.budgetCost;
      requests.push({ region: region.id, species: species.id, count });
    }
  }

  return requests;
}

interface Allocation {
  readonly species: PopulationSpecies;
  readonly count: number;
  readonly budget: number;
}

/** 加权最大余数法：先按权重分整只，再按余数补零头，最后按上限夹紧。 */
function allocate(species: readonly PopulationSpecies[], capacity: number): readonly Allocation[] {
  const weights = species.map((entry) => Math.max(0.0001, entry.weight) / Math.max(0.0001, entry.budgetCost));
  const totalWeight = weights.reduce((sum, value) => sum + value, 0);

  const raw = species.map((_, index) => (capacity * weights[index]) / totalWeight);
  const counts = raw.map((value, index) => {
    const cap = Math.floor(capacity * (weights[index] / totalWeight));
    return Math.min(species[index].cap.perRegion, Math.max(0, Math.floor(value)), cap);
  });

  // 余数补零头：按小数部分降序，仍受上限约束。
  const order = raw
    .map((value, index) => ({ index, frac: value - Math.floor(value) }))
    .sort((a, b) => (b.frac === a.frac ? a.index - b.index : b.frac - a.frac));

  let assigned = counts.reduce((sum, value) => sum + value, 0);
  for (const entry of order) {
    if (assigned >= capacity) break;
    if (counts[entry.index] >= species[entry.index].cap.perRegion) continue;
    counts[entry.index] += 1;
    assigned += 1;
  }

  return species.map((entry, index) => ({
    species: entry,
    count: counts[index],
    budget: counts[index] * entry.budgetCost,
  }));
}

/** 缺口估算：给导演做"还要等多久才回补"的粗略节奏（秒）。 */
export function refillDelay(cap: EcologyCap, alive: number, nowSinceClear: number): number {
  if (cap.perRegion <= 0) return Number.POSITIVE_INFINITY;
  const ratio = Math.min(1, Math.max(0, alive / cap.perRegion));
  return Math.max(0, cap.respawn * (1 - ratio) - nowSinceClear);
}
