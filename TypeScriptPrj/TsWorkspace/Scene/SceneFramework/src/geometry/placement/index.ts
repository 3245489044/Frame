/**
 * 几何布置内核统一出口：矩形代数 / 精确铺排 / 落位坐标系 / 件度量 /
 * 剖面与环带求解 / 退台 / 通行净宽 / 包络 / 承托图 / 闭合裁决。
 *
 * 全部纯函数、零 THREE、零随机、零产品依赖。
 */
export * from './frame.js';
export * from './rect.js';
export * from './tile.js';
export * from './metric.js';
export * from './massingTiers.js';
export * from './roof.js';
export * from './roofSurface.js';
export * from './roofTiling.js';
export * from './roofGate.js';
export * from './roofTrim.js';
export * from './roofRegion.js';
export * from './roofLines.js';
export * from './roofSweep.js';
export * from './facade.js';
export * from './clearance.js';
export * from './envelope.js';
export * from './support.js';
export * from './supportGraph.js';
export * from './disposition.js';
export * from './collider.js';
export * from './contact.js';
export * from './contactAudit.js';
export * from './contactBatch.js';
export * from './contactResolve.js';