/**
 * 支撑关系纯函数（装配内核 D1，唯一真源）。
 *
 * 只回答两件几何上是否形成承托：上方件底面落在下方件顶面、水平投影达到最小重叠面积，
 * 即视为有支撑。不读件册、不记账、不判观感；挑檐 / 挂墙等豁免由调用方在标记里给出，
 * 本模块不押词根。
 *
 * 近似口径：件以 90° 摆放为主，用 AABB 投影重叠；旋转件 AABB 只会偏大、不会漏判。
 * 结论读作「有没有可解释的支撑」，不是精确接触分析。
 */

/** 参与支撑判定的几何盒（与审计件结构子集对齐）。 */
export interface SupportBox {
  readonly id: string;
  readonly role: string;
  /** 世界坐标中心（x / z）与 AABB 占地（w / d，米）。 */
  readonly x: number;
  readonly z: number;
  readonly w: number;
  readonly d: number;
  /** 底面标高 y 与件高 h（米）。 */
  readonly y: number;
  readonly h: number;
  /** 挂墙件：支撑由宿主墙给出，不参与悬空判定。 */
  readonly attached?: boolean;
  /** 挑檐件：水平投影可不压在墙体正上方，不按下方无重叠件判悬空。 */
  readonly cantilever?: boolean;
  /** 基面（地面 / 台基）标高；无下方件时，到基面的距离作为兜底净空。缺省 0。 */
  readonly groundY?: number;
  /**
   * 组合楼板组 id：同一块楼板被矩形分解为多块铺板件时，它们共同构成一张连续板。
   * 板面只要任一铺板落在下方承托（墙 / 柱 / 梁）上，整张板视为受承托；无任何承托仍判悬空。
   */
  readonly slabGroup?: string;
}

/** 支撑判定阈值（由 limits 真源注入，模块不另写常数）。 */
export interface SupportLimits {
  /** 可接受的底面-顶面净空（米）：小于半个墙缝即视为贴实。 */
  readonly gapTolerance: number;
  /** 标高比较容差（米），避免浮点误判。 */
  readonly epsilon: number;
  /** 水平投影最小重叠面积（m²）：低于此值不算压在上方。 */
  readonly minOverlapArea: number;
}

/** 两盒在 XZ 平面的投影重叠面积（m²）；不重叠返回 0。 */
export function overlapAreaXZ(
  a: Pick<SupportBox, 'x' | 'z' | 'w' | 'd'>,
  b: Pick<SupportBox, 'x' | 'z' | 'w' | 'd'>,
): number {
  const overlapX = Math.min(a.x + a.w / 2, b.x + b.w / 2) - Math.max(a.x - a.w / 2, b.x - b.w / 2);
  const overlapZ = Math.min(a.z + a.d / 2, b.z + b.d / 2) - Math.max(a.z - a.d / 2, b.z - b.d / 2);
  if (overlapX <= 0 || overlapZ <= 0) return 0;
  return overlapX * overlapZ;
}

/**
 * 找一件的全部支撑件：起点严格低于本件、水平投影达到最小重叠面积。
 * 返回支持者 id 列表与到最近支撑面的竖直净空（米；0 = 贴实或搭接）。
 *
 * 为什么按起点而不是"顶面不高于底面"：墙面/楼板/梁柱的实际搭接是嵌入式的——
 * 楼板按框架台阶 `DECK_Y` 落位后顶面高出楼面基准 6cm，上层墙底嵌在楼板顶面内；
 * 用 `top <= part.y` 会把真实承托判成悬空。要求 `other.y < part.y - epsilon`
 * 保证同标高件不能互相"支撑"，同时保留下方件的既有承托（含 5–20mm 接缝搭接）。
 */
export function supportersOf(
  part: SupportBox,
  others: readonly SupportBox[],
  limits: SupportLimits,
): { readonly supporters: readonly string[]; readonly gap: number } {
  const supporters: string[] = [];
  // 兜底净空：到基面（地面 / 台基）的距离；下方有支撑面时再被压小。
  let gap = Math.max(0, part.y - (part.groundY ?? 0));
  for (const other of others) {
    if (other.id === part.id) continue;
    if (other.y >= part.y - limits.epsilon) continue;
    const top = other.y + other.h;
    if (overlapAreaXZ(part, other) < limits.minOverlapArea) continue;
    supporters.push(other.id);
    gap = Math.min(gap, Math.max(0, part.y - top));
  }
  return { supporters, gap };
}

/** 豁免类别：挑檐 / 挂墙不进悬空判定。 */
export type SupportExempt = 'cantilever' | 'attached' | null;

/** 一件是否被豁免支撑判定（挑檐件或挂墙件）。 */
export function exemptOf(part: SupportBox): SupportExempt {
  if (part.cantilever) return 'cantilever';
  if (part.attached) return 'attached';
  return null;
}

/** 一条支撑判定问题：未豁免且净空超容差即悬空。 */
export interface SupportIssue {
  readonly id: string;
  readonly role: string;
  /** 到最近支撑面的竖直净空（米）。 */
  readonly gap: number;
  readonly supporters: readonly string[];
  readonly exempt: SupportExempt;
  /** 是否判悬空：未豁免且 gap > 容差 + 容差 epsilon。 */
  readonly floating: boolean;
  /** 是否通过同组组合楼板的边缘承托获得支撑（诊断用）。 */
  readonly composite?: boolean;
}

/**
 * 整栋支撑报告：逐件找支持者并判悬空。
 * 纯函数，输入件表，输出每件的支撑问题；承重件是否计入悬空由消费方按角色再过滤。
 */
export function supportReport(parts: readonly SupportBox[], limits: SupportLimits): readonly SupportIssue[] {
  const issues: SupportIssue[] = parts.map((part) => {
    const { supporters, gap } = supportersOf(part, parts, limits);
    const exempt = exemptOf(part);
    const floating = exempt === null && gap > limits.gapTolerance + limits.epsilon;
    return { id: part.id, role: part.role, gap, supporters, exempt, floating };
  });
  // 组合楼板：矩形分解后的各铺板块共同构成一张连续结构板，边缘由墙/柱/梁承托即整板受承托；
  // 只有同 `slabGroup` 的 deck 件参与，且组内必须至少有一块直接承托（gap 在容差内），
  // 否则整组仍按逐块真实净空判悬空，不放宽真正的悬空检测。
  const groups = new Map<string, number[]>();
  for (let i = 0; i < parts.length; i += 1) {
    const group = parts[i]!.slabGroup;
    if (!group || parts[i]!.role !== 'deck') continue;
    const list = groups.get(group) ?? [];
    list.push(i);
    groups.set(group, list);
  }
  const tolerance = limits.gapTolerance + limits.epsilon;
  for (const [group, indices] of groups) {
    if (indices.length <= 1) continue;
    const supported = indices.filter((index) => {
      const issue = issues[index]!;
      return issue.exempt === null && issue.supporters.length > 0 && issue.gap <= tolerance;
    });
    if (supported.length === 0) continue;
    const supporters = [...new Set(supported.flatMap((index) => issues[index]!.supporters))];
    const minGap = Math.min(...supported.map((index) => issues[index]!.gap));
    for (const index of indices) {
      const issue = issues[index]!;
      if (issue.exempt !== null) continue;
      if (issue.gap <= tolerance) continue;
      issues[index] = {
        ...issue,
        gap: minGap,
        supporters: supporters.length > 0 ? supporters : issue.supporters,
        floating: false,
        composite: true,
      };
    }
    void group;
  }
  return issues;
}

/** 多组（按栋 / 按体）支撑读数汇总口径与计数器。 */
export interface SupportSummary {
  readonly unsupported: number;
  readonly floating: number;
  readonly supportGapMax: number;
  readonly groundGapMax: number;
  readonly overTolerance: number;
}

export interface SupportSummaryOptions {
  /** 超容差计数门槛（米，默认 0.03）；与 `limits.epsilon` 叠加。 */
  readonly overToleranceFloor?: number;
}

/**
 * 汇总一组或多组件的支撑判定读数（纯函数）。
 *
 * 与逐组手写循环等价：未豁免且无支持者记 unsupported；未豁免问题计入最大间隙；
 * `gap > floor + epsilon` 记 overTolerance；`floating` 计数取报告原值；地面间隙取件自身 y 与 groundY 之差。
 */
export function summarizeSupportReadings(
  groups: readonly (readonly SupportBox[])[],
  limits: SupportLimits,
  options: SupportSummaryOptions = {},
): SupportSummary {
  const floor = options.overToleranceFloor ?? 0.03;
  let unsupported = 0;
  let floating = 0;
  let supportGapMax = 0;
  let groundGapMax = 0;
  let overTolerance = 0;
  for (const boxes of groups) {
    const issues = supportReport(boxes, limits);
    for (const issue of issues) {
      if (issue.exempt === null && issue.supporters.length === 0) unsupported += 1;
      if (issue.exempt === null) {
        supportGapMax = Math.max(supportGapMax, issue.gap);
        if (issue.gap > floor + limits.epsilon) overTolerance += 1;
      }
      if (issue.floating) floating += 1;
    }
    for (const box of boxes) {
      groundGapMax = Math.max(groundGapMax, Math.max(0, box.y - (box.groundY ?? 0)));
    }
  }
  return { unsupported, floating, supportGapMax, groundGapMax, overTolerance };
}
