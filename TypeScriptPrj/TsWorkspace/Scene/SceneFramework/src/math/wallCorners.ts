/**
 * 墙段转角检测：纯 2D 轴对齐几何推理，零 THREE、零上下文。
 *
 * 输入一批沿 X / Z 轴的直墙段（跨度台账），找出"两段墙把端点收在同一点、
 * 且非同一直线续接"的交汇点；T 字接头（一段顶在另一段中段）不补墩，
 * 避免每堵墙面正中多出一根柱子。
 */

/** 一条直墙段的平面跨度与竖向区间。 */
export interface WallSpan {
  /** 长边沿 X 轴（false = 沿 Z 轴）。 */
  readonly axisX: boolean;
  /** 另一轴上的固定坐标。 */
  readonly fixed: number;
  /** 沿轴起点（小端）。 */
  readonly from: number;
  /** 沿轴终点（大端）。 */
  readonly to: number;
  /** 竖向底面标高（米）。 */
  readonly bottom: number;
  /** 竖向顶面标高（米）。 */
  readonly top: number;
  /** 墙厚（米）。 */
  readonly thickness: number;
}

/** 检测出的转角点：竖向区间与厚度取交汇各段的并集/最大值。 */
export interface WallCorner {
  readonly x: number;
  readonly z: number;
  readonly bottom: number;
  readonly top: number;
  readonly thickness: number;
}

export interface WallCornerTolerance {
  /** 落在墙段内的坐标容差（米）。 */
  readonly spanTolerance?: number;
  /** 判定"端点收口"的容差（米）。 */
  readonly endTolerance?: number;
  /** 共线判定容差（米）。 */
  readonly collinearTolerance?: number;
}

/**
 * 扫描跨度台账，返回需要补曲面墩的转角点。
 *
 * 判定口径（与既有产品实现逐位对齐）：
 * - 命中 ≥2 段墙；
 * - 不能全部是同一轴线同一直线的首尾续接（共线）；
 * - 命中段都把端点收在该点（排除 T 字接头）。
 */
export function findWallCorners(
  spans: readonly WallSpan[],
  tolerance: WallCornerTolerance = {},
): WallCorner[] {
  const spanTol = tolerance.spanTolerance ?? 0.2;
  const endTol = tolerance.endTolerance ?? 0.25;
  const collinearTol = tolerance.collinearTolerance ?? 0.2;

  const corners = new Map<string, WallCorner>();
  for (const span of spans) {
    for (const end of [span.from, span.to]) {
      const px = span.axisX ? end : span.fixed;
      const pz = span.axisX ? span.fixed : end;
      let hits = 0;
      let collinear = 0;
      let allTerminate = true;

      for (const other of spans) {
        const inside = other.axisX
          ? Math.abs(pz - other.fixed) <= spanTol && px >= other.from - spanTol && px <= other.to + spanTol
          : Math.abs(px - other.fixed) <= spanTol && pz >= other.from - spanTol && pz <= other.to + spanTol;
        if (!inside) continue;
        hits += 1;
        // 同一条轴线上的两段墙首尾相连（被门洞 / 台地切开那种）不算转角，不需要墩。
        if (other.axisX === span.axisX && Math.abs(other.fixed - span.fixed) <= collinearTol) {
          collinear += 1;
        }
        // 只给"两段墙都把端点收在这里"的阴角 / 阳角补墩。
        const atEnd = other.axisX
          ? Math.abs(px - other.from) <= endTol || Math.abs(px - other.to) <= endTol
          : Math.abs(pz - other.from) <= endTol || Math.abs(pz - other.to) <= endTol;
        if (!atEnd) allTerminate = false;
      }

      if (hits < 2 || collinear === hits || !allTerminate) continue;
      const key = `${Math.round(px * 10)}:${Math.round(pz * 10)}`;
      const prev = corners.get(key);
      if (prev) {
        corners.set(key, {
          x: px,
          z: pz,
          bottom: Math.min(prev.bottom, span.bottom),
          top: Math.max(prev.top, span.top),
          thickness: Math.max(prev.thickness, span.thickness),
        });
      } else {
        corners.set(key, {
          x: px,
          z: pz,
          bottom: span.bottom,
          top: span.top,
          thickness: span.thickness,
        });
      }
    }
  }
  return [...corners.values()];
}
