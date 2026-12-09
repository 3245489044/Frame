/**
 * 计划 → 资产依赖清单：构建之前就能算出的「要拿哪几件 GLB」。
 *
 * 为什么要独立成一层：需求是数据属性，不是构建的副产物。靠"先建一遍、把 placeAsset
 * 请求的 id 记下来"来发现需求，会让每次换图都建两遍，而且已加载的资产在收集期就真的
 * 实例化，"空跑很便宜"的假设不成立。
 *
 * 该函数是纯计算：不碰 THREE、不做 IO，测试与离线审计都可直接消费。三类来源按序合并：
 * 1. 对象走 `PropBuilder.uses`（注册表里随 builder 一起声明，谁加 kind 谁声明依赖）；
 * 2. 非 builder 节点走调用方给的 `nodeAssets`（框架/产品固有节点的静态表）；
 * 3. 场景能力位（`plan.capabilities`）触发的整体依赖走 `capabilityAssets`。
 */

import type { ScenePlan, ScenePlanObject } from "scene-framework";

/** 依赖查询源：任何 `get(kind)` 能取到带 `uses` 声明的注册表都满足（`PropRegistry` 亦然）。 */
export interface PropDependencySource {
  get(
    kind: string,
  ): { readonly uses?: (object: ScenePlanObject) => readonly string[] } | undefined;
}

export interface DeclareSceneDepsOptions {
  /**
   * 参与 builder 依赖的对象谓词；缺省 `tags` 含 `prop`。
   * 产品若用别的标记区分"走 builder 的物件"，在这里换口径，不要改走查器。
   */
  readonly isProp?: (object: ScenePlanObject) => boolean;
  /** 非 builder 节点的静态依赖：`object.kind` → 资产 id。 */
  readonly nodeAssets?: Readonly<Record<string, readonly string[]>>;
  /** 能力位触发的依赖：`capabilities` 里的值 → 资产 id。 */
  readonly capabilityAssets?: Readonly<Record<string, readonly string[]>>;
}

/** 计划里"构建前必须就绪"的资产 id（升序去重，便于对拍与日志）。 */
export function declareSceneDeps(
  plan: Pick<ScenePlan, "objects" | "capabilities">,
  source: PropDependencySource,
  options: DeclareSceneDepsOptions = {},
): readonly string[] {
  const isProp = options.isProp ?? ((object: ScenePlanObject) => object.tags.includes("prop"));
  const ids = new Set<string>();

  for (const object of plan.objects) {
    if (isProp(object)) {
      const uses = source.get(object.kind)?.uses;
      if (uses) for (const id of uses(object)) ids.add(id);
      continue;
    }
    const nodeIds = options.nodeAssets?.[object.kind];
    if (nodeIds) for (const id of nodeIds) ids.add(id);
  }

  for (const capability of plan.capabilities ?? []) {
    const fixed = options.capabilityAssets?.[capability];
    if (fixed) for (const id of fixed) ids.add(id);
  }

  return [...ids].sort();
}
