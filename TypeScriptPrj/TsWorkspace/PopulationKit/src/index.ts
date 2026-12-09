/**
 * PopulationKit — 引擎无关的种群调度内核。
 *
 * 三层分工：
 * - `relations` 管谁吃谁（从角色/标签/食谱推捕食边，附带校验）；
 * - `population` 管算术（预算 + 权重 + 上限 + 现状 → 缺口清单，纯确定性、无 RNG）；
 * - `director` 管执行节奏（按头错开的滴灌计时器，`spawn` / `rng` 由调用方注入）。
 *
 * 只吃普通数据：不 import THREE、不碰 DOM、不认识任何产品的物种名。
 */

export { ecologyGraph, predatorsOf, preyOf, validateEcologyGraph } from "./relations.js";
export type { EcologyGraph, EcologyGraphReport, EcologySource } from "./relations.js";

export { planPopulation, refillDelay } from "./population.js";
export type {
  PlanInput,
  PopulationRegion,
  PopulationRequest,
  PopulationSpecies,
  PopulationState,
} from "./population.js";

export { PopulationDirector, zoneOfPoint, zonesFromPoints } from "./director.js";
export type { DirectorOptions, Point3, SpawnEvent, ZoneSpec } from "./director.js";

export type {
  EcologyAlarm,
  EcologyBurrow,
  EcologyCap,
  EcologyEdge,
  EcologyFear,
  EcologyGroup,
  EcologyNode,
  EcologyRole,
  EnemyEcology,
} from "./types.js";
