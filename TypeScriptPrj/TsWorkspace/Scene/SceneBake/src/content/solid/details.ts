/**
 * 板件细节预设：在不改剪影的前提下，给「大而空」的平板加受压/加强结构。
 *
 * 为什么必须是「只加不减」：内核没有 CSG，减料做不到；能读得出来的工业感
 * 实际来自凸起的折边、加强筋、角件。所以这里的全部产出都是**凸出件**。
 *
 * 判据也很保守——只在下面三条同时成立时才动手：
 * ① 板（最薄边 ≤ 4 cm）；② 大（最长边 ≥ 1.2 m，长厚比 ≥ 6）；
 * ③ 空（0.06 m 膨胀包围盒里没有别的零件，说明它既没被包边、也没有现成加强筋）。
 * 第三条是防重复装饰的关键：集装箱侧板本来就带 20 道竖肋，再加就是双份。
 *
 * 三角预算：bakeBox 的圆角盒无论多大都是 ~108 三角/件，所以「加几件」直接等于
 * 「加几份 108」，按件数比例卡上限即可预测。
 */

import type { P2, V3 } from "scene-framework-three";

/** 迁移工具与 solidSet 共用的零件形态（`op:"box"` 的盒子件）。 */
export interface BoxPart {
  readonly bucket: string;
  readonly op: "box";
  readonly size: V3;
  readonly pos: V3;
  readonly radius: number;
  readonly segments: number;
  readonly bulge?: number;
}

export interface DetailOptions {
  /** 加强筋间距（米）。 */
  readonly ribSpacing?: number;
  /** 加强筋凸出高度（米）。 */
  readonly ribDepth?: number;
  /** 加强筋宽度（米）。 */
  readonly ribWidth?: number;
  /** 附加件数占原件数的上限（三角数同比例，因为每件都是 108 三角）。 */
  readonly maxAddedRatio?: number;
  /** 绝对根数上限（由配方三角预算反推，防止细碎件多的资产被加强筋撑爆预算）。 */
  readonly maxAdded?: number;
}

const DEFAULT_DETAIL: Required<Omit<DetailOptions, "maxAdded">> = {
  ribSpacing: 1.2,
  ribDepth: 0.012,
  ribWidth: 0.03,
  maxAddedRatio: 0.3,
};

interface Aabb {
  readonly min: V3;
  readonly max: V3;
}

function aabbOf(part: BoxPart): Aabb {
  const half: V3 = [part.size[0] / 2, part.size[1] / 2, part.size[2] / 2];
  return {
    min: [part.pos[0] - half[0], part.pos[1] - half[1], part.pos[2] - half[2]],
    max: [part.pos[0] + half[0], part.pos[1] + half[1], part.pos[2] + half[2]],
  };
}

function overlaps(a: Aabb, b: Aabb, inflate: number): boolean {
  return (
    a.min[0] - inflate <= b.max[0] &&
    a.max[0] + inflate >= b.min[0] &&
    a.min[1] - inflate <= b.max[1] &&
    a.max[1] + inflate >= b.min[1] &&
    a.min[2] - inflate <= b.max[2] &&
    a.max[2] + inflate >= b.min[2]
  );
}

/** 板判据：返回最薄轴（0/1/2）与长厚比，不合格返回 null。 */
function plateAxis(size: V3): { axis: 0 | 1 | 2; ratio: number } | null {
  const thin = size[0] <= size[1] && size[0] <= size[2] ? 0 : size[1] <= size[2] ? 1 : 2;
  const long = size[0] >= size[1] && size[0] >= size[2] ? 0 : size[1] >= size[2] ? 1 : 2;
  if (size[thin] > 0.08) return null;
  if (size[long] < 1.2) return null;
  const ratio = size[long] / Math.max(size[thin], 1e-4);
  if (ratio < 6) return null;
  return { axis: thin as 0 | 1 | 2, ratio };
}

/**
 * 生成附加加强筋（不改剪影之外的东西）。
 *
 * 竖板（薄轴为 x 或 z）加竖肋；卧板（薄轴为 y）加横肋。肋沿「长轴」等分摆放，
 * 数量受 `ribSpacing` 与件数预算双重约束。
 */
export function planDetails(
  parts: readonly BoxPart[],
  options: DetailOptions = {},
  skip: readonly { min: V3; max: V3 }[] = [],
): BoxPart[] {
  const config = { ...DEFAULT_DETAIL, ...options };
  const boxes = parts.map((part) => ({ part, box: aabbOf(part) }));
  const ratioBudget = Math.max(1, Math.floor(parts.length * config.maxAddedRatio));
  const budget = config.maxAdded !== undefined ? Math.max(0, Math.min(ratioBudget, config.maxAdded)) : ratioBudget;
  const added: BoxPart[] = [];

  for (const { part, box } of boxes) {
    if (added.length >= budget) break;
    // 已经被剖面化的板不再加肋（一块板只装饰一遍）。
    if (skip.some((hole) => overlaps(box, hole, 1e-3))) continue;
    const info = plateAxis(part.size);
    if (!info) continue;
    const thin = info.axis;
    const size = part.size;
    // 长轴 = 最长的那个轴；若长轴就是薄轴（细长条），不装饰。
    const longAxis = (size[0] >= size[1] && size[0] >= size[2] ? 0 : size[1] >= size[2] ? 1 : 2) as 0 | 1 | 2;
    if (longAxis === thin) continue;

    // 已经「自带细节」的板不再加肋：判据只看**贴在板面上**的零件（贴片、铭牌、现成竖肋），
    // 而不是「包围盒擦了边」——地板/顶梁/角柱都会与侧板边界相交，按包围盒判会把所有板都否掉。
    const thinner = Math.min(size[0], size[1], size[2]);
    const inPlane = [0, 1, 2].filter((axis) => axis !== thin) as (0 | 1 | 2)[];
    const detailed = boxes.some(({ part: other, box: otherBox }) => {
      if (other === part) return false;
      const center: number[] = [
        (otherBox.min[0] + otherBox.max[0]) / 2,
        (otherBox.min[1] + otherBox.max[1]) / 2,
        (otherBox.min[2] + otherBox.max[2]) / 2,
      ];
      const onFace = Math.abs(center[thin]! - part.pos[thin]) <= thinner / 2 + 0.06;
      if (!onFace) return false;
      for (const axis of inPlane) {
        if (center[axis]! < part.pos[axis]! - size[axis] / 2) return false;
        if (center[axis]! > part.pos[axis]! + size[axis] / 2) return false;
        // 跨越整个板面的框架件不算细节（它只是擦边相交）。
        if (otherBox.max[axis]! - otherBox.min[axis]! > size[axis] * 0.92) return false;
      }
      return true;
    });
    if (detailed) continue;

    const longSpan = size[longAxis];
    // 摆放方向 = 肋「跨过」的那个方向：竖板靠长轴排布，卧板靠第三轴排布。
    const spreadAxis = thin === 1 ? ((3 - longAxis - thin) as 0 | 1 | 2) : longAxis;
    const spreadSpan = size[spreadAxis];
    const count = Math.min(Math.floor(spreadSpan / config.ribSpacing) + 1, 3, budget - added.length);
    if (count <= 0) continue;

    for (let index = 0; index < count; index++) {
      const t = (index + 1) / (count + 1);
      const offset = -spreadSpan / 2 + spreadSpan * t;
      const pos: number[] = [part.pos[0], part.pos[1], part.pos[2]];
      const rib: number[] = [size[0], size[1], size[2]];

      if (thin === 1) {
        // 卧板（地板/顶板）：肋沿长轴走一圈，宽度落在第三轴上，靠第三轴等分摆放。
        rib[longAxis] = longSpan * 0.92;
        rib[thin] = size[thin] + config.ribDepth * 2;
        rib[spreadAxis] = config.ribWidth;
        pos[spreadAxis] = part.pos[spreadAxis] + offset;
      } else {
        // 竖板：肋竖着走，宽度落在长轴（水平方向）上，靠长轴等分摆放。
        rib[1] = size[1] * 0.9;
        rib[thin] = size[thin] + config.ribDepth * 2;
        rib[longAxis] = config.ribWidth;
        pos[1] = part.pos[1] + size[1] * 0.05;
        pos[longAxis] = part.pos[longAxis] + offset;
      }

      added.push({
        bucket: part.bucket,
        op: "box",
        size: [Math.max(rib[0]!, 0.005), Math.max(rib[1]!, 0.005), Math.max(rib[2]!, 0.005)] as unknown as V3,
        pos: [pos[0]!, pos[1]!, pos[2]!] as unknown as V3,
        radius: Math.min(0.004, Math.min(rib[0]!, rib[1]!, rib[2]!) * 0.3),
        segments: 1,
      });
      if (added.length >= budget) break;
    }
  }

  return added;
}
