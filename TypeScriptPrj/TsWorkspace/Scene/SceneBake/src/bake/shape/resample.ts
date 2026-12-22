/**
 * 参数域细分辅助（脊线 / 母线重采样）。
 *
 * 「细分」在本管线里做在**参数域**而不是三角网格上：把脊线/母线按 Catmull-Rom
 * 重采样成更多控制站，曲面仍用同一个解析式生成。好处是细分后法线依然精确，
 * 不会像 Loop/Catmull-Clark 那样把解析曲面换成逐顶点平均法线。
 * 折角会被样条抹圆，这正是「每段都是直线」的积木感消失的原因。
 */

import { planRefinement, planSectionRefinement, resampleSegments } from "scene-framework";
import { catmullRomSegment } from "../math/splines.js";
import { sampleCurve } from "../formula/curve.js";

/** 参数域重采样档位：`uniform`（缺省，历史字节）/ `chord`（弦长 CR）/ `centripetal`（向心 CR）。 */
export type RefineParam = "uniform" | "chord" | "centripetal";

/**
 * 把折线按 `factor` 倍重采样（factor=1 原样返回）；端点做重复外插，首尾不动。
 *
 * `uniform` 保留历史 catmullRomSegment 公式（端点切线为半步，保证旧配方逐位不变）；
 * 其余档位委托 `formula/curve.ts::sampleCurve`，走统一的样条内核（向心 / 弦长参数）。
 */
export function resamplePolyline(
  points: readonly number[][],
  factor: number,
  parameter: RefineParam = "uniform",
): number[][] {
  if (factor <= 1 || points.length < 2) return points.map((point) => [...point]);
  if (parameter !== "uniform") {
    return sampleCurve({
      kind: "catmull",
      points,
      samples: (points.length - 1) * factor + 1,
      arcLength: false,
      parameter,
    });
  }
  const count = points.length;
  const at = (index: number): number[] => points[Math.max(0, Math.min(count - 1, index))] as number[];
  const out: number[][] = [];
  for (let i = 0; i < count - 1; i++) {
    const p0 = at(i - 1);
    const p1 = at(i);
    const p2 = at(i + 1);
    const p3 = at(i + 2);
    for (let step = 0; step < factor; step++) {
      out.push(catmullRomSegment(p0, p1, p2, p3, step / factor));
    }
  }
  out.push([...at(count - 1)]);
  return out;
}

export { planRefinement, planSectionRefinement, resampleSegments };
