/**
 * 材质声明契约（纯值层）：**零 THREE、零场景坐标、零 GLSL** 的可序列化材质描述。
 *
 * 口径：
 * - 本层只回答"这件资产要什么材质响应、挂哪些已命名着色通道"，不回答"怎么编 Mesh"；
 * - 所有字段均为字面量或可键化参数：颜色 hex/字符串、数值、定长元组，spec 可进 JSON 基线对拍；
 * - 着色变体（overlay / FX 程序）只以命名槽位引用，装配代码不许在这里写闭包或 shader 字符串。
 *
 * 消费侧：规格层引用本契约；内核层（THREE 绑定）解析出材质实例。
 */

/** 管线类别：决定底层 three 材质基类与程序变体。 */
export type MaterialKind =
  /** MeshStandardMaterial，世界实体默认档。 */
  | 'standard'
  /** MeshPhysicalMaterial，胶体 / 透明罩 / 晶核。 */
  | 'physical'
  /** MeshBasicMaterial，自发光牌面 / 远景剪影。 */
  | 'basic'
  /** ShaderMaterial，特效程序（法术弹体 / 雨线 / 拖尾）。 */
  | 'fx'
  /** 纯顶点色 / 素面回退。 */
  | 'unlit';

/** PBR 贴图通道：引用框架现场烘焙的程序化预设（albedo / normal / ORM / AO）。 */
export interface PbrChannel {
  /** 框架程序化预设名；空串 = 素面回退。 */
  readonly preset: string;
  /** UV 平铺次数（每轴）；缺省 [1,1]。 */
  readonly repeat?: readonly [number, number];
  /** 法线显示倍率；缺省 1，不二次放大烘焙坡度。 */
  readonly normalScale?: number;
  /** AO 强度；缺省 0.9。 */
  readonly aoIntensity?: number;
}

/** 物理层扩展（仅 kind=physical 消费；缺省由物理预设给）。 */
export interface PhysicalSpec {
  readonly clearcoat?: number;
  readonly clearcoatRoughness?: number;
  readonly sheen?: number;
  readonly specularIntensity?: number;
  readonly transmission?: number;
  readonly thickness?: number;
  readonly ior?: number;
  readonly attenuation?: number;
}

/**
 * 命名槽位引用：overlay / 装饰这类"注册表条目名 + 对齐参数 + 命名预设档"的中性描述。
 *
 * 与具体注册表解耦：条目名由适配层映射到本地 overlay 注册表；参数 schema 由注册表条目解释。
 */
export interface NamedSlotRef {
  /** 对应注册表条目名（aging / surfaceDetail / reflect / decal / …）。 */
  readonly name: string;
  /** 与该注册表条目的参数 schema 对齐；`preset` 引用该注册表的命名预设档。 */
  readonly params?: Record<string, number | boolean | readonly number[] | string | Record<string, unknown>>;
  readonly preset?: string;
}

/** FX 程序引用（kind=fx）：程序名 + 表现参数，与世界实体材质分流。 */
export interface FxProgramRef {
  /** 已注册 FX 程序名：'spell-bolt' | 'rain-streak' | 'rain-splash' | 'sky' … */
  readonly program: string;
  /** 表现参数（颜色 / 频率 / 流速 / 边缘光 …），可序列化进缓存键。 */
  readonly look: Record<string, number | readonly number[] | string>;
  /** 混合档：additive 加法亮体 / normal 普通混合；缺省 normal。 */
  readonly blending?: 'additive' | 'normal';
}

/**
 * 一件资产的材质声明：基础响应 + 可选物理扩展 + 贴图通道 + overlay 槽位 + FX 引用。
 *
 * 基色缺省白：实例色板（scatter color）或顶点色负责上色时，基色不重复写死。
 */
export interface MaterialSpec {
  /** 管线类别；缺省 standard。 */
  readonly kind?: MaterialKind;

  // —— PBR 基础响应（对应 three 标准材质构造参数）——
  readonly color?: number | string;
  readonly roughness?: number;
  readonly metalness?: number;
  readonly envMapIntensity?: number;
  readonly flatShading?: boolean;
  readonly vertexColors?: boolean;
  readonly doubleSided?: boolean;
  readonly transparent?: boolean;
  readonly opacity?: number;
  readonly emissive?: number | string;
  readonly emissiveIntensity?: number;

  // —— 物理扩展（仅 physical）——
  readonly physical?: PhysicalSpec;

  // —— 程序化贴图通道 ——
  readonly pbr?: PbrChannel;

  // —— 着色 overlay 槽位（按注册表固定顺序挂载）——
  readonly overlays?: readonly NamedSlotRef[];

  // —— 做旧词汇（agingLexicon id 列表）；只声明挂哪些家族做旧，参数由 overlay 档位消费 ——
  readonly aging?: readonly string[];

  // —— 贴花槽位（decalCatalog id 列表）；图集槽位 / 版式标识，由贴花通道消费 ——
  readonly decals?: readonly string[];

  // —— FX 程序（kind=fx）——
  readonly fx?: FxProgramRef;

  /** 族标识：供风格包覆写色调；功能族（发光/玻璃/标识）豁免覆写。 */
  readonly materialFamily?: string;
}
