/**
 * 画质档位。
 * 独立定义而不从产品设置导入：后处理只关心分辨率与效果开关策略，
 * 与产品设置里的同名联合类型结构一致，可直接互相赋值。
 *
 * 五档：test 用于低配/无 GPU 验证，ultra 打开满档。内部统一用
 * qualityRank 比较，避免每处写一长串字符串三元表达式。
 */
export type Quality = 'test' | 'low' | 'medium' | 'high' | 'ultra';

export type QualityRank = 0 | 1 | 2 | 3 | 4;

const RANKS: Record<Quality, QualityRank> = {
  test: 0,
  low: 1,
  medium: 2,
  high: 3,
  ultra: 4,
};

/** 未知值按 low 处理：存档里出现旧档位时不至于把效果全开或全关。 */
export function qualityRank(quality: Quality): QualityRank {
  return RANKS[quality] ?? 1;
}
