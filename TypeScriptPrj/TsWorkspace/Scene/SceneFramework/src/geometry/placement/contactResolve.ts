/**
 * 几何内核 · 接触**批量解算层**（contactResolve，CCF-B1）。
 *
 * 与 `contactBatch.ts`（只读审计）互补：按「模型 = 件表」批量把声明了接触的件重解到宿主面上，
 * 输出**补丁**（不原地改调用方数据）。纯函数 / 零 THREE / 零随机。
 *
 * 口径：
 * - 只用内核 `resolveContact`（六种接触唯一解算），本层不复制任何落位数学；
 * - 每轮按阶段序 `seat → stack → cover → butt → wrap → lap` 逐件解算；同轮内后解到的件读取
 *   前件**已打补丁后的工作副本**（叠层/链式宿主自然收敛）；
 * - 宿主解析：`contact.hostId` → 同模型内件；无 hostId / 宿主缺失 ⇒ 记 `unresolvedHosts`，不产出补丁；
 * - `skewed`（yaw 非 90° 正交）独立修正：吸附到最近四分之一圈；
 * - 幂等：补丁应用后再解，位姿与现值差 < `epsMeters` ⇒ 不再产出补丁（不动点）。
 */

import { resolveContact, type ContactContext, type ContactDefaults, CONTACT_DEFAULTS, type ContactPose, type ContactSpec } from './contact.js';
import type { AuditPart } from './contactAudit.js';
import type { ContactBatchModel } from './contactBatch.js';

export interface ContactPatch {
  readonly partId: string;
  readonly u?: number;
  readonly v?: number;
  readonly y?: number;
  readonly yaw?: number;
  readonly scaleU?: number;
}

export interface ContactModelPatchResult {
  readonly id: string;
  readonly patches: readonly ContactPatch[];
  /** 有 contact 但缺 hostId / 宿主找不到的件数。 */
  readonly unresolvedHosts: number;
  /** 无 contact 声明（裸落位）的件数——本层不臆造接触，交声明层补。 */
  readonly undeclared: number;
  /** 迭代轮数（到不动点即停，≤ maxRounds）。 */
  readonly rounds: number;
}

export interface ResolveContactsBatchOptions {
  readonly defaults?: ContactDefaults;
  /** 位姿差异阈值（米 / 弧度），小于它视为已到位：缺省 1e-4。 */
  readonly epsMeters?: number;
  /** 最多迭代轮数：缺省 3。 */
  readonly maxRounds?: number;
  /** lap 道号：缺省同宿主同面按 y 升序编号（0 起）。 */
  readonly lapIndexOf?: (part: AuditPart, modelId: string) => number;
}

/** 阶段序：先铺底（承托），再立面嵌贴，最后叠层。 */
const STAGE_ORDER: Readonly<Record<ContactSpec['kind'], number>> = {
  seat: 0,
  stack: 1,
  cover: 2,
  butt: 3,
  wrap: 4,
  lap: 5,
};

const round6 = (v: number): number => Math.round(v * 1e6) / 1e6;

function hostRectOf(p: AuditPart): { u0: number; u1: number; v0: number; v1: number; topY: number } {
  const yaw = p.yaw ?? 0;
  const c = Math.abs(Math.cos(yaw));
  const s = Math.abs(Math.sin(yaw));
  const halfU = (c * Math.abs(p.w) + s * Math.abs(p.d)) / 2;
  const halfV = (s * Math.abs(p.w) + c * Math.abs(p.d)) / 2;
  return { u0: p.u - halfU, u1: p.u + halfU, v0: p.v - halfV, v1: p.v + halfV, topY: p.y + p.h };
}

function poseDelta(part: AuditPart, pose: ContactPose, eps: number): ContactPatch | null {
  const patch: { partId: string; u?: number; v?: number; y?: number; yaw?: number; scaleU?: number } = { partId: part.id };
  let changed = false;
  if (Math.abs(pose.u - part.u) > eps) { patch.u = round6(pose.u); changed = true; }
  if (Math.abs(pose.v - part.v) > eps) { patch.v = round6(pose.v); changed = true; }
  if (Math.abs(pose.y - part.y) > eps) { patch.y = round6(pose.y); changed = true; }
  const curYaw = part.yaw ?? 0;
  if (Math.abs(pose.yaw - curYaw) > eps) { patch.yaw = round6(pose.yaw); changed = true; }
  if (pose.scaleU !== undefined && pose.scaleU !== 1) { patch.scaleU = round6(pose.scaleU); changed = true; }
  return changed ? patch : null;
}

/** 应用补丁：返回新件表（不改原数组/原对象）；未涉及的件原样透传。 */
export function applyContactPatches(parts: readonly AuditPart[], patches: readonly ContactPatch[]): AuditPart[] {
  if (patches.length === 0) return [...parts];
  const byId = new Map(patches.map((p) => [p.partId, p]));
  return parts.map((part) => {
    const patch = byId.get(part.id);
    if (!patch) return part;
    const next: AuditPart = {
      ...part,
      ...(patch.u !== undefined ? { u: patch.u } : {}),
      ...(patch.v !== undefined ? { v: patch.v } : {}),
      ...(patch.y !== undefined ? { y: patch.y } : {}),
      ...(patch.yaw !== undefined ? { yaw: patch.yaw } : {}),
    };
    return next;
  });
}

/** 单模型批量解算：逐轮解算 → 打补丁到工作副本 → 直到无新补丁（幂等不动点）。 */
export function resolveModelContacts(
  model: ContactBatchModel,
  options: ResolveContactsBatchOptions = {},
): ContactModelPatchResult {
  const eps = options.epsMeters ?? 1e-4;
  const maxRounds = Math.max(1, options.maxRounds ?? 3);
  const defaults = options.defaults ?? CONTACT_DEFAULTS;
  let work: AuditPart[] = [...model.parts];
  const patchById = new Map<string, ContactPatch>();
  let unresolvedHosts = 0;
  let undeclared = 0;
  let rounds = 0;

  for (let round = 0; round < maxRounds; round += 1) {
    rounds = round + 1;
    const byId = new Map(work.map((p) => [p.id, p]));
    const pending: AuditPart[] = [];
    for (const p of work) {
      if (!p.contact) { if (round === 0) undeclared += 1; continue; }
      pending.push(p);
    }
    // 阶段序稳定排序（同阶段按 y 升序，便于链式宿主先低后高）
    pending.sort((a, b) => STAGE_ORDER[a.contact!.kind] - STAGE_ORDER[b.contact!.kind] || a.y - b.y || a.id.localeCompare(b.id));

    const lapCounter = new Map<string, number>();
    const nextPatches: ContactPatch[] = [];
    for (const part of pending) {
      const spec = part.contact!;
      if (!spec.hostId) { if (round === 0) unresolvedHosts += 1; continue; }
      const host = byId.get(spec.hostId);
      if (!host) { if (round === 0) unresolvedHosts += 1; continue; }
      let lapIndex: number | undefined;
      if (round === 0 && options.lapIndexOf) lapIndex = options.lapIndexOf(part, model.id);
      if (spec.kind === 'lap' && lapIndex === undefined) {
        const key = `${spec.hostId}|${spec.face}`;
        const idx = lapCounter.get(key) ?? 0;
        lapCounter.set(key, idx + 1);
        lapIndex = idx;
      }
      const ctx: ContactContext = lapIndex === undefined ? {} : { index: lapIndex };
      const pose = resolveContact(
        spec,
        { width: Math.abs(part.w), depth: Math.abs(part.d), height: Math.abs(part.h) },
        hostRectOf(host),
        ctx,
        defaults,
      );
      const delta = poseDelta(part, pose, eps);
      if (delta) {
        nextPatches.push(delta);
        // 同轮内后续件读取已打补丁的工作副本
        const updated: AuditPart = {
          ...part,
          ...(delta.u !== undefined ? { u: delta.u } : {}),
          ...(delta.v !== undefined ? { v: delta.v } : {}),
          ...(delta.y !== undefined ? { y: delta.y } : {}),
          ...(delta.yaw !== undefined ? { yaw: delta.yaw } : {}),
        };
        byId.set(part.id, updated);
        work = work.map((p) => (p.id === part.id ? updated : p));
      }
    }
    if (nextPatches.length === 0) break;
    for (const p of nextPatches) {
      const prev = patchById.get(p.partId);
      patchById.set(p.partId, { ...prev, ...p });
    }
  }

  // 非正交 yaw 修正（独立于宿主）
  for (const part of work) {
    const yaw = part.yaw ?? 0;
    const quarter = Math.PI / 2;
    const snapped = Math.round(yaw / quarter) * quarter;
    if (Math.abs(yaw - snapped) > eps) {
      const prev = patchById.get(part.id) ?? { partId: part.id };
      patchById.set(part.id, { ...prev, yaw: round6(snapped) });
    }
  }

  const patches = [...patchById.values()].sort((a, b) => a.partId.localeCompare(b.partId));
  return { id: model.id, patches, unresolvedHosts, undeclared, rounds };
}

/** 批量解算：对一批模型逐模型产出补丁集（顺序 = 输入顺序）。 */
export function resolveContactsBatch(
  models: readonly ContactBatchModel[],
  options: ResolveContactsBatchOptions = {},
): ContactModelPatchResult[] {
  return models.map((model) => resolveModelContacts(model, options));
}