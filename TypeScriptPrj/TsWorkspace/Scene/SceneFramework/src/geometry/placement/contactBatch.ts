/**
 * 几何内核 · 接触审计**批处理层**（contactBatch）。
 *
 * 把单模型 `auditContacts` 升级为「批量模型流水线」的纯函数底座（零 THREE / 零随机 / 零依赖）：
 * - `hashParts`：按件内容做确定性指纹（FNV-1a 64bit 十六进制），供增量缓存 / 基线对比 / 去重；
 * - `iterateAuditBatch`：生成器逐模型审计（流式，失败隔离：单模型异常记 `error` 不中断整批）；
 * - `auditContactsBatch`：汇总批量报告（`contact-batch/v1`），带 `cache` 复用（同指纹直接回放，标 `cached: true`）与门禁判定；
 * - `diffBatchReports`：两份批量报告做模型级 diff（新增 / 消失 / 读数变化），供回归锁与基线对账。
 *
 * 约定：报告数组顺序 = 输入顺序（稳定可复现）；模型内 issues 明细不进入批量报告（需要明细走单模型 `auditContacts`）。
 */

import {
  auditContacts,
  type AuditPart,
  type ContactAuditOptions,
  type ContactIssueCode,
} from './contactAudit.js';

export interface ContactBatchModel {
  readonly id: string;
  readonly parts: readonly AuditPart[];
  /** 透传元数据（pack / seed / lotId / formId …），不参与审计与指纹。 */
  readonly meta?: Readonly<Record<string, unknown>>;
}

export interface ContactBatchModelResult {
  readonly id: string;
  /** 件表内容指纹（FNV-1a 64bit hex，16 位）：同指纹 ⇒ 同审计结果（增量缓存依据）。 */
  readonly hash: string;
  readonly parts: number;
  readonly coplanarPairs: number;
  readonly coplanarAreaM2: number;
  readonly gapExcess: number;
  readonly floaters: number;
  readonly penetrations: number;
  readonly rawPlace: number;
  readonly skewed: number;
  readonly issueCounts: Readonly<Record<ContactIssueCode, number>>;
  /** 该模型是否通过（缺省口径：coplanarPairs === 0 且 gapExcess === 0）。 */
  readonly pass: boolean;
  /** 命中缓存回放（未重算）。 */
  readonly cached: boolean;
  /** 单模型审计抛错时的错误信息（失败隔离，不中断整批）。 */
  readonly error?: string;
  readonly meta?: Readonly<Record<string, unknown>>;
}

export interface ContactBatchTotals {
  readonly models: number;
  readonly passed: number;
  readonly failed: number;
  readonly errored: number;
  readonly parts: number;
  readonly coplanarPairs: number;
  readonly coplanarAreaM2: number;
  readonly gapExcess: number;
  readonly floaters: number;
  readonly penetrations: number;
  readonly rawPlace: number;
  readonly skewed: number;
}

export interface ContactBatchGate {
  readonly pass: boolean;
  readonly reasons: readonly string[];
}

export interface ContactBatchReport {
  readonly schema: 'contact-batch/v1';
  readonly options: Readonly<Required<Pick<ContactAuditOptions, 'coplanarEpsMeters' | 'minOverlapAreaM2' | 'gapToleranceMeters' | 'floatToleranceMeters' | 'penetrationToleranceMeters' | 'groundY'>>>;
  readonly models: readonly ContactBatchModelResult[];
  readonly totals: ContactBatchTotals;
  readonly gate: ContactBatchGate;
}

export interface ContactBatchOptions extends ContactAuditOptions {
  /** 计划阶段的缓存：key = `hash`，value = 上一次结果（回放时 updated meta/id）。缺省空。 */
  readonly cache?: ReadonlyMap<string, ContactBatchModelResult>;
  /**
   * 门禁口径（缺省 all = 全部通过才算过）：
   * - `coplanarPairs` / `gapExcess` / `rawPlace`：给数值则要求 ≤ 该值；
   * - `maxFailedModels`：允许不通过的模型数上限（缺省 0）。
   */
  readonly gate?: {
    readonly coplanarPairs?: number;
    readonly gapExcess?: number;
    readonly rawPlace?: number;
    readonly maxFailedModels?: number;
  };
  /** 进度回调（done 从 1 起）。 */
  readonly onProgress?: (done: number, total: number, id: string) => void;
}

const EPS = 1e-9;

/** 数值规整：消掉浮点噪声（保留 1e-6 m 精度），保证指纹跨平台稳定。 */
function quantize(value: number): number {
  return Math.round(value * 1e6) / 1e6;
}

/** 指纹：FNV-1a 64bit（BigInt），输入为件表的确定性规范化串。 */
export function hashParts(parts: readonly AuditPart[]): string {
  let hash = 0xcbf29ce484222325n;
  const prime = 0x100000001b3n;
  const mask = 0xffffffffffffffffn;
  const feed = (text: string): void => {
    for (let i = 0; i < text.length; i += 1) {
      hash ^= BigInt(text.charCodeAt(i));
      hash = (hash * prime) & mask;
    }
  };
  for (const p of parts) {
    const c = p.contact;
    const contactSig = c
      ? `${c.kind}|${c.face}|${c.s === undefined ? '' : quantize(c.s)}|${c.y === undefined ? '' : quantize(c.y)}|${c.proud === undefined ? '' : quantize(c.proud)}|${c.clearance === undefined ? '' : quantize(c.clearance)}|${c.corner?.ownership ?? ''}`
      : '-';
    feed(`${p.id}\u0001${quantize(p.u)}\u0001${quantize(p.v)}\u0001${quantize(p.y)}\u0001${quantize(p.yaw ?? 0)}\u0001${quantize(p.w)}\u0001${quantize(p.d)}\u0001${quantize(p.h)}\u0001${contactSig}\u0002`);
  }
  return hash.toString(16).padStart(16, '0');
}

const ISSUE_CODES: readonly ContactIssueCode[] = ['coplanar-overlap', 'gap-excess', 'float', 'penetration', 'raw-place'];

function gateOf(totals: ContactBatchTotals, gate: ContactBatchOptions['gate']): ContactBatchGate {
  const reasons: string[] = [];
  const maxFailed = gate?.maxFailedModels ?? 0;
  if (totals.failed + totals.errored > maxFailed + EPS) {
    reasons.push(`未通过模型数 ${totals.failed + totals.errored} > 允许 ${maxFailed}`);
  }
  if (gate?.coplanarPairs !== undefined && totals.coplanarPairs > gate.coplanarPairs) {
    reasons.push(`coplanarPairs ${totals.coplanarPairs} > ${gate.coplanarPairs}`);
  }
  if (gate?.gapExcess !== undefined && totals.gapExcess > gate.gapExcess) {
    reasons.push(`gapExcess ${totals.gapExcess} > ${gate.gapExcess}`);
  }
  if (gate?.rawPlace !== undefined && totals.rawPlace > gate.rawPlace) {
    reasons.push(`rawPlace ${totals.rawPlace} > ${gate.rawPlace}`);
  }
  return { pass: reasons.length === 0, reasons };
}

function auditOne(model: ContactBatchModel, options: ContactBatchOptions, hash: string): ContactBatchModelResult {
  const issueCounts: Record<ContactIssueCode, number> = { 'coplanar-overlap': 0, 'gap-excess': 0, float: 0, penetration: 0, 'raw-place': 0 };
  try {
    const report = auditContacts(model.parts, options);
    for (const issue of report.issues) issueCounts[issue.code] += 1;
    const pass = report.coplanarPairs === 0 && report.gapExcess === 0;
    return {
      id: model.id,
      hash,
      parts: report.parts,
      coplanarPairs: report.coplanarPairs,
      coplanarAreaM2: report.coplanarAreaM2,
      gapExcess: report.gapExcess,
      floaters: report.floaters,
      penetrations: report.penetrations,
      rawPlace: report.rawPlace,
      skewed: report.skewed,
      issueCounts,
      pass,
      cached: false,
      ...(model.meta ? { meta: model.meta } : {}),
    };
  } catch (error) {
    return {
      id: model.id,
      hash,
      parts: model.parts.length,
      coplanarPairs: 0,
      coplanarAreaM2: 0,
      gapExcess: 0,
      floaters: 0,
      penetrations: 0,
      rawPlace: 0,
      skewed: 0,
      issueCounts,
      pass: false,
      cached: false,
      error: error instanceof Error ? error.message : String(error),
      ...(model.meta ? { meta: model.meta } : {}),
    };
  }
}

/**
 * 流式批量审计：逐模型产出结果（不一次性持有全部结果）。
 * 命中 `options.cache`（同 hash）直接回放并标 `cached: true`；单模型抛错被隔离进 `error`。
 */
export function* iterateAuditBatch(
  models: Iterable<ContactBatchModel>,
  options: ContactBatchOptions = {},
): Generator<ContactBatchModelResult> {
  let done = 0;
  for (const model of models) {
    const hash = hashParts(model.parts);
    const cached = options.cache?.get(hash);
    let result: ContactBatchModelResult;
    if (cached) {
      result = {
        ...cached,
        id: model.id,
        cached: true,
        ...(model.meta ? { meta: model.meta } : {}),
      };
    } else {
      result = auditOne(model, options, hash);
    }
    done += 1;
    options.onProgress?.(done, Number.NaN, model.id);
    yield result;
  }
}

/** 汇总批量审计报告（`contact-batch/v1`）；同时输出门禁判定。 */
export function auditContactsBatch(
  models: readonly ContactBatchModel[],
  options: ContactBatchOptions = {},
): ContactBatchReport {
  const results: ContactBatchModelResult[] = [];
  for (const result of iterateAuditBatch(models, options)) results.push(result);
  const totals: ContactBatchTotals = {
    models: results.length,
    passed: results.filter((r) => r.pass).length,
    failed: results.filter((r) => !r.pass && r.error === undefined).length,
    errored: results.filter((r) => r.error !== undefined).length,
    parts: results.reduce((sum, r) => sum + r.parts, 0),
    coplanarPairs: results.reduce((sum, r) => sum + r.coplanarPairs, 0),
    coplanarAreaM2: Math.round(results.reduce((sum, r) => sum + r.coplanarAreaM2, 0) * 1e6) / 1e6,
    gapExcess: results.reduce((sum, r) => sum + r.gapExcess, 0),
    floaters: results.reduce((sum, r) => sum + r.floaters, 0),
    penetrations: results.reduce((sum, r) => sum + r.penetrations, 0),
    rawPlace: results.reduce((sum, r) => sum + r.rawPlace, 0),
    skewed: results.reduce((sum, r) => sum + r.skewed, 0),
  };
  return {
    schema: 'contact-batch/v1',
    options: {
      coplanarEpsMeters: options.coplanarEpsMeters ?? 1e-4,
      minOverlapAreaM2: options.minOverlapAreaM2 ?? 4e-4,
      gapToleranceMeters: options.gapToleranceMeters ?? 0.03,
      floatToleranceMeters: options.floatToleranceMeters ?? 0.05,
      penetrationToleranceMeters: options.penetrationToleranceMeters ?? 0.1,
      groundY: options.groundY ?? 0,
    },
    models: results,
    totals,
    gate: gateOf(totals, options.gate),
  };
}

export interface ContactBatchDiffEntry {
  readonly id: string;
  readonly kind: 'added' | 'removed' | 'changed' | 'same';
  readonly before?: ContactBatchModelResult;
  readonly after?: ContactBatchModelResult;
}

/** 两份批量报告的模型级 diff（按 id 对齐；用于回归锁 / 基线对账，只报变化项）。 */
export function diffBatchReports(
  before: ContactBatchReport,
  after: ContactBatchReport,
): ContactBatchDiffEntry[] {
  const out: ContactBatchDiffEntry[] = [];
  const beforeById = new Map(before.models.map((m) => [m.id, m]));
  const afterById = new Map(after.models.map((m) => [m.id, m]));
  for (const [id, a] of afterById) {
    const b = beforeById.get(id);
    if (!b) {
      out.push({ id, kind: 'added', after: a });
      continue;
    }
    const changed = b.hash !== a.hash
      || b.coplanarPairs !== a.coplanarPairs
      || b.gapExcess !== a.gapExcess
      || b.floaters !== a.floaters
      || b.penetrations !== a.penetrations
      || b.rawPlace !== a.rawPlace
      || b.pass !== a.pass;
    out.push({ id, kind: changed ? 'changed' : 'same', before: b, after: a });
  }
  for (const [id, b] of beforeById) {
    if (!afterById.has(id)) out.push({ id, kind: 'removed', before: b });
  }
  return out;
}