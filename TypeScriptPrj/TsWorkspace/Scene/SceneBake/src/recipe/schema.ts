/**
 * 配方声明：Agent / 人唯一需要写的 JSON 形态。
 *
 * 原则：这里只放「声明」，不放实现。任何字段都必须可 JSON 往返，
 * 不得出现函数、闭包、类实例。
 */

import type { SceneDecl } from "scene-framework";

export type Vec3Tuple = [number, number, number];

export type PreviewView = "iso" | "front" | "top" | "back" | "bottom";

/** 预览预算：既是渲染参数，也是门禁阈值（写在配方里而不是命令行）。 */
export interface PreviewBudget {
  /** 单视图像素边长，默认 192。 */
  size?: number;
  views?: PreviewView[];
  /** 视图间距（像素），默认 8。 */
  gutter?: number;
  minCoverage?: number;
  maxCoverage?: number;
  minSilhouetteIou?: number;
  maxCoverageDelta?: number;
  maxHashDistance?: number;
}

/** 单件资产的可接受范围。 */
export interface SceneBudget {
  maxTriangles?: number;
  maxMeshes?: number;
  maxTextureSize?: number;
  maxFileBytes?: number;
  preview?: PreviewBudget;
}

export interface SurfaceDecl {
  /** 预设名，见 materials.ts 的 SURFACE_PRESETS。 */
  preset: string;
  params?: Record<string, unknown>;
  /** 贴图边长；缺省取 budget.maxTextureSize。 */
  size?: number;
  normalStrength?: number;
  wrapNormals?: boolean;
}

export interface MaterialDecl {
  id: string;
  /** standard = PBR；unlit = 不受光（UI/自发光用）。 */
  kind?: "standard" | "unlit";
  /** 线性空间基色，默认 [0.72,0.72,0.72]。 */
  baseColor?: Vec3Tuple;
  roughness?: number;
  metalness?: number;
  emissive?: Vec3Tuple;
  doubleSided?: boolean;
  surface?: SurfaceDecl;
}

// ─── loc 规则声明（JSON 版过程化规则）────────────────────────

export interface LocRuleDeclBase {
  /** 逐落点参数；与 paramsByIndex 合并后覆盖 loc 参数。 */
  params?: Record<string, unknown>;
  /** 按落点序号（十进制字符串）覆盖 params。 */
  paramsByIndex?: Record<string, Record<string, unknown>>;
  tags?: string[];
}

export interface LineLocRuleDecl extends LocRuleDeclBase {
  type: "line";
  from: Vec3Tuple;
  to: Vec3Tuple;
  count?: number;
  spacing?: number;
  centered?: boolean;
  yaw?: number | "along";
}

export interface SeriesLocRuleDecl extends LocRuleDeclBase {
  type: "series";
  origin: Vec3Tuple;
  step: Vec3Tuple;
  count: number;
  yaw?: number;
}

export interface ScatterLocRuleDecl extends LocRuleDeclBase {
  type: "scatter";
  count: number;
  min: [number, number];
  max: [number, number];
  y?: number;
  yaw?: [number, number];
}

export interface CustomLocRuleDecl extends LocRuleDeclBase {
  type: "custom";
  /** 代码侧注册的命名规则；JSON 只引用名字，不携带实现。 */
  ruleId: string;
  count: number;
}

export type LocRuleDecl = LineLocRuleDecl | SeriesLocRuleDecl | ScatterLocRuleDecl | CustomLocRuleDecl;

/** 配方本体。 */
export interface SceneRecipe {
  schema?: string;
  /** 产品名：同时作为 <name>.glb 的文件名。 */
  id: string;
  version?: number;
  /** 所有过程化随机的唯一来源。 */
  seed?: number;
  /** prop = 单件道具；scene = 场景整包。影响预算与取景，不影响管线。 */
  scope?: "prop" | "scene";
  /** 烘焙档位：props | hero | collision。 */
  profile?: string;
  decl: SceneDecl;
  locRules?: Record<string, LocRuleDecl>;
  materials?: MaterialDecl[];
  props?: { use?: string[] };
  budget?: SceneBudget;
}

/** 计划落盘时的旁挂元数据（不属于 ScenePlan 类型本身）。 */
export interface PlanMeta {
  schema: "scene-plan-meta/v1";
  name: string;
  recipePath: string;
  recipeHash: string;
  materialHash: string;
  pipelineHash: string;
  seed: number;
  profile: string;
  scope: "prop" | "scene";
}
