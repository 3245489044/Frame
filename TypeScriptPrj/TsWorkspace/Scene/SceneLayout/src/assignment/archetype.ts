/**
 * 房间骨架（archetype）：描述“这间房的空间是什么形状”，不描述具体模型。
 *
 * 槽位只声明三件事：需要什么类别（class）、偏好哪种空间关系（affinity）、放多少件。
 * 具体填哪个模型由资产目录按权重抽——所以新增模型只要声明自己的 class，
 * 就会自动出现在 canyon / perimeter / pile 这些骨架上，不需要改骨架代码。
 */

import type { Rng } from "scene-framework";
import { DiagnosticBag, type Diagnostic } from "scene-framework";

import type { PropAffinity, NormalizedAssetSpec } from "./assets.js";
import type { LayoutRole } from "../config.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import { areaSlotCount } from "./density.js";
import type { RandomEnvelope } from "./formation.js";
import type { ThemeSpec } from "./theme.js";
import type { CountRange } from "../types.js";

/** 槽位没写 affinity 时，退到“散落”。 */
const PROP_AFFINITY_FALLBACK: PropAffinity = "scatter";

/** 槽位在用途内的角色分区：主角位 / 配套位 / 点缀位；缺省由选件分层兜底。 */
export type SlotRole = "primary" | "companion" | "accent";

/** 一个槽位：一类空间需求。 */
export interface ArchetypeSlotSpec {
  /** 槽位类别，与 AssetSpec.classes 对齐。 */
  readonly class: string;
  /** 偏好；缺省由被选中资产自己的 affinity 决定。 */
  readonly affinity?: PropAffinity;
  /** 每 100 m² 的件数（与 count 二选一，count 优先）。 */
  readonly per100m2?: number;
  /** 绝对件数区间。 */
  readonly count?: CountRange;
  /** 同组的槽位互相靠近，用来形成"簇/排/巷"。 */
  readonly group?: string;
  /** 先放的槽位优先级高；缺省按 per100m2 换算后的件数降序。 */
  readonly priority?: number;
  /** line 类槽位的排列轴；auto 表示顺着房间长边。 */
  readonly axis?: "auto" | "x" | "z";
  /** 该槽位不占超过房间覆盖率预算的这个比例（可选）。 */
  readonly maxShare?: number;
  /** 单件姿态随机包络；缺省即为 0，落位与改造前一致。 */
  readonly random?: RandomEnvelope;
  /** 槽位角色分区：决定选件时优先取用途的哪一层；缺省不限。 */
  readonly slotRole?: SlotRole;
  /** 只在这些用途下启用本槽位；缺省不限。与用途 `id` 对齐，框架不解释取值。 */
  readonly purposes?: readonly string[];
}

export interface RoomArchetype {
  readonly id: string;
  readonly weight?: number;
  readonly roles?: readonly LayoutRole[];
  /** 适用面积（m²）；缺省不限。 */
  readonly area?: { readonly min?: number; readonly max?: number };
  /** 适用主题域；缺省表示不挑主题。声明后与房间主题不符的骨架降权。 */
  readonly themes?: readonly string[];
  /** 房间内物件占地覆盖率上限（0..1），默认 0.42。 */
  readonly maxCoverage?: number;
  /** 中心留空半径（米），用于庭院/集结点。 */
  readonly keepCenter?: number;
  readonly slots: readonly ArchetypeSlotSpec[];
}

export const DEFAULT_MAX_COVERAGE = 0.42;

/**
 * 通用骨架词表：只表达空间节奏。任何声明了对应 class 的模型都能被这些骨架使用。
 * - spread：沿墙若干大体量 + 散落杂物（最通用的“堆场”）
 * - canyon：沿房间长轴排两条线，形成巷道
 * - perimeter：一圈低矮掩体 + 2–4 个角落大体量
 * - pile：中央一簇 + 周围散件
 * - sparse：几乎空的房间（入口/撤离/支线尽头，保证留白节奏）
 */
export const DEFAULT_ARCHETYPES: readonly RoomArchetype[] = [
  {
    id: "spread",
    weight: 3,
    maxCoverage: 0.4,
    slots: [
      { class: "cover.mass", affinity: "wall", per100m2: 0.55 },
      { class: "prop.decor", affinity: "scatter", per100m2: 1.6 },
    ],
  },
  {
    id: "canyon",
    weight: 2,
    roles: ["main", "branch", "exit"],
    area: { min: 150 },
    maxCoverage: 0.46,
    slots: [
      { class: "cover.mass", affinity: "line", group: "canyon.mass", per100m2: 1.05, axis: "auto", priority: 2 },
      { class: "cover.low", affinity: "line", group: "canyon.low", per100m2: 0.45, axis: "auto", priority: 1 },
      { class: "prop.decor", affinity: "cluster", per100m2: 1.1 },
    ],
  },
  {
    id: "perimeter",
    weight: 2,
    maxCoverage: 0.38,
    slots: [
      { class: "cover.low", affinity: "wall", per100m2: 1.1 },
      { class: "cover.mass", affinity: "corner", count: { min: 1, max: 3 }, priority: 3 },
      { class: "prop.decor", affinity: "scatter", per100m2: 1.2 },
    ],
  },
  {
    id: "pile",
    weight: 2,
    roles: ["main", "branch"],
    area: { min: 180 },
    maxCoverage: 0.44,
    keepCenter: 1.5,
    slots: [
      { class: "cover.mass", affinity: "cluster", group: "pile", per100m2: 0.9, priority: 2 },
      { class: "prop.decor", affinity: "cluster", group: "pile", per100m2: 1.2 },
      { class: "prop.tall", affinity: "wall", per100m2: 0.3 },
    ],
  },
  {
    id: "sparse",
    weight: 2,
    maxCoverage: 0.2,
    slots: [
      { class: "cover.mass", affinity: "corner", count: { min: 0, max: 1 } },
      { class: "prop.decor", affinity: "scatter", per100m2: 0.7 },
    ],
  },
];

export function archetypeFits(archetype: RoomArchetype, role: LayoutRole, area: number): boolean {
  if (archetype.roles && !archetype.roles.includes(role)) return false;
  if (archetype.area?.min !== undefined && area < archetype.area.min) return false;
  if (archetype.area?.max !== undefined && area > archetype.area.max) return false;
  return true;
}

/** 骨架校验：槽位必须声明类别，密度/件数至少要有一个。 */
export function validateArchetypes(archetypes: readonly RoomArchetype[]): Diagnostic[] {
  const bag = new DiagnosticBag();
  if (archetypes.length === 0) {
    bag.warning(LayoutDiagnosticCode.ConfigArchetypeInvalid, "archetypes 为空：自动排布不会产出物件", {
      path: "archetypes",
    });
    return bag.toArray();
  }
  const ids = new Set<string>();
  for (const archetype of archetypes) {
    const path = `archetypes.${archetype.id}`;
    if (!archetype.id || ids.has(archetype.id)) {
      bag.error(LayoutDiagnosticCode.ConfigArchetypeInvalid, `骨架 id 为空或重复：${archetype.id}`, { path });
      continue;
    }
    ids.add(archetype.id);
    if (archetype.maxCoverage !== undefined && (archetype.maxCoverage <= 0 || archetype.maxCoverage > 1)) {
      bag.error(LayoutDiagnosticCode.ConfigArchetypeInvalid, `骨架 ${archetype.id} 的 maxCoverage 必须落在 (0, 1]`, {
        path,
      });
    }
    for (const slot of archetype.slots) {
      if (!slot.class) {
        bag.error(LayoutDiagnosticCode.ConfigArchetypeInvalid, `骨架 ${archetype.id} 有槽位缺少 class`, { path });
      }
      if (slot.slotRole && !["primary", "companion", "accent"].includes(slot.slotRole)) {
        bag.error(
          LayoutDiagnosticCode.ConfigArchetypeInvalid,
          `骨架 ${archetype.id} 槽位 ${slot.class} 的 slotRole 必须是 primary/companion/accent`,
          { path },
        );
      }
      if (slot.count) {
        if (!Number.isInteger(slot.count.min) || !Number.isInteger(slot.count.max) || slot.count.min < 0 || slot.count.max < slot.count.min) {
          bag.error(
            LayoutDiagnosticCode.ConfigArchetypeInvalid,
            `骨架 ${archetype.id} 的槽位 ${slot.class} count 必须是非负整数区间`,
            { path },
          );
        }
      } else if (!(slot.per100m2 !== undefined && slot.per100m2 > 0)) {
        bag.error(
          LayoutDiagnosticCode.ConfigArchetypeInvalid,
          `骨架 ${archetype.id} 的槽位 ${slot.class} 需要 count 或 per100m2`,
          { path },
        );
      }
    }
  }
  return bag.toArray();
}

/** 骨架与房间主题的亲和系数：未声明主题不限；命中主题加权，不符降权。 */
function archetypeThemeFactor(archetype: RoomArchetype, theme: ThemeSpec): number {
  if (!archetype.themes) return 1;
  return archetype.themes.includes(theme.id) ? 1.5 : 0.5;
}

/** 骨架与用途的亲和系数：未声明用途偏好不限；命中用途加权，不符降权。 */
function archetypePurposeFactor(
  archetype: RoomArchetype,
  purpose?: { readonly archetypes?: readonly string[] } | null,
): number {
  const preferred = purpose?.archetypes;
  if (!preferred || preferred.length === 0) return 1;
  return preferred.includes(archetype.id) ? 1.5 : 0.5;
}

/** 按角色与面积过滤后按权重（含主题/用途亲和）抽；没有可用骨架返回 null（房间就保持空）。 */
export function pickArchetype(
  archetypes: readonly RoomArchetype[],
  role: LayoutRole,
  area: number,
  rng: Rng,
  theme?: ThemeSpec | null,
  purpose?: { readonly archetypes?: readonly string[] } | null,
): RoomArchetype | null {
  const pool = archetypes.filter((archetype) => archetypeFits(archetype, role, area) && archetype.slots.length > 0);
  if (pool.length === 0) return null;
  const scored = pool.map((archetype) => ({
    archetype,
    score:
      Math.max(0, archetype.weight ?? 1) *
      (theme ? archetypeThemeFactor(archetype, theme) : 1) *
      archetypePurposeFactor(archetype, purpose),
  }));
  const total = scored.reduce((sum, entry) => sum + entry.score, 0);
  if (total <= 0) return pool[rng.int(0, pool.length - 1)];
  let cursor = rng.next() * total;
  for (const entry of scored) {
    cursor -= entry.score;
    if (cursor <= 0) return entry.archetype;
  }
  return scored[scored.length - 1].archetype;
}

export interface ResolvedSlot {
  readonly slot: ArchetypeSlotSpec;
  readonly count: number;
  readonly affinity: PropAffinity;
  /** 该槽位只允许的材质：decor=可穿行小装饰，solid=实体掩体，undefined=不限。 */
  readonly material?: 'decor' | 'solid';
  /** 槽位声明的单件姿态包络（缺省为 0）。 */
  readonly random?: RandomEnvelope;
  /** 槽位角色分区；缺省不限。 */
  readonly slotRole?: SlotRole;
}

/**
 * 槽位 → 实际件数：count 优先，否则按面积密度公式 `ρ · A_eff · R(role) · S` 折算。
 * 模型无关分流：同一类别下，可穿行资产（solid:false）走 decorDensityScale，
 * 实体掩体走 densityScale；两类候选各自按倍率折算件数，混装槽位互不放大。
 */
export function resolveSlots(
  archetype: RoomArchetype,
  area: number,
  densityScale: number,
  rng: Rng,
  decorDensityScale = densityScale,
  assets: readonly NormalizedAssetSpec[] = [],
  role: LayoutRole = "main",
  /** 房间用途 id：用于过滤 `purposes` 限定的槽位；缺省不过滤。 */
  purposeId?: string,
): ResolvedSlot[] {
  const slots: ResolvedSlot[] = [];
  for (const slot of archetype.slots) {
    // 用途定向槽位：只在匹配用途下启用；未声明 purposes 的槽位始终保留。
    if (slot.purposes && purposeId && !slot.purposes.includes(purposeId)) continue;
    const candidates = assets.filter((asset) => asset.classes.includes(slot.class));
    const decorCandidates = candidates.filter((asset) => !asset.solid);
    const solidCandidates = candidates.filter((asset) => asset.solid);

    const pushSlot = (count: number, pool: readonly NormalizedAssetSpec[], material?: 'decor' | 'solid'): void => {
      if (count <= 0 || pool.length === 0) return;
      slots.push({
        slot,
        count,
        affinity: slot.affinity ?? PROP_AFFINITY_FALLBACK,
        material,
        random: slot.random,
        ...(slot.slotRole ? { slotRole: slot.slotRole } : {}),
      });
    };

    if (slot.count) {
      // 绝对件数区间不按材质拆分：实体与装饰共用同一节奏。
      pushSlot(rng.int(slot.count.min, slot.count.max), candidates);
      continue;
    }

    pushSlot(areaSlotCount(slot.per100m2, area, role, densityScale), solidCandidates, 'solid');
    pushSlot(areaSlotCount(slot.per100m2, area, role, decorDensityScale), decorCandidates, 'decor');
  }
  // 主角槽位先落位建立组锚点，配套/点缀随后围绕它成组；再按声明 priority / 件数降序。
  const ROLE_ORDER: Readonly<Record<SlotRole, number>> = { primary: 2, companion: 1, accent: 0 };
  slots.sort((a, b) => {
    const roleA = ROLE_ORDER[a.slot.slotRole ?? "companion"];
    const roleB = ROLE_ORDER[b.slot.slotRole ?? "companion"];
    if (roleB !== roleA) return roleB - roleA;
    const priorityA = a.slot.priority ?? a.count;
    const priorityB = b.slot.priority ?? b.count;
    return priorityB - priorityA;
  });
  return slots;
}
