/**
 * 配方声明：Agent / 人唯一需要写的 JSON 形态。
 *
 * 原则：这里只放「声明」，不放实现。任何字段都必须可 JSON 往返，
 * 不得出现函数、闭包、类实例。
 */

import type { SceneDecl, SurfaceChannelsDecl, SurfaceLayersDecl, GenericMaterialDecl } from "scene-framework";
import type { SkeletonDecl } from "./skeleton.js";
import type { RigDecl } from "./rig.js";
export type Vec3Tuple = [number, number, number];

export type PreviewView = "iso" | "front" | "top" | "back" | "bottom";

/**
 * 预览出图路径：
 * - `raster`（默认）：CPU 光栅，确定性字节身份；既有配方不带该字段时产物逐位不变。
 * - `offscreen`：three 离屏 PBR（法线/粗糙度、阴影、环境光探针、MSAA）；上下文不可用时
 *   回退 raster，并在报告标注兜底来源。
 * - `auto`：有离屏上下文就用，没有就光栅。
 */
export type PreviewRenderer = "raster" | "offscreen" | "auto";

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
  /** 出图路径，默认 raster（缺省路径不改动历史产物的字节）。 */
  renderer?: PreviewRenderer;
  /** 离屏 MSAA 采样数，默认 4；<2 关闭抗锯齿。 */
  samples?: number;
  /** 离屏方向光阴影贴图，默认开。 */
  shadows?: boolean;
  /** 离屏环境光探针强度，默认 0.6；0 关闭 IBL。 */
  environmentIntensity?: number;
}

/** LOD 档简化目标口径（约束简化）：ratio = 源唯一三角数 × value；triangles = 目标三角数；vertices = 目标顶点数。 */
export interface LodTierSimplifyTarget {
  readonly mode: "ratio" | "triangles" | "vertices";
  readonly value: number;
}

/** LOD 档简化保留项：true = 该边界/特征不参与塌边。缺省按各开关自身默认（见 `budget.ts`）。 */
export interface LodTierSimplifyPreserve {
  /** 保留材质槽边界（默认 true）：两侧三角槽不同的边不塌。 */
  readonly materialBoundaries?: boolean;
  /** 保留开放边界（默认 true）：边界顶点不参与塌边。 */
  readonly boundary?: boolean;
  /** 锁定折角特征边（默认 true）：超过折痕角的边不塌。 */
  readonly featureEdges?: boolean;
}

/** LOD 档简化声明（对应 ProOptimizer / MultiRes 的「目标口径 + 保留项」）。 */
export interface LodTierSimplifyBudget {
  readonly target?: LodTierSimplifyTarget;
  readonly preserve?: LodTierSimplifyPreserve;
}

/** LOD 档位声明（配方侧形态，字段缺省由 `planLodTiers` 补）。 */
export interface LodTierBudget {
  readonly name: string;
  /** 三角密度系数 0..1：1 = 源模型密度。 */
  readonly density: number;
  /** 该档预算上限；不传时高精度档沿用 budget.maxTriangles。 */
  readonly maxTriangles?: number;
  /** 约束简化声明；不传 = 历史行为（密度反推目标、保留全部边界）。 */
  readonly simplify?: LodTierSimplifyBudget;
}

/** 多档 LOD 登记：只登记描述与哈希，不强制一次产三档 GLB。 */
export interface LodBudget {
  /** 档位表；缺省 high(1) / medium(0.5) / low(0.25)。 */
  tiers?: LodTierBudget[];
}

/**
 * 图集写端 UV 重投影：
 * - 关闭（默认）时写端 UV 一字节不动，既有配方产物逐位一致；
 * - 打开时逐岛重投影进旋转装箱槽位，装箱溢出/拉伸越界整网格回退原始 UV，并写进报告。
 */
export interface AtlasBudget {
  enabled?: boolean;
  /** 装箱容量余量（1 = 紧贴面积估算，值越大越宽松），默认 1.2。 */
  slack?: number;
  /** 允许 90° 旋转装箱，默认开。 */
  allowRotate?: boolean;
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
  /** 多档 LOD 登记（缺省走 high/medium/low 三档，只登记描述）。 */
  lod?: LodBudget;
  /** 图集写端 UV 重投影（缺省关闭，打开才改 UV 字节）。 */
  atlas?: AtlasBudget;
}

/**
 * 表面投影声明（多切面适配）：
 * - 缺省/`mode:"uv"`：沿用网格 TEXCOORD_0（旧材质不变）；
 * - `mode:"triplanar"`：运行时按世界/物体位置与法线做米制主轴投影，`repeat` 不再生效；
 *   `faceRoles` 为顶/底切面提供参数差量（合并到 `params` 上各自烘焙一张贴图）；
 * - `mode:"grain"`：方向性表面（木纹）的纹向投影。纹轴由 `grainAxis` 决定（`auto` = 零件 AABB
 *   最长轴，由烘焙端写入顶点 `TEXCOORD_1 = (axisCode, sign)`，不进配方）；采样坐标沿纹 / 横纹
 *   各按 `tileMeters = [along, across]` 换算；`faceRoles.endGrain` 给端面参数差量。
 */
export interface SurfaceProjectionDecl {
  mode?: "uv" | "triplanar" | "grain";
  space?: "world" | "object";
  /** `mode:"grain"` 的纹轴来源：`auto`（零件 AABB 最长轴，平局 y>x>z）或显式轴。 */
  grainAxis?: "auto" | "x" | "y" | "z";
  /** 一张贴图覆盖的物理尺寸：标量 = 各向同性；二元组 = [沿纹, 横纹]（grain 模式）。 */
  tileMeters?: number | readonly [number, number];
  upAxis?: "y";
  blend?: "dominant";
  faceRoles?: {
    top?: Record<string, unknown>;
    bottom?: Record<string, unknown>;
    /** 端面（法线沿纹轴方向）参数差量；仅 `mode:"grain"` 允许。 */
    endGrain?: Record<string, unknown>;
  };
}

/** 外观随机声明（appearance-v1，贴图反重复）：相位 / 翻转 / 变体集 / 逐件色调微扰。 */
export interface SurfaceVariationDecl {
  /** false = 显式关闭（等于未声明）。 */
  enabled?: boolean;
  /** 相位作用域：part（离散件默认）/ face / island / material（连续面，phaseJitter 必须 0）。 */
  scope?: "part" | "face" | "island" | "material";
  /** 相位抖动上限（tile 单位，0..1）。 */
  phaseJitter?: number;
  /** 逐件 U 翻转（法线贴图 x 自动取反）。 */
  flip?: boolean;
  /** 逐件 90° 旋转（P3 前未实现，声明 true 显式报错）。 */
  rot90?: boolean;
  /** 纹理变体集层数（1 | 2 | 4；P3 变体集落地前仅支持 1）。 */
  variants?: number;
  /** 逐件明度微扰 ±（0..0.2，缺省 0.04）。 */
  toneJitter?: number;
  /** 逐件粗糙度微扰 ±（0..0.2，缺省 0.03）。 */
  roughJitter?: number;
}

/** 世界空间宏观变化（3A macro variation）：低频噪声打散贴图周期，独立于 tile 频率。 */
export interface SurfaceMacroDecl {
  source?: "worldNoise";
  /** 宏观波长（米），必须 ≥ 2 × tileMeters。 */
  meters?: number;
  /** 明度 / 色偏振幅（0..0.6，缺省 0.1）。 */
  strength?: number;
  /** 三通道色偏方向（0.5..1.5，缺省 [1,1,1]）。 */
  tint?: [number, number, number];
  /** 粗糙度振幅（0..0.3，缺省 0）。 */
  roughness?: number;
}

export interface SurfaceDecl {
  /** 解析模式：`generic` 通用参数管线（默认）；`layers` 旧图层树；`preset` 旧闭包。 */
  mode?: "preset" | "layers" | "generic";
  /** 预设名，见 materials.ts 的 SURFACE_PRESETS。 */
  preset?: string;
  params?: Record<string, unknown>;
  /** 声明式图层树（mode=layers）；可 JSON 往返。 */
  layers?: SurfaceLayersDecl;
  /** 通用材质描述符（mode=generic）：所有模型共用一份逻辑，只改参数。 */
  generic?: GenericMaterialDecl;
  /** 贴图边长；缺省取 min(budget.maxTextureSize, SURFACE_PROFILES[preset].size)。 */
  size?: number;
  /** 法线坡度；缺省取 SURFACE_PROFILES[preset].normalStrength。 */
  normalStrength?: number;
  wrapNormals?: boolean;
  /** UV 平铺次数 [u,v]；缺省 [1,1]（不写进 extras）。 */
  repeat?: [number, number];
  /** 投影采样域；缺省不写进 extras（按旧 UV 路径）。 */
  projection?: SurfaceProjectionDecl;
  /** 几何遮罩（P2-G）：开启后烘焙端为网格写 `_GMASK`（x=凸曲率 y=边缘 z=凹槽 w=预留），
   *  运行期用来驱动棱角磨白 / 凹槽积灰；缺省不写 → 旧产物字节不变。 */
  mask?: boolean;
  /** 外观随机（appearance-v1）：声明后烘焙端为网格写 `_SVAR`，运行期装 appearanceShader；
   *  缺省不写 → 旧产物字节不变。 */
  variation?: SurfaceVariationDecl;
  /** 世界空间宏观变化（worldNoise）：读取 `_SVAR` 之外独立于 tile 的低频外观变化；缺省不写。 */
  macro?: SurfaceMacroDecl;
  /** 通道开关；缺省 albedo/normal/orm 开启，depth 关闭。 */
  channels?: SurfaceChannelsDecl;
}

/**
 * 文档 B · 程序化材质尾段（数据留痕，不参与当前渲染口径）。
 * 内核只消费既有 PBR 因子；rough 区间 / 磨损 / 同色系扰动 / 微表面先落数据，
 * 由运行期程序化重建与审计回执读取，未支持的字段不在此渲染成假达标。
 */
export interface MaterialProceduralTail {
  /** 槽位角色：primary / secondary / accent。 */
  variant?: string;
  roughMin?: number;
  roughMax?: number;
  metalTint?: number;
  wear?: { type: string; strength: number };
  colorJitter?: { hue: number; sat: number; lum: number };
  surface?: { grain: string; direction: string };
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
  /** 程序化尾段参数（文档 B）：纯数据留痕，不改变 MeshStandardMaterial 取值。 */
  procedural?: MaterialProceduralTail;
  /** 光学行为声明（声明式材质 optical 维度）：随 GLB 写入 extras.optical。 */
  optical?: OpticalDecl;
}

/** 材质光学行为声明（缺省 = opaque）。 */
export interface OpticalDecl {
  class: "opaque" | "coated" | "translucent" | "transmissive" | "emissive" | "cutout";
  reflection?: {
    env?: number;
    clearcoat?: number;
    clearcoatRoughness?: number;
    gradient?: { axis?: "world-y" | "local-y" | "uv-v"; top?: Vec3Tuple; bottom?: Vec3Tuple };
  };
  transmissive?: {
    ior?: number;
    transmission?: number;
    thicknessMeters?: number;
    attenuationColor?: Vec3Tuple;
    attenuationDistanceMeters?: number;
  };
  translucent?: { opacity?: number };
  emissiveIntensity?: number;
  render?: {
    transparent?: boolean;
    depthWrite?: boolean;
    castShadow?: boolean;
    receiveShadow?: boolean;
    side?: "front" | "back" | "double";
    batchable?: boolean;
    sort?: "opaque" | "transparent" | "transmissive";
  };
  tiers?: { near?: string; far?: string; nearMeters?: number };
}

/** 集中材质库条目（与注册表 `MaterialRegistryEntry` 对齐）。 */
export type MaterialRegistryDecl = MaterialDecl;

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

/** 装配约束：把一件零件按求解结果摆到另一件零件的位姿上（求解在 FW 的 solveConstraint）。 */
export interface ComposeConstraintDecl {
  /** align：只转不挪（轴对齐）；butt：只挪不转（锚点对接）；fit/mirror 登记但适配层显式拒绝。 */
  kind: "align" | "butt" | "fit" | "mirror";
  /** 目标条目：`ComposeItemDecl.id`，或唯一命中的零件 model（含文件名形式）。 */
  target: string;
  /** 本件参与对齐的轴；align 缺省 x。 */
  axis?: "x" | "y" | "z";
  /** 目标件参与对齐的轴；缺省与本件同轴。 */
  targetAxis?: "x" | "y" | "z";
  /** 本件锚点名（零件 anchors 里的 name）；缺省用件原点。 */
  selfAnchor?: string;
  /** 目标件锚点名；缺省用目标件原点。 */
  targetAnchor?: string;
}

/**
 * 外部引用声明（XRef，B1-3）：把 `model` 的本地 GLB 绑定到一个稳定资产身份 + 内容锁。
 *
 * - `asset`：`AssetId`（`ns/name@version`，version 必写，否则 `xref/version-mismatch`）；
 * - `hash`：内容锁 `sha256:<hex>`（也接受裸 64 位 hex）；与零件实际 sha256 不符时：
 *   `update: "locked"`（给了 hash 时的缺省）报 `xref/stale`；`update: "follow"` 以实际为准并记录；
 *   不给 `hash` = 首次引用自动取（等价 follow）；
 * - `proxy`：代理描述；`plan` 显式开 `proxy` 模式时不读实体 GLB 用占位节点，烘焙期缺实体报 `xref/proxy-unresolved`。
 */
export interface ComposeXrefDecl {
  asset: string;
  hash?: string;
  update?: "locked" | "follow";
  proxy?: { maxTriangles: number };
}

/**
 * 覆盖集（B1-3，`OverrideSet` 的受限子集）：真正改产物，不再是只进缓存键的空壳。
 *
 * - `transform.*`：本地变换覆盖（无 `loc` 时替换 offset/yaw/scale；有 `loc` 时作为本地增量后乘）；
 * - `material.slot.<slotId>`：把零件里 id 为 `<slotId>` 的槽材质换成同 id 的配方/材质库材质；
 * - `enabled: false`：条目保留声明但不进入计划/产物。
 */
export interface ComposeOverridesDecl {
  transform?: {
    offset?: Vec3Tuple;
    yaw?: number;
    scale?: number;
  };
  material?: {
    slot?: Record<string, string>;
  };
  enabled?: boolean;
}

/** 装配条目：引用一件已烘好的 .glb（GLB 型）或注册表程序化件（Builder 型）作为零件，按 loc 规则摆放。 */
export interface ComposeItemDecl {
  /** 条目身份：约束的 target 与诊断都按它定位；缺省按出现序号定位。 */
  id?: string;
  /** GLB 型：零件路径（相对配方文件；不能是外部 URL）。与 kind 二选一。 */
  model?: string;
  /** Builder 型：注册表程序化件名（与 model 二选一）。 */
  kind?: string;
  /** Builder 型参数：尺寸 / 材质 id 等；材质经 `material` 指向配方 materials 条目。 */
  params?: Record<string, unknown>;
  /** 用配方里的 locRules 摆放多份；缺省则按 offset/yaw 摆一份。 */
  loc?: string;
  /** 无 loc 时的单份位置。 */
  offset?: Vec3Tuple;
  /** 弧度。 */
  yaw?: number;
  /** 均匀缩放。 */
  scale?: number;
  /**
   * 变体参数（模板 bindings，legacy）：只参与身份与缓存键，不改零件几何。
   * 同一零件的不同 bindings 是两个变体，各自留一份计划对象与缓存条目。
   * 要真正改产物请用 `overrides`（B1-3）。
   */
  bindings?: Readonly<Record<string, string | number | boolean>>;
  /** 外部引用（GLB 型专用）：资产身份 + 内容锁 + 代理（B1-3）。 */
  xref?: ComposeXrefDecl;
  /** 覆盖集（B1-3）：本地变换 / 材质槽 / 启用开关。 */
  overrides?: ComposeOverridesDecl;
  /** 约束声明：按依赖顺序求解，结果直接改写该条目的放置矩阵。 */
  constraints?: ComposeConstraintDecl[];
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
  /** 绑定：按骨架展开关节并给网格写蒙皮权重（GLB skin）。 */
  rig?: RigDecl;
  locRules?: Record<string, LocRuleDecl>;
  materials?: MaterialDecl[];
  /** 集中材质库：id → 材质声明；与内置表合并，几何槽位只引用 id。 */
  materialLibrary?: MaterialRegistryDecl[];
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
