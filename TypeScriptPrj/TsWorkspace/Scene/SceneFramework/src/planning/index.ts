/**
 * 规划搜索与资源治理出口：候选选择策略 / 图可达 / 配额分配 / 预算账本与降级。
 * 全部与地块、包名、角色表解耦（由调用方注入谓词与策略）。
 */
export * from './selection.js';
export * from './graph.js';
export * from './candidates.js';
export * from './quota.js';
export * from './ledger.js';
export * from './demotion.js';
export * from './pipeline.js';
export * from './search.js';
export * from './topology.js';
export * from './envelope.js';