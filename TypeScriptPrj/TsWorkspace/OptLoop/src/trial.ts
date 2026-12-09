/**
 * 试验（Trial）快照：一次候选优化 = 种子 + 收敛后的参数 + 来源谱系。
 *
 * 快照只存数据，不持有场景/材质等可变对象；同一 (seed, params) 必须可复现，
 * 供回放、A/B 对照与失败回滚使用。
 */

import { digestOf } from 'scene-framework';
import type { KnobSchema } from './knob.js';

export type TrialStrategy = 'baseline' | 'grid' | 'mutate' | 'evolve';

export interface TrialSpec {
  /** 试验唯一 id（谱系内唯一）。 */
  id: string;
  /** 布局种子；同一参数跨多种子复跑以排除偶然。 */
  seed: string;
  /** 已收敛到 schema 边界/步长的参数。 */
  params: Record<string, number>;
  /** 父试验 id；基线为 null，变异/进化可追溯。 */
  parentId: string | null;
  strategy: TrialStrategy;
  note?: string;
}

export interface TrialInit {
  id: string;
  seed: string;
  params: Readonly<Record<string, number>>;
  parentId?: string | null;
  strategy: TrialStrategy;
  note?: string;
}

/** 稳定指纹：参数按键名排序后序列化，避免键序漂移造成摘要不一致。 */
export function trialDigest(params: Readonly<Record<string, number>>, namespace = 'opt-trial'): string {
  const ordered = Object.fromEntries(Object.entries(params).sort(([a], [b]) => a.localeCompare(b)));
  return digestOf(namespace, ordered);
}

/**
 * 场景指纹：参数 + 结构摘要 + 内容摘要。
 *
 * 只绑参数不够——同一组参数在不同代码/资产版本下会生成不同场景，
 * 旧截图算出的像素指标不能记到新场景头上。截图指标必须绑这份指纹才允许回填。
 */
export function trialFingerprint(
  params: Readonly<Record<string, number>>,
  structureDigest: string,
  contentDigest: string,
  namespace = 'opt-scene',
): string {
  return digestOf(namespace, { params, structure: structureDigest, content: contentDigest });
}

/** 按 schema 收敛参数并生成快照。 */
export function makeTrial(schema: KnobSchema, init: TrialInit): TrialSpec {
  return {
    id: init.id,
    seed: init.seed,
    params: schema.clamp(init.params),
    parentId: init.parentId ?? null,
    strategy: init.strategy,
    note: init.note,
  };
}
