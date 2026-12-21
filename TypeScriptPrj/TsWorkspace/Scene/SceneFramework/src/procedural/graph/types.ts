/**
 * 材质图 IR（material-graph/v1）—— 引擎无关纯数据契约。
 *
 * 图是声明式材质的统一求值形态：节点是纯函数算子（常量/坐标/算术/混色/信号叶子/剖面叶子），
 * 连线是节点输出引用 `"nodeId.outName"`，输出槽固定映射到 Frame 的 `SurfaceSample` 五通道
 * （baseColor / roughness / metalness / height / ao）。与 Blender 着色器节点树的差异：
 * - 只收「可烘进可平铺贴图」的 2D UV 算子，不收时间/屏幕/光照相关节点；
 * - 法线由高度缓冲在烘焙阶段差分产生（bump 属于 bake 口径，不是图节点）；
 * - 节点 id 不得含 `.`（`.` 是引用分隔符），字符集 `[A-Za-z0-9_/-]`。
 *
 * 纪律：图只含 JSON 可往返数据；同图同坐标逐位可复现；不依赖 Canvas/THREE/DOM。
 */

import type { TilingDecl } from "../genericMaterial.js";

/** 图值：标量或定长分量数组（vec2/vec3/color 共用数组表示）。 */
export type GraphValue = number | readonly number[];

/** 逐像素求值上下文：隐式坐标与米制换算口径（对标 Blender 的对象空间/纹理坐标上下文）。 */
export interface GraphEvalCtx {
  readonly u: number;
  readonly v: number;
  readonly seed: number;
  readonly tiling?: TilingDecl;
  readonly normalizeMeters: boolean;
}

/** 节点输入绑定：`"nodeId.outName"` 引用，或内联常量。 */
export type GraphInputValue = string | number | readonly number[];

/** 图节点声明。 */
export interface GraphNodeDecl {
  readonly id: string;
  readonly op: string;
  readonly inputs?: Readonly<Record<string, GraphInputValue>>;
  readonly params?: Readonly<Record<string, unknown>>;
}

/** 图输出槽：映射到 SurfaceSample。baseColor 必填，其余缺省走中性值。 */
export interface MaterialGraphOutputs {
  readonly baseColor?: GraphInputValue;
  readonly roughness?: GraphInputValue;
  readonly metalness?: GraphInputValue;
  readonly height?: GraphInputValue;
  readonly ao?: GraphInputValue;
}

/** 材质图声明（可 JSON 往返）。 */
export interface MaterialGraphDecl {
  readonly schema?: string;
  /** 信号算子种子（evaluateSignal 的 seed 形参）。 */
  readonly seed?: number;
  /** 米制口径（信号 pitchMeters / tileMeters 换算共用）。 */
  readonly tiling?: TilingDecl;
  readonly normalizeMeters?: boolean;
  readonly nodes: readonly GraphNodeDecl[];
  readonly outputs: MaterialGraphOutputs;
}

/** 算子定义：按位置读取输入、按位置写输出。 */
export interface GraphOpDef {
  readonly inputs: readonly string[];
  readonly outputs: readonly string[];
  readonly eval: (
    args: readonly (GraphValue | undefined)[],
    params: Readonly<Record<string, unknown>>,
    ctx: GraphEvalCtx,
  ) => readonly (GraphValue | undefined)[];
}

/** 编译后的单步：输入/输出已绑定到寄存器下标，params 已冻结。 */
export interface CompiledStep {
  readonly id: string;
  readonly op: string;
  readonly inRegs: readonly number[];
  readonly outRegs: readonly number[];
  readonly params: Readonly<Record<string, unknown>>;
}

/** 编译后的图程序：initial 为常量寄存器初值，每样本浅拷贝后顺序执行 steps。 */
export interface CompiledGraph {
  readonly steps: readonly CompiledStep[];
  readonly registerCount: number;
  readonly initial: readonly (GraphValue | undefined)[];
  /** 五个输出槽的寄存器下标。 */
  readonly outputs: Readonly<Record<GraphOutputChannel, number>>;
}

export type GraphOutputChannel = "baseColor" | "roughness" | "metalness" | "height" | "ao";

/** 编译结果：失败时 issues 给出稳定原因（门禁按文本归类）。 */
export interface GraphCompileResult {
  readonly ok: boolean;
  readonly program?: CompiledGraph;
  readonly issues: readonly string[];
}