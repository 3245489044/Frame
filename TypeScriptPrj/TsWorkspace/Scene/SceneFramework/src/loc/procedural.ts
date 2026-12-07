/**
 * 过程化 LocProvider：按规则生成落点（线段、序列、散布、自定义）。
 *
 * 只依赖 seed 与输入，不读全局随机；同一 (loc, ctx) 结果确定。
 * 未配置规则的 loc 返回 ok=false 并诊断，交由 CompositeLocProvider 继续尝试。
 */

import { type Diagnostic, DiagnosticBag, DiagnosticCode } from "../diagnostics.js";
import { type Mat4, mat4Compose } from "../math/mat4.js";
import { quatFromEuler } from "../math/quat.js";
import { type Vec3, type Vec3Input, toVec3, vec3 } from "../math/vec3.js";
import { type Rng, createRng, hashSeed } from "../procedural/rng.js";
import type { LocContext, LocProvider, LocResolution, ResolvedPlacement } from "./provider.js";

export interface LineLocRule {
  type: "line";
  from: Vec3Input;
  to: Vec3Input;
  /** 显式数量；缺省按 spacing 计算。 */
  count?: number;
  spacing?: number;
  /** true 时第 i 个点位于 (i+0.5)/count（面板中心），否则均匀分布在两端。 */
  centered?: boolean;
  /** 固定朝向；'along' 表示沿线段方向。 */
  yaw?: number | "along";
  params?: (index: number, t: number) => Record<string, unknown>;
  tags?: readonly string[];
}

export interface SeriesLocRule {
  type: "series";
  origin: Vec3Input;
  step: Vec3Input;
  count: number;
  yaw?: number;
  params?: (index: number) => Record<string, unknown>;
  tags?: readonly string[];
}

export interface ScatterLocRule {
  type: "scatter";
  count: number;
  min: readonly [number, number];
  max: readonly [number, number];
  y?: number;
  yaw?: readonly [number, number];
  params?: (index: number, random: Rng) => Record<string, unknown>;
  tags?: readonly string[];
}

export interface CustomLocRule {
  type: "custom";
  count: number;
  place?: (
    index: number,
    ctx: LocContext,
  ) => {
    position: Vec3;
    yaw?: number;
    params?: Record<string, unknown>;
    tags?: readonly string[];
  } | null;
}

export type ProceduralLocRule = LineLocRule | SeriesLocRule | ScatterLocRule | CustomLocRule;

export type ProceduralRuleSet = Readonly<Record<string, ProceduralLocRule>>;

export class ProceduralLocProvider implements LocProvider {
  constructor(private readonly rules: ProceduralRuleSet) {}

  resolve(loc: string, ctx: LocContext = {}): LocResolution {
    const rule = this.rules[loc];
    if (!rule) {
      const bag = new DiagnosticBag();
      bag.error(DiagnosticCode.LocUnresolved, `过程化 provider 没有 loc 规则: ${loc}`, {
        loc,
        path: `rules.${loc}`,
      });
      return { ok: false, loc, placements: [], diagnostics: bag.toArray() };
    }

    const placements = this.generate(loc, rule, ctx);
    const bag = new DiagnosticBag();
    if (placements.length === 0) {
      bag.error(DiagnosticCode.LocNoPlacements, `过程化规则没有产出落点: ${loc}`, { loc });
    }
    return {
      ok: placements.length > 0,
      loc,
      placements,
      diagnostics: bag.toArray(),
    };
  }

  private generate(loc: string, rule: ProceduralLocRule, ctx: LocContext): ResolvedPlacement[] {
    switch (rule.type) {
      case "line":
        return generateLine(loc, rule);
      case "series":
        return generateSeries(loc, rule);
      case "scatter":
        return generateScatter(loc, rule, ctx);
      case "custom":
        return generateCustom(loc, rule, ctx);
      default:
        return [];
    }
  }
}

/** 依次尝试多个 provider，第一个成功的结果即为最终结果。 */
export class CompositeLocProvider implements LocProvider {
  constructor(private readonly providers: readonly LocProvider[]) {}

  resolve(loc: string, ctx: LocContext = {}): LocResolution {
    const diagnostics: Diagnostic[] = [];
    for (const provider of this.providers) {
      const resolution = provider.resolve(loc, ctx);
      if (resolution.ok) return resolution;
      diagnostics.push(...resolution.diagnostics);
    }
    return { ok: false, loc, placements: [], diagnostics };
  }
}

function makePlacement(
  loc: string,
  id: string,
  position: Vec3,
  yaw: number,
  params: Record<string, unknown>,
  tags: readonly string[],
): ResolvedPlacement {
  const matrix: Mat4 = mat4Compose(position, quatFromEuler({ x: 0, y: yaw, z: 0 }), vec3(1, 1, 1));
  return { id, loc, matrix, params, tags };
}

function generateLine(loc: string, rule: LineLocRule): ResolvedPlacement[] {
  const from = toVec3(rule.from);
  const to = toVec3(rule.to);
  const dx = to.x - from.x;
  const dz = to.z - from.z;
  const length = Math.hypot(dx, dz);
  const spacing = rule.spacing && rule.spacing > 0 ? rule.spacing : 1;
  const baseCount = Math.max(1, Math.round(length / spacing));
  // 非居中时两端都放点，因此比区间数多一个。
  const count = rule.count ?? (rule.centered ? baseCount : baseCount + 1);
  const yaw = rule.yaw === "along" ? -Math.atan2(dz, dx) : (rule.yaw ?? 0);

  const placements: ResolvedPlacement[] = [];
  for (let index = 0; index < count; index++) {
    const t = rule.centered ? (index + 0.5) / count : count === 1 ? 0 : index / (count - 1);
    placements.push(
      makePlacement(
        loc,
        `${loc}#${index}`,
        { x: from.x + dx * t, y: from.y + (to.y - from.y) * t, z: from.z + dz * t },
        yaw,
        rule.params?.(index, t) ?? {},
        rule.tags ?? [],
      ),
    );
  }
  return placements;
}

function generateSeries(loc: string, rule: SeriesLocRule): ResolvedPlacement[] {
  const origin = toVec3(rule.origin);
  const step = toVec3(rule.step);
  const placements: ResolvedPlacement[] = [];
  for (let index = 0; index < rule.count; index++) {
    placements.push(
      makePlacement(
        loc,
        `${loc}#${index}`,
        { x: origin.x + step.x * index, y: origin.y + step.y * index, z: origin.z + step.z * index },
        rule.yaw ?? 0,
        rule.params?.(index) ?? {},
        rule.tags ?? [],
      ),
    );
  }
  return placements;
}

function generateScatter(loc: string, rule: ScatterLocRule, ctx: LocContext): ResolvedPlacement[] {
  const random = createRng(hashSeed(ctx.seed ?? 0, loc, "scatter"));
  const placements: ResolvedPlacement[] = [];
  for (let index = 0; index < rule.count; index++) {
    const x = random.float(rule.min[0], rule.max[0]);
    const z = random.float(rule.min[1], rule.max[1]);
    const yaw = rule.yaw ? random.float(rule.yaw[0], rule.yaw[1]) : 0;
    placements.push(
      makePlacement(
        loc,
        `${loc}#${index}`,
        { x, y: rule.y ?? 0, z },
        yaw,
        rule.params?.(index, random) ?? {},
        rule.tags ?? [],
      ),
    );
  }
  return placements;
}

function generateCustom(loc: string, rule: CustomLocRule, ctx: LocContext): ResolvedPlacement[] {
  const place = rule.place;
  if (!place) return [];
  const placements: ResolvedPlacement[] = [];
  for (let index = 0; index < rule.count; index++) {
    const placed = place(index, ctx);
    if (!placed) continue;
    placements.push(
      makePlacement(
        loc,
        `${loc}#${index}`,
        placed.position,
        placed.yaw ?? 0,
        placed.params ?? {},
        placed.tags ?? [],
      ),
    );
  }
  return placements;
}
