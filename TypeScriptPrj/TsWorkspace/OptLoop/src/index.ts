/**
 * OptLoop — 引擎无关的参数迭代优化内核公共入口。
 *
 * 分层：knob（参数契约）→ trial（快照谱系）→ campaign（候选生成 / 并发执行 / 排名）。
 * 生成与审计由调用方以 `evaluate` 注入，框架不依赖 THREE、DOM 或具体内容管线。
 */

export {
  createKnobSchema,
  roundToStep,
  type KnobGroups,
  type KnobSchema,
  type OptKnob,
  type OptLane,
} from './knob.js';

export {
  makeTrial,
  trialDigest,
  trialFingerprint,
  type TrialInit,
  type TrialSpec,
  type TrialStrategy,
} from './trial.js';

export {
  evaluateAll,
  runCampaign,
  type CampaignOptions,
  type CampaignReport,
  type CampaignStrategy,
  type CampaignSummary,
  type ScoredTrial,
} from './campaign.js';
