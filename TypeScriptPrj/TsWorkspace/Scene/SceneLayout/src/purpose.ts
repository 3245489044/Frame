/**
 * 房间用途（purpose）：把"这间房是干什么的"提升为独立的绑定维度。
 *
 * 与 contentPrograms 的分工：
 * - `programs.ts` 只分配**内容预算**（loot / spawn / densityScale 的覆盖区间），框架不解释语义；
 * - 本模块分配**用途身份**：领域词汇、空间节奏骨架、配套家族、禁止域、角色亲和。
 *   用途是"房间读起来像什么"的真值；选件、骨架、表皮（产品侧）都从这个身份取约束。
 *
 * 边界（与既有框架一致）：
 * - 纯数据 + 纯函数：不碰几何、不碰落位、不碰 RNG 之外的状态；
 * - 语义留在产品：框架只认识 id / 域 / 家族键这些字符串，不认识"医务室""车间"；
 * - 缺省零漂移：不配 `purposes` 时，分配、选件、骨架行为与基线逐位一致。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import type { LayoutRole } from "./config.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";

/** 资产在某用途下的内容层级：主角 / 常配 / 点缀 / 禁入。 */
export type PurposeCast = "primary" | "companion" | "accent" | "forbidden";

/**
 * 用途分层权重梯度：主角优先、配套次之、跨域点缀降权但不为 0；
 * 禁入域直接 0 权（选件池过滤，不抛出硬错误——目录配置允许跨域点缀，禁止域才归零）。
 */
export const PURPOSE_CAST_WEIGHT: Readonly<Record<PurposeCast, number>> = {
  primary: 3,
  companion: 1.6,
  accent: 0.6,
  forbidden: 0,
};

/** 用途规格：一条"房间身份"声明。所有字段除 id 外都是覆盖项，不写即沿用全局缺省。 */
export interface PurposeSpec {
  /** 稳定 id；同时作为 `LayoutRoom.purposeId` 与选件/骨架亲和的键。 */
  readonly id: string;
  /** 展示名（日志/诊断用，不参与排布）。 */
  readonly label?: string;
  /** 一级语义域（如 military / logistics / municipal）；框架不解释取值，只做同域亲和。 */
  readonly domain?: string;
  /** 抽选权重；缺省 1。 */
  readonly weight?: number;
  /** 只分配给这些房间角色；缺省不限。 */
  readonly roles?: readonly LayoutRole[];
  /**
   * 配合 `roles`：声明了 roles 的用途若设 `exclusive`，这些角色的房间**只能**用它。
   * 与 ContentProgramSpec.exclusive 同口径：`roles` 只是允许范围，exclusive 才是硬钉死。
   */
  readonly exclusive?: boolean;
  /** 偏好的骨架 id；缺省不限。骨架选型在此集合内加权命中。 */
  readonly archetypes?: readonly string[];
  /** 同用途内允许共现的家族键（companion 族）。 */
  readonly companions?: readonly string[];
  /** 与本用途互斥的域；这些域的资产在本房降为 forbidden 权重。 */
  readonly forbiddenDomains?: readonly string[];
  /** 与本用途配套成对的用途 id：相邻房间按此表继承/互补，缺省不做相邻约束。 */
  readonly pairedWith?: readonly string[];
  /** 角色亲和倍率：缺省 1，越高越适配该角色；与 `roles` 允许范围叠加。 */
  readonly roleAffinity?: Readonly<Record<LayoutRole, number>>;
  /** 材质/做旧倾向标签，原样交给产品侧变体与 aging 层，框架不解释。 */
  readonly tone?: string;
  /** 同一种用途两次出现的最小间隔（按房间序号）；默认 0 = 不限。 */
  readonly minSeparation?: number;
}

/** 归一化后的用途规格（必填项补齐默认值，便于分配与校验复用）。 */
export interface NormalizedPurpose {
  readonly id: string;
  readonly label?: string;
  readonly domain?: string;
  readonly weight: number;
  readonly roles?: readonly LayoutRole[];
  readonly exclusive?: boolean;
  readonly archetypes: readonly string[];
  readonly companions: readonly string[];
  readonly forbiddenDomains: readonly string[];
  readonly pairedWith: readonly string[];
  readonly roleAffinity: Readonly<Record<LayoutRole, number>>;
  readonly tone?: string;
  readonly minSeparation: number;
}

/** 角色亲和倍率缺省：所有角色一视同仁。 */
const DEFAULT_AFFINITY = 1;

/** 归一化用途规格：默认值集中在这里，分配侧不再判空。 */
export function normalizePurpose(spec: PurposeSpec): NormalizedPurpose {
  return {
    id: spec.id,
    ...(spec.label ? { label: spec.label } : {}),
    ...(spec.domain ? { domain: spec.domain } : {}),
    weight: spec.weight ?? 1,
    ...(spec.roles ? { roles: spec.roles } : {}),
    ...(spec.exclusive ? { exclusive: true } : {}),
    archetypes: spec.archetypes ?? [],
    companions: spec.companions ?? [],
    forbiddenDomains: spec.forbiddenDomains ?? [],
    pairedWith: spec.pairedWith ?? [],
    roleAffinity: spec.roleAffinity ?? {},
    ...(spec.tone ? { tone: spec.tone } : {}),
    minSeparation: spec.minSeparation ?? 0,
  };
}

/** 用途校验：id 非空且唯一、权重为正、间隔为非负整数、exclusive 必须带 roles。 */
export function validatePurposes(purposes: readonly NormalizedPurpose[]): Diagnostic[] {
  const bag = new DiagnosticBag();
  const ids = new Set<string>();

  for (const purpose of purposes) {
    const path = `purposes.${purpose.id}`;
    if (!purpose.id || ids.has(purpose.id)) {
      bag.error(LayoutDiagnosticCode.ConfigPurposeInvalid, `用途 id 为空或重复：${purpose.id || "(空)"}`, { path });
      continue;
    }
    ids.add(purpose.id);
    if (!(purpose.weight > 0) || !Number.isFinite(purpose.weight)) {
      bag.error(LayoutDiagnosticCode.ConfigPurposeInvalid, `用途 ${purpose.id} 的 weight 必须 > 0`, { path });
    }
    if (!Number.isInteger(purpose.minSeparation) || purpose.minSeparation < 0) {
      bag.error(LayoutDiagnosticCode.ConfigPurposeInvalid, `用途 ${purpose.id} 的 minSeparation 必须是非负整数`, { path });
    }
    if (purpose.exclusive && (!purpose.roles || purpose.roles.length === 0)) {
      bag.error(LayoutDiagnosticCode.ConfigPurposeInvalid, `用途 ${purpose.id} 声明了 exclusive 但没有 roles`, { path });
    }
    for (const [role, affinity] of Object.entries(purpose.roleAffinity)) {
      if (!(affinity >= 0)) {
        bag.error(
          LayoutDiagnosticCode.ConfigPurposeInvalid,
          `用途 ${purpose.id} 的 roleAffinity.${role} 必须 ≥ 0`,
          { path: `roleAffinity.${role}` },
        );
      }
    }
  }

  return bag.toArray();
}

/** 用途对某角色的亲和倍率：未声明缺省 1；角色不在表里也返回 1。 */
export function purposeRoleAffinity(purpose: NormalizedPurpose, role: LayoutRole): number {
  return purpose.roleAffinity[role] ?? DEFAULT_AFFINITY;
}

/**
 * 用途候选池过滤：角色允许范围 + exclusive 硬钉死 + 间隔约束。
 * 返回命中的候选；调用方再按权重 × 亲和倍率抽样。
 */
export function purposesForRole(
  purposes: readonly NormalizedPurpose[],
  role: LayoutRole,
  lastUsedAt: ReadonlyMap<string, number>,
  roomIndex: number,
): readonly NormalizedPurpose[] {
  const allowed = purposes.filter((purpose) => !purpose.roles || purpose.roles.includes(role));
  // exclusive 命中本角色时，该角色只能用 exclusive 用途。
  const claimed = allowed.filter((purpose) => purpose.exclusive && purpose.roles?.includes(role));
  const pool = claimed.length > 0 ? claimed : allowed;
  return pool.filter((purpose) => {
    const last = lastUsedAt.get(purpose.id);
    return last === undefined || roomIndex - last >= purpose.minSeparation;
  });
}

/** 用途分层对应的选件权重倍率。 */
export function purposeCastWeight(cast: PurposeCast): number {
  return PURPOSE_CAST_WEIGHT[cast];
}

/**
 * 判定资产相对用途的层级。
 *
 * 口径：
 * - `forbidden`：资产域命中用途禁止域（或资产被显式标记为该用途禁入）；
 * - `companion`：资产家族键命中用途 companion 清单；
 * - `primary`：资产与用途同域；
 * - `accent`：其余（跨域点缀）。
 *
 * 资产家族键由产品侧在 `AssetSpec.family` 上声明；框架只做查表，不反推。
 */
export function castAgainstPurpose(
  asset: { readonly domain?: string; readonly family?: string },
  purpose: NormalizedPurpose,
): PurposeCast {
  if (asset.domain && purpose.forbiddenDomains.includes(asset.domain)) return "forbidden";
  if (asset.family && purpose.companions.includes(asset.family)) return "companion";
  if (asset.domain && purpose.domain && asset.domain === purpose.domain) return "primary";
  return "accent";
}
