/**
 * 配方声明：Agent / 人唯一需要写的 JSON 形态。
 *
 * 原则：这里只放「声明」，不放实现。任何字段都必须可 JSON 往返，
 * 不得出现函数、闭包、类实例。
 */

import type { SceneDecl } from "scene-framework";
import type { SkeletonDecl } from "./skeleton.js";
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
  /**
   * 预览着色呈现：
   * - `solid`（默认）：只画色块，保住与历史产物的像素级可比性。
   * - `wire`：把色块压成浅灰白模，只画折痕边与轮廓线（对着形体读拓扑）。
   * - `both`：色块 + 折痕线，用于同时看形体与布线。
   */
  shading?: "solid" | "wire" | "both";
  /** 屏幕空间环境光遮蔽，默认开；关掉可回到与旧版逐位一致的像素。 */
  ao?: boolean;
}

/** 单件资产的可接受范围。 */
export interface SceneBudget {
  maxTriangles?: number;
  maxMeshes?: number;
  maxTextureSize?: number;
  maxFileBytes?: number;
  /**
   * 贴图去向：
   * - `none`（默认）程序化：GLB 不内嵌任何图片，材质只留 PBR 因子 + `extras.surface`，
   *   由运行期按同一预设重新生成图案。单件通常只有几 KB。
   * - `embedded`：把 albedo / normal / orm 烘成 PNG 内嵌进 GLB，自体完备但单件几十到几百 KB。
   */
  textures?: "none" | "embedded";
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

/** 装配条目：引用一件已烘好的 .glb 作为零件，按 loc 规则摆放。 */
export interface ComposeItemDecl {
  /** 零件路径：相对配方文件；不能是外部 URL（自包含纪律）。 */
  model: string;
  /** 用配方里的 locRules 摆放多份；缺省则按 offset/yaw 摆一份。 */
  loc?: string;
  /** 无 loc 时的单份位置。 */
  offset?: Vec3Tuple;
  /** 弧度。 */
  yaw?: number;
  /** 均匀缩放。 */
  scale?: number;
  tags?: string[];
}

export interface ComposeDecl {
  items: ComposeItemDecl[];
}

/**
 * 重复单元的循环维度。`values` 直接给序列；或给 `start/step/count` 生成等差数列。
 * `count` 可以是只引用 `@var.*` 的表达式，让阵列长度随尺寸走，而不是写死。
 */
export interface RepeatLoopSpec {
  values?: readonly number[];
  start?: number;
  step?: number;
  count?: number | string;
}

/** 简写：直接给数组等价于 `{ values: [...] }`。 */
export type RepeatLoopDecl = readonly number[] | RepeatLoopSpec;

/**
 * 声明式阵列：一份模板 + 多维循环，装载时展开成 nodes / matrix / locs。
 * 目的不是省几个字节，而是让「34 根加强筋按箱长均布」写成一条规则，
 * 而不是把 34 组算好的坐标抄进 JSON。
 */
export interface RepeatDecl {
  /** 模板 id；`{dim}` 会被循环值替换（如 `rib_{sz}_{i}`）。 */
  id: string;
  kind: string;
  /** 模板 loc；缺省等于 id。 */
  loc?: string;
  /** 模板矩阵；字符串里的 `{dim}` 与 `@var.*` 由装载期解算。 */
  matrix?: { pos?: unknown; rot?: unknown; scale?: unknown };
  params?: Record<string, unknown>;
  loops: Record<string, RepeatLoopDecl>;
  tags?: string[];
}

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
  /** 配方级常量：尺寸、间距只声明一次，节点参数与 matrix 用 `@var.*` 引用。 */
  vars?: Record<string, number>;
  /** 与 compose 互斥：要么按 decl 现造，要么按 parts 装配。 */
  decl?: SceneDecl;
  /** 声明式阵列：装载时展开进 decl，避免把循环结果抄成固定点。 */
  repeat?: RepeatDecl[];
  /** 装配模式：复用已烘好的零件，不重复建模。 */
  compose?: ComposeDecl;
  /** 骨架：全身坐标的唯一来源。节点用 `@bone.*` 引用其骨点。 */
  skeleton?: SkeletonDecl;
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
