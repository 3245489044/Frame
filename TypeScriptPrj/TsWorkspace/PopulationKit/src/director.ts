/**
 * 种群导演：把"规划器算出的缺口"变成"这一帧补不补、补在哪、补几只"。
 *
 * 三层分工：`relations` 管谁吃谁，`population` 管算术，这里只管**执行节奏**。
 * 节奏用一个"按头错开"的滴灌计时器：每次成功补 1 只，然后按 `respawn / 上限`
 * 再等一拍。效果是空场后不是"一口气刷满"，而是一只一只回到编制。
 */

import type { PopulationRegion, PopulationRequest, PopulationSpecies, PopulationState } from './population.js';
import { planPopulation } from './population.js';

export interface Point3 {
  readonly x: number;
  readonly y: number;
  readonly z: number;
}

export interface ZoneSpec extends PopulationRegion {
  readonly points: readonly Point3[];
}

export interface SpawnEvent {
  readonly zone: string;
  readonly species: string;
}

export interface DirectorOptions {
  readonly zones: readonly ZoneSpec[];
  readonly species: readonly PopulationSpecies[];
  /** 生成落点：返回 false 表示这次放弃（落在墙里等），导演不会重试同一点。 */
  readonly spawn: (species: string, point: Point3) => boolean;
  readonly rng: { next(): number };
  /** 全场活体上限：导演是"补充"，不是"加难度"的第二个旋钮。 */
  readonly maxLive: number;
  readonly hysteresis?: number;
}

export class PopulationDirector {
  private readonly clocks = new Map<string, number>();
  /** 区域 → 出生点轮转游标，避免同一只出生点被反复选中。 */
  private readonly cursor = new Map<string, number>();
  private readonly zones: readonly ZoneSpec[];
  private readonly species: readonly PopulationSpecies[];
  private readonly spawnAt: DirectorOptions['spawn'];
  private readonly rng: { next(): number };
  private readonly maxLive: number;
  private readonly hysteresis: number;

  constructor(options: DirectorOptions) {
    this.zones = options.zones.filter((zone) => zone.points.length > 0);
    this.species = options.species;
    this.spawnAt = options.spawn;
    this.rng = options.rng;
    this.maxLive = options.maxLive;
    this.hysteresis = options.hysteresis ?? 1;
  }

  /** 本帧执行一次补充；返回实际投放的事件，供日志/测试观察。 */
  tick(dt: number, state: PopulationState, live: number): readonly SpawnEvent[] {
    for (const [key, value] of this.clocks) {
      const next = value - dt;
      if (next <= 0) this.clocks.delete(key);
      else this.clocks.set(key, next);
    }

    if (live >= this.maxLive) return [];

    const requests = planPopulation({
      regions: this.zones,
      species: this.species,
      state,
      hysteresis: this.hysteresis,
    });

    const events: SpawnEvent[] = [];
    // 每次 tick 最多补一只：多点同时缺货时按规划顺序轮流，不叠成一波。
    // 同一 tick 内每个区域最多尝试一次落点：spawn 失败就等下一拍，不在同拍换物种重试同一点。
    const attemptedZones = new Set<string>();
    for (const request of requests) {
      if (live + events.length >= this.maxLive) break;
      const zone = this.zones.find((entry) => entry.id === request.region);
      if (!zone || attemptedZones.has(zone.id)) continue;
      const key = `${request.region}|${request.species}`;
      if (this.clocks.has(key)) continue;
      const species = this.species.find((entry) => entry.id === request.species);
      if (!species) continue;
      attemptedZones.add(zone.id);
      const point = this.pick(zone);
      if (!point) continue;
      if (!this.spawnAt(request.species, point)) continue;
      // 下次同一区域同种至少隔 `respawn / 上限` 秒：滴灌而非齐刷。
      this.clocks.set(key, Math.max(1, species.cap.respawn / Math.max(1, species.cap.perRegion)));
      events.push({ zone: request.region, species: request.species });
      break;
    }
    return events;
  }

  /** 当前缺口（不落地）：给 HUD 或调试面板用的只读视图。 */
  deficits(state: PopulationState): readonly PopulationRequest[] {
    return planPopulation({
      regions: this.zones,
      species: this.species,
      state,
      hysteresis: this.hysteresis,
    });
  }

  private pick(zone: ZoneSpec): Point3 {
    const total = zone.points.length;
    const index = (this.cursor.get(zone.id) ?? 0) % total;
    this.cursor.set(zone.id, index + 1);
    const point = zone.points[index];
    // 出生点抖动 ≤1.5m：同一锚点刷出来的两只不会完全重合。
    const jitter = 3;
    const dx = (this.rng.next() - 0.5) * jitter;
    const dz = (this.rng.next() - 0.5) * jitter;
    return { x: point.x + dx, y: point.y, z: point.z + dz };
  }
}

/**
 * 出生点聚成区域：按 `cell` 米网格分桶，同桶算一个"房间"。
 *
 * 不引入第二套区域定义：场景里已经有 `spawnPoints`，直接按空间聚比让人工标注
 * 房间更稳（换图/换布局不需要改数据）。空桶不产生区域，避免刷不出来的空编制。
 */
export function zonesFromPoints(
  points: readonly Point3[],
  options: { cell?: number; budgetPerPoint?: number; minBudget?: number; maxBudget?: number } = {},
): readonly ZoneSpec[] {
  const cell = options.cell ?? 22;
  const budgetPerPoint = options.budgetPerPoint ?? 0.55;
  const minBudget = options.minBudget ?? 1.2;
  const maxBudget = options.maxBudget ?? 3.6;

  const buckets = new Map<string, Point3[]>();
  for (const point of points) {
    const key = `${Math.floor(point.x / cell)}:${Math.floor(point.z / cell)}`;
    const bucket = buckets.get(key);
    if (bucket) bucket.push(point);
    else buckets.set(key, [point]);
  }

  const zones: ZoneSpec[] = [];
  for (const [id, bucket] of buckets) {
    const budget = Math.min(maxBudget, Math.max(minBudget, bucket.length * budgetPerPoint));
    zones.push({ id, budget, air: true, points: bucket });
  }
  return zones;
}

/** 点落在哪个区域；与 `zonesFromPoints` 用同一个网格口径，永远对得上。 */
export function zoneOfPoint(point: { x: number; z: number }, cell = 22): string {
  return `${Math.floor(point.x / cell)}:${Math.floor(point.z / cell)}`;
}
