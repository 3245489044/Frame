/**
 * 布局随机流：一个 seed 派生若干互不干扰的序列。
 *
 * 自 S0 起这些流不是引擎，而是 `SceneRandom` 路径树上的**根路径别名**；
 * 自 S1 起结构被拆成 6 条**相位流**，每个相位有自己的路径，所以
 * "改门"不会挪房间、"改模板表"不会挪房间、"改立面洞"不会挪空间：
 *
 * | 相位 | 路径 | 负责 |
 * | --- | --- | --- |
 * | 房间图 | `layout/rooms` | 入口尺寸/位置、主线、走廊、支线生长 |
 * | 门 | `layout/doors` | 相邻房间对的开门宽度与选择 |
 * | 组包络 | `layout/groups` | 组数量、包络尺寸与位置、入口/撤离边 |
 * | 组内空间 | `layout/spaces` | 包络内的空间生长 |
 * | 立面洞 | `layout/facade` | 外壳对外开口的位置与数量 |
 * | 模板 | `decor/templates` | 房间模板选择（内容决策，不是结构） |
 *
 * `layout`（无子路径）保留为**历史根**：`createLayoutStreams(seed).layout`
 * 与改造前的 `layout` 序列逐位相同，供外部重放与老用例对齐使用。结构生成不再用它。
 */

import type { Rng } from "scene-framework";

import { createSceneRandom, type RandomScope, type SceneSeed } from "../random/sceneRandom.js";

export type LayoutStreamName = "layout" | "loot" | "spawn" | "decor" | "building";

export interface LayoutStreams {
  /** 历史根：结构生成已不再使用，仅作重放/对齐。 */
  readonly layout: Rng;
  readonly loot: Rng;
  readonly spawn: Rng;
  readonly decor: Rng;
  /** 外壳级随机（屋面/立面材质等）；当前结构走相位流，这条留给 S3。 */
  readonly building: Rng;
  /** 相位流（S1）。 */
  readonly rooms: Rng;
  readonly doors: Rng;
  readonly groups: Rng;
  readonly spaces: Rng;
  readonly facade: Rng;
  readonly templates: Rng;
  /**
   * 路径树本身：需要"按实体派生"的调用方（如内容 program 分配）直接用它，
   * 不必为每一种实体在 `LayoutStreams` 上加字段。
   */
  readonly random: RandomScope;
}

export function createLayoutStreams(seed: SceneSeed): LayoutStreams {
  const random = createSceneRandom(seed);
  // 用 getter 惰性取流：只用到哪条就派生哪条，观测日志里出现的路径才是"真被抽过的"，
  // 而不是"构造时顺手建出来的"。`at()` 本身有缓存，重复访问返回同一实例，不会重置序列。
  return {
    get layout() {
      return random.at("layout");
    },
    get loot() {
      return random.at("loot");
    },
    get spawn() {
      return random.at("spawn");
    },
    get decor() {
      return random.at("decor");
    },
    get building() {
      return random.at("building");
    },
    get rooms() {
      return random.at("layout/rooms");
    },
    get doors() {
      return random.at("layout/doors");
    },
    get groups() {
      return random.at("layout/groups");
    },
    get spaces() {
      return random.at("layout/spaces");
    },
    get facade() {
      return random.at("layout/facade");
    },
    get templates() {
      return random.at("decor/templates");
    },
    get random() {
      return random;
    },
  };
}

/** 单条命名流，供只需要一条序列的调用方使用（如工具链按流名重放）。 */
export function createLayoutStream(name: LayoutStreamName, seed: SceneSeed): Rng {
  return createSceneRandom(seed).at(name);
}

