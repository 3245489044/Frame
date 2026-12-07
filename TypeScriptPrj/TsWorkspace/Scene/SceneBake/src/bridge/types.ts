/**
 * SceneBridge —— 布局计划 → SceneBake 配方 的纯映射契约。
 *
 * 分层定位（与 SceneLayout / SceneBake 的分工）：
 *   SceneLayout  决定「有哪些房间、门开在哪、内容落在哪块空间」（L1/L2/L4 纯核心）；
 *   SceneBake    决定「东西怎么反解成 ScenePlan、怎么烘成单文件 GLB」（L3/L5 几何烘焙）；
 *   SceneBridge  是两者之间的装配桥：把上游布局的结构化数据翻译成 SceneBake 可直接烘焙的
 *                `scene-recipe/v1` 配方，并完成语义词表 → 内置原语 kind / 材质 / 尺寸的映射。
 *
 * 依赖纪律：本模块不 import scene-layout，也不 import three；只消费下面这套结构化布局快照。
 * 这样桥接层可以被任何上游（SceneLayout、产品适配层、离线 JSON）复用，词表通过 BridgeMapping 注入。
 */

/** 世界坐标（米）。 */
export interface BridgeVec3 {
  readonly x: number;
  readonly y: number;
  readonly z: number;
}

/** 平面矩形（米，世界空间）。 */
export interface BridgeRect {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

/** 房间语义角色，词表与 SceneLayout 对齐。 */
export type BridgeRole = "entry" | "main" | "branch" | "exit" | "corridor";

/** 布局快照里的一间房。 */
export interface BridgeRoom {
  readonly id: string;
  readonly index: number;
  readonly role: BridgeRole;
  readonly rect: BridgeRect;
  readonly center: BridgeVec3;
  readonly tags: readonly string[];
}

/** 一段墙（已按门洞切好）。axis=x 表示沿 x 延伸，coord 为固定 z；axis=z 反之。 */
export interface BridgeWall {
  readonly id: string;
  readonly index: number;
  readonly axis: "x" | "z";
  readonly coord: number;
  readonly from: number;
  readonly to: number;
  readonly thickness: number;
  readonly height: number;
  readonly center: BridgeVec3;
  readonly roomIds: readonly string[];
}

/** 门（墙上的开口，不带碰撞）。 */
export interface BridgeDoor {
  readonly id: string;
  readonly index: number;
  readonly wallAxis: "x" | "z";
  readonly coord: number;
  readonly center: BridgeVec3;
  readonly width: number;
}

/** 可摆放物件（容器、掩体、装饰等）。 */
export interface BridgeProp {
  readonly id: string;
  readonly roomId: string;
  /** 上游语义 kind（如 crate / safe / barrel / cover.mass / prop.tall）。 */
  readonly kind: string;
  readonly position: BridgeVec3;
  /** 朝向（弧度，绕 Y）。 */
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
  /** 碰撞盒（局部 AABB，米）；缺省表示无碰撞。 */
  readonly collider?: { readonly size: readonly [number, number, number] };
  /** 占地尺寸（米，已按 yaw 旋转）。 */
  readonly footprint?: readonly [number, number];
}

/** 语义锚点：出生点 / 撤离点 / 搜刮点 / 刷怪点。 */
export interface BridgeAnchor {
  readonly id: string;
  readonly kind: "entry" | "exit" | "loot" | "spawn";
  readonly roomId: string;
  readonly position: BridgeVec3;
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
}

/** 布局快照：桥接层的唯一输入，可由 SceneLayout 的 LayoutPlan 逐字段投影得到。 */
export interface BridgeLayoutSnapshot {
  readonly seed: string | number;
  readonly grid: { readonly cell: number; readonly width: number; readonly depth: number };
  readonly rooms: readonly BridgeRoom[];
  readonly walls: readonly BridgeWall[];
  readonly doors: readonly BridgeDoor[];
  readonly props: readonly BridgeProp[];
  readonly anchors: readonly BridgeAnchor[];
}

/** 映射后的内置原语 kind（SceneBake 内核已登记）。 */
export type BridgePrimitiveKind = "floor" | "wall" | "crate" | "pillar" | "pipe";

/** 单个语义类别 → 原语的映射规则。 */
export interface BridgeKindRule {
  /** 目标内置 kind。 */
  readonly kind: BridgePrimitiveKind;
  /** 目标材质 id（必须出现在 mapping.materials 里）。 */
  readonly material: string;
  /** 缺省尺寸（米）；物件未带 footprint / collider 时使用。 */
  readonly defaultSize: readonly [number, number, number];
  /** 由上游 params / footprint 推导尺寸的可选钩子；返回 undefined 走 defaultSize。 */
  readonly sizeOf?: (prop: BridgeProp) => readonly [number, number, number] | undefined;
}

/** 材质声明（与 SceneBake MaterialDecl 对齐的桥接子集）。 */
export interface BridgeMaterial {
  readonly id: string;
  readonly preset: "concrete" | "brushed_metal" | "wood" | "fabric";
  readonly baseColor?: readonly [number, number, number];
  readonly roughness?: number;
  readonly metalness?: number;
}

/** 桥接映射表：语义词表 → 原语 / 材质 / 尺寸。产品新增模型只在这里加规则。 */
export interface BridgeMapping {
  /** 房间地板材质。 */
  readonly floorMaterial: string;
  /** 墙材质。 */
  readonly wallMaterial: string;
  /** 语义 kind 规则表；未命中的 kind 走 fallback。 */
  readonly kindRules: Readonly<Record<string, BridgeKindRule>>;
  /** 未命中任何规则时的兜底规则。 */
  readonly fallback: BridgeKindRule;
  readonly materials: readonly BridgeMaterial[];
}

/** 桥接诊断：与 SceneBake 诊断同级，error 阻断烘焙，warning 提示但不阻断。 */
export interface BridgeDiagnostic {
  readonly severity: "error" | "warning";
  readonly code: string;
  readonly message: string;
  readonly detail?: unknown;
}
