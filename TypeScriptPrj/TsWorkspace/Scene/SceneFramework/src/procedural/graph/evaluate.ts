/**
 * 材质图求值：编译后的寄存器程序 → SurfaceFn（(u,v) → SurfaceSample）。
 *
 * 输出口径与通用管线一致：逐通道夹到 0..1，非有限值收敛到中性缺省；
 * 不在这里做缓存、烘焙或渲染对象构造。
 */

import { clamp01 } from "../noise.js";
import type { SurfaceSample } from "../surface.js";
import type { SurfaceFn } from "../presets/types.js";
import { compileMaterialGraph } from "./compile.js";
import { GRAPH_OPS } from "./ops.js";
import type { GraphSampleCtx, GraphValue, MaterialGraphDecl } from "./types.js";

/** 图采样函数：烘焙只传 (u,v)；运行时档可传第三参注入几何属性/位置/法线（P2）。 */
export type GraphSurfaceFn = (u: number, v: number, sample?: GraphSampleCtx) => SurfaceSample;

/** 图解析结果：成功给 fn，失败给 issues（由 resolveSurface 归类错误码）。 */
export interface MaterialGraphResolveResult {
  readonly ok: boolean;
  readonly fn?: GraphSurfaceFn;
  readonly issues: readonly string[];
}

function asFloat(value: GraphValue | undefined, fallback: number): number {
  return typeof value === "number" && Number.isFinite(value) ? clamp01(value) : fallback;
}

function asColor(value: GraphValue | undefined): [number, number, number] {
  if (Array.isArray(value)) {
    return [
      typeof value[0] === "number" && Number.isFinite(value[0]) ? clamp01(value[0]) : 0.5,
      typeof value[1] === "number" && Number.isFinite(value[1]) ? clamp01(value[1]) : 0.5,
      typeof value[2] === "number" && Number.isFinite(value[2]) ? clamp01(value[2]) : 0.5,
    ];
  }
  const g = typeof value === "number" && Number.isFinite(value) ? clamp01(value) : 0.5;
  return [g, g, g];
}

/** 解析材质图声明为逐像素采样函数；空图/非法图返回稳定 issues。 */
export function resolveMaterialGraph(graph: MaterialGraphDecl | undefined): MaterialGraphResolveResult {
  if (!graph) return { ok: false, issues: ["graph/missing: 图声明为空"] };
  const compiled = compileMaterialGraph(graph);
  if (!compiled.ok || !compiled.program) return { ok: false, issues: compiled.issues };

  const program = compiled.program;
  const seed = typeof graph.seed === "number" && Number.isFinite(graph.seed) ? graph.seed : 0;
  const tiling = graph.tiling;
  const normalizeMeters = graph.normalizeMeters !== false;
  const stepEvals = program.steps.map((step) => GRAPH_OPS[step.op].eval);
  const { baseColor: baseColorReg, roughness: roughReg, metalness: metalReg, height: heightReg, ao: aoReg } = program.outputs;

  return {
    ok: true,
    issues: [],
    fn: (u: number, v: number, sample?: GraphSampleCtx): SurfaceSample => {
      const regs = program.initial.slice();
      const ctx = { u, v, seed, tiling, normalizeMeters, sample };
      for (let s = 0; s < program.steps.length; s++) {
        const step = program.steps[s];
        const inRegs = step.inRegs;
        const args = new Array<GraphValue | undefined>(inRegs.length);
        for (let i = 0; i < inRegs.length; i++) args[i] = regs[inRegs[i]];
        const out = stepEvals[s](args, step.params, ctx);
        const outRegs = step.outRegs;
        for (let i = 0; i < outRegs.length; i++) regs[outRegs[i]] = out[i];
      }
      const color = asColor(regs[baseColorReg]);
      return {
        r: color[0],
        g: color[1],
        b: color[2],
        height: asFloat(regs[heightReg], 0.5),
        rough: asFloat(regs[roughReg], 0.5),
        metal: asFloat(regs[metalReg], 0),
        ao: asFloat(regs[aoReg], 1),
      };
    },
  };
}