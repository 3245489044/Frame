/**
 * 面板入口描述符契约（MapVizKit 中立形状）。
 *
 * 定位：与场景管线 `SceneStageRegistry` 同构的对外可视层注册表契约。面板的枚举、
 * 归类、定位、可用性裁决只读本文件描述符形状，不内联拼路径、不抄第二份清单。
 *
 * 边界：
 * - 本文件只放纯数据形状与枚举，不含 THREE / DOM / fs 访问；
 * - 存在性判定由裁决纯函数配合注入的状态回调完成，契约层不直接读磁盘；
 * - 新增面板只在产品侧注册表登记一份描述符，打包配置与整合台从注册表派生。
 */

/**
 * 面板运行时类型：
 * - `static`：自包含静态产物，file:// / 静态服务器直开；
 * - `vite`：依赖 Vite 开发服务器（绝对路径 / .ts 模块 / 别名 / 运行时 WASM），走 devUrl；
 * - `wasm`：已打包静态产物，运行时加载 .NET WASM，file:// 受模块隔离限制，需经静态服务器；
 * - `probe`：无头采集 / 冒烟探针，不产出可打开页面，整合台只给说明与启动命令。
 */
export type PanelRuntime = 'static' | 'vite' | 'wasm' | 'probe';

/** 面板归属工程（跨工程产物引用登记用）。 */
export type PanelSourceProject =
  | 'SaltlineExtract'
  | 'Mudules'
  | 'CharacterLab'
  | 'UiKit'
  | 'inline';

/**
 * 入口定位：静态产物路径 / dev 路由 / 探针脚本，按运行时类型取对应字段。
 * 路径统一以 Product 根为基准的 POSIX 相对路径，避免再按入口目录反推导致缺工程段。
 */
export interface PanelLocator {
  /** 静态产物：相对 Product 根的 POSIX 路径（static / wasm 必填）。 */
  readonly staticPath?: string;
  /** dev server 路由：相对 SaltlineExtract 根（vite 必填）。 */
  readonly devRoute?: string;
  /** 探针脚本：工程内相对路径或脚本名（probe 必填）。 */
  readonly probeScript?: string;
}

/**
 * 面板描述符：注册表唯一条目形状。
 * 一份描述符描述"一个面板需要的一切"，壳体（整合台 / 打包器）只读契约，不自行拼路径。
 */
export interface PanelDescriptor {
  /** 唯一 id，稳定不变，对应产物键与注册表条目。 */
  readonly id: string;
  /** 类别，用于分组与筛选（音乐 / 模型 / 建筑 / 地图 / 其他）。 */
  readonly category: string;
  /** 面板标题（整合台条目名）。 */
  readonly title: string;
  /** 条目副标题 / 说明。 */
  readonly desc: string;
  /** 运行时类型，决定 URL 取值与服务器依赖。 */
  readonly runtime: PanelRuntime;
  /** 归属工程，跨工程产物引用登记与可用性校验用。 */
  readonly source: PanelSourceProject;
  /** 入口定位。 */
  readonly locator: PanelLocator;
  /** 源码引用（面板实现 / 配方入口），便于跳转溯源；可空。 */
  readonly sourceRef?: string;
  /** 构建产物键（对应 vite entries / 打包目录），便于闭环回查；可空。 */
  readonly buildKey?: string;
  /** 该面板提供的视图能力清单；空数组表示仅入口、无可目检视图。 */
  readonly views: readonly PanelViewDescriptor[];
}

/**
 * 面板视图类型：与运行时类型正交，描述面板能提供哪种可目检能力。
 *
 * - `live-preview`：实装 3D 宿主（PreviewHost），可环绕 / 换图，依赖 dev server；
 * - `terrain-map`：地形栅格视图（高度场 + 等高 / 填色）；
 * - `heatmap`：指标栅格热力（可走性 / 密度）；
 * - `orthographic`：三视图（示意场景 / 地形，逐视口出图）；
 * - `plan-topdown`：2D 俯视布局图（房间 / 墙 / 道具 / 锚点，纯 Canvas 2D）；
 * - `snapshot`：静态整图快照（内联截图）；
 * - `metrics`：纯读数 / 横条分解，无栅格无实装。
 */
export type PanelViewKind =
  | 'live-preview'
  | 'terrain-map'
  | 'heatmap'
  | 'orthographic'
  | 'plan-topdown'
  | 'snapshot'
  | 'metrics';

/**
 * 一条视图能力声明：绑定产物引用与数据契约键。
 *
 * 壳体（整合台 / 打包器）只读本契约枚举视图，不在页面内按 DOM 分支硬猜；
 * 产物存在性由裁决纯函数配合注入回调判定，契约层不直接读磁盘。
 */
export interface PanelViewDescriptor {
  /** 视图类型。 */
  readonly kind: PanelViewKind;
  /** 产物键（截图 / 栅格 / 实装路由），对齐条目 buildKey，供闭环回查。 */
  readonly artifactKey: string;
  /** 视图数据契约键：指向视图上下文里对应的栅格 / 快照字段。 */
  readonly dataKey: string;
  /** 产物取自上下文哪一组；缺省按 `kind` 推断。 */
  readonly source?: PanelViewSource;
  /** 视图缺失时的兜底文案；不给占位假图 / 假数据。 */
  readonly missingHint?: string;
}

/**
 * 视图产物取自上下文哪一组：
 * - `live`：实装宿主句柄（`context.live`）；
 * - `snapshot`：静态整图快照（`context.snapshot`）；
 * - `layout`：中立俯视 / 示意布局（`context.layout`）；
 * - `terrain`：地形场（`context.terrain`）；
 * - `raster`：栅格（`context.rasters[dataKey]`）；
 * - `metrics`：纯读数，无栅格无实装，产物恒在。
 */
export type PanelViewSource = 'live' | 'snapshot' | 'layout' | 'terrain' | 'raster' | 'metrics';

/** 不可直开条目的缺失原因。 */
export type PanelMissingReason =
  /** 静态产物不存在（未打包 / 产物路径错位）。 */
  | 'no-static-product'
  /** 需 dev server，当前只登记 dev 路由，未提供静态产物。 */
  | 'requires-dev-server'
  /** 仅无头探针，不产出可打开页面。 */
  | 'probe-only'
  /** 定位信息缺失 / 路径非法等裁决异常。 */
  | 'unreachable';

/**
 * 条目可用性：注册表结合磁盘状态裁决后的可展示结果。
 * - `ready`：可打开，带可访问 URL 与打开提示；
 * - `missing`：不可直开，带原因；
 * - `unreachable`：定位信息缺失 / 路径非法等裁决异常。
 */
export type PanelAvailability =
  | { readonly status: 'ready'; readonly url: string; readonly openLabel: string }
  | { readonly status: 'missing'; readonly reason: PanelMissingReason }
  | { readonly status: 'unreachable'; readonly reason: string };
