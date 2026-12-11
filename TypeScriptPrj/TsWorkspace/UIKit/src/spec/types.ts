/**
 * UiKit 声明层：**界面的结构、样式、数据绑定都是数据，不是 DOM 操作代码**。
 *
 * 与 SceneBake 同构，只是烘焙产物从 GLB 换成「绘制帧」：
 *
 * | 建模侧 | UI 侧 |
 * | --- | --- |
 * | `scene-recipe/v1` 配方 | `ui-screen/v1` 屏配方 |
 * | `nodes` + `params` | `kind` 节点树 + 布局/样式字段 |
 * | `materials` / 表面预设 | `ui-theme/v1` token 表（色/间距/字级/圆角） |
 * | `@node.param.0` 派生表达式 | `bind` 数据路径 + `{path}` 模板 |
 * | `plan → bake → preview → check` | `layout → paint → preview → gates` |
 * | `preview.png` / `report.json` | `preview.html` / `report.json` |
 *
 * 三条硬约束：
 * 1. **布局是纯函数**：同配方 + 同数据 + 同视口 → 同一串帧（含哈希），可在 Node 里跑测试，
 *    不依赖浏览器；DOM 只是把帧落地的一层适配器。
 * 2. **文案不写进配方**：文字一律走 `bind`（运行时数据）或 `template`（数据插值）；
 *    需要 i18n 时由宿主传 `translate`。配方里写死中文意味着换语言要改结构。
 * 3. **禁止在配方里表达"像素魔法数"**：间距/字号/颜色只能引用 token，字面量只留给
 *    一次性尺寸（如面板宽度 620）。手写 px 会在多视口门禁里立刻暴露。
 */

/** 长度：数字 = px；`'fill'` = 吃掉父容器主轴剩余；`'50%'` = 父容器内容区百分比；`'auto'` = 内容尺寸。 */
export type Length = number | string;

/** 数据路径，按 `.` 取值：`hp`、`loot.stacks`、`item.rarity`。保留命名空间 `$viewport` / `$screen` 由布局注入。 */
export type Bind = string;

/** 数值绑定：静态数字，或按数据取值后再缩放/偏移（如 `$viewport.h × 0.18`）。 */
export type UiNumberRef = number | UiNumberBinding;

export interface UiNumberBinding {
  readonly bind: Bind;
  readonly scale?: number;
  readonly offset?: number;
  readonly fallback?: number;
}

/** 颜色：token 名（`accent`）/ 字面量（`#79e2c4`、`rgba(… )`）/ 按数据映射（稀有度着色）。 */
export type ColorToken = string | ColorMap;

/**
 * 背景图：静态 URL，或按数据取值（列表里每条数据带自己的图标）。
 * 与颜色不同，这里不做 token 映射——图标是资源，不是主题色。
 */
export type ImageRef = string | ImageBinding;

export interface ImageBinding {
  readonly bind: Bind;
  readonly fallback?: string;
}

export interface ColorMap {
  readonly bind: Bind;
  readonly map: Readonly<Record<string, string>>;
  readonly fallback?: string;
}

/** 字级 token：字号/行高/字重/字距/字体族。 */
export interface UiTypeToken {
  readonly size: number;
  /** 行高，缺省 = size × 1.4。 */
  readonly line?: number;
  readonly weight?: number;
  /** em 单位字距（0.2 = 0.2em）。 */
  readonly spacing?: number;
  readonly family?: string;
}

/** 主题：全仓唯一的色/距/字级来源；等价于建模侧的材质表。 */
export interface UiTheme {
  readonly schema: 'ui-theme/v1';
  readonly id: string;
  /** 默认字体族；type token 可覆盖。 */
  readonly font: string;
  readonly colors: Readonly<Record<string, string>>;
  /** 间距刻度（px），配方用 `sp:2` 引用。 */
  readonly space: readonly number[];
  readonly type: Readonly<Record<string, UiTypeToken>>;
  /** 圆角刻度（px），配方用 `rad:1` 引用。 */
  readonly radius: readonly number[];
  /** 描边宽度刻度（px），配方用 `line:0` 引用。 */
  readonly stroke: readonly number[];
  readonly shadow?: Readonly<Record<string, string>>;
  /** 文字阴影 token（HUD 叠在 3D 世界之上时用）。 */
  readonly textShadow?: Readonly<Record<string, string>>;
}

/** 节点样式。所有字段可被 `states` 覆盖。 */
export interface UiStyle {
  readonly bg?: ColorToken;
  readonly color?: ColorToken;
  readonly border?: ColorToken;
  readonly borderWidth?: number;
  readonly radius?: Length;
  readonly opacity?: UiNumberRef;
  /** 字级 token 名。 */
  readonly font?: string;
  readonly weight?: number;
  /** em 字距，覆盖字级里的值。 */
  readonly spacing?: number;
  readonly align?: 'left' | 'center' | 'right';
  /** 阴影 token 名（盒阴影）。 */
  readonly shadow?: string;
  /** 文字阴影 token 名。 */
  readonly textShadow?: string;
  /** 进度条已填充部分的颜色。 */
  readonly fill?: ColorToken;
  /** 进度条底槽颜色。 */
  readonly track?: ColorToken;
  readonly pointer?: 'auto' | 'none';
  readonly cursor?: string;
  readonly uppercase?: boolean;
  readonly ellipsis?: boolean;
  readonly clip?: boolean;
  /** 过渡时长（ms）；绘制层只写目标值，浏览器负责补间。 */
  readonly transition?: number;
  /**
   * 背景图：`data:` / `http(s):` URL。物品图标、切图纹理都走它，
   * 不引入 `img` 帧——图片仍是矩形的背景，布局与文字排版不受影响。
   */
  readonly image?: ImageRef;
  /** `cover` 铺满裁切（缺省），`contain` 完整放进框内。 */
  readonly imageFit?: 'cover' | 'contain';
  /**
   * 旋转/缩放（2D 仿射，绕锚点）。可以写在容器上：祖先变换会累计到子帧的
   * 世界包围盒里，门禁仍按真实几何判定（见 `layout/transform.ts` 的双盒子说明）。
   */
  readonly transform?: UiTransformStyle;
}

/**
 * 设计尺寸自适应：把节点自身矩形当**摆放槽**，子树改在 `w × h` 这组设计坐标里排版，
 * 再用一次绕中心缩放把设计盒子贴回槽里。
 *
 * 用途：一张 512×880 画的立绘骨架，塞进 HUD 小头像（96×160）和大立绘（420×720）时
 * 不必写两份配方、也不必在配方里手算倍数——倍数由槽位算出来。
 */
export interface UiFitSpec {
  readonly w: number;
  readonly h: number;
  /** `contain`：完整放进（缺省）；`cover`：铺满槽位，超出部分由槽位裁。 */
  readonly mode?: 'contain' | 'cover';
}

/** 变换锚点：九宫格简写，或 0..1 的比例坐标。 */
export type UiTransformOrigin = 'center' | 'top-left' | 'top' | 'bottom' | { readonly x: number; readonly y: number };

export interface UiTransformStyle {
  /** 顺时针角度（deg）。负值为逆时针。 */
  readonly rotate?: UiNumberRef;
  /** 等比缩放倍数；`1` 等于不缩放。 */
  readonly scale?: UiNumberRef;
  /** 锚点，缺省 `center`。 */
  readonly origin?: UiTransformOrigin;
}

/** 文字内容：`literal` / `bind` / `template` / `key` 四选一（template 优先）。 */
export interface UiTextSpec {
  readonly literal?: string;
  readonly bind?: Bind;
  /** i18n 键，由宿主 `translate` 解析。 */
  readonly key?: string;
  /** `'{name} ×{qty}'`：花括号里是数据路径，原地插值。 */
  readonly template?: string;
  readonly format?: 'int' | 'clock' | 'pad2' | 'percent' | 'fixed1' | 'ratio';
  readonly prefix?: string;
  readonly suffix?: string;
  /** 按宽度折行；缺省单行（超出由 `ellipsis` 截断）。 */
  readonly wrap?: boolean;
  readonly maxLines?: number;
}

/** 可见性/状态条件：多个字段同时成立才算成立。 */
export interface UiCondition {
  readonly path: Bind;
  readonly eq?: unknown;
  readonly ne?: unknown;
  readonly gt?: number;
  readonly lt?: number;
  readonly truthy?: boolean;
  readonly in?: readonly unknown[];
  readonly not?: UiCondition;
}

/** 具名状态：条件成立时把 `style` 叠在基础样式上，按声明顺序后者胜。 */
export interface UiState {
  readonly when: UiCondition;
  readonly style?: UiStyle;
}

export type UiNodeKind =
  | 'box'
  | 'text'
  | 'bar'
  | 'rule'
  | 'list'
  | 'grid'
  | 'button'
  | 'input'
  | 'select'
  | 'spacer';

/** overlay 子节点的九宫格锚点；`dx/dy` 是锚定后的像素偏移。 */
export interface UiAnchor {
  readonly x?: 'left' | 'center' | 'right';
  readonly y?: 'top' | 'center' | 'bottom';
  readonly dx?: UiNumberRef;
  readonly dy?: UiNumberRef;
}

/** 数据列表：`bind` 指向数组，`item` 是单条模板（在模板里用 `item.*` 取字段）。 */
export interface UiRepeat {
  readonly bind: Bind;
  readonly item: UiNode;
  /** 稳定键，取 `item` 里的字段；缺省用下标。 */
  readonly key?: Bind;
  /** 空列表时显示的文案。 */
  readonly empty?: UiTextSpec;
}

export interface UiGridSpec {
  /** 固定列数；缺省按 `minCell` 自适应。可按数据绑定（容器 4×3 / 3×3 共用一族配方）。 */
  readonly columns?: number | UiNumberRef;
  /** 固定行数；只对按格定位（`place`）有意义。可按数据绑定。 */
  readonly rows?: number | UiNumberRef;
  readonly minCell?: number;
  readonly cellHeight?: number;
  readonly gap?: Length;
  /** 每条数据里的落格路径（`{x,y,w,h}`，格坐标与跨格数）。给了它就不再按顺序铺格。 */
  readonly place?: Bind;
  /** 在网格帧上画格线（一条 repeating-linear-gradient，不生成逐格帧）。 */
  readonly showCells?: boolean;
  /** 格线颜色 token；缺省 `lineSoft`。 */
  readonly cellColor?: ColorToken;
}

/** 固定网格里的一块落位（格坐标 + 跨格数），由 `grid.place` 从数据取出。 */
export interface UiGridPlace {
  readonly x: number;
  readonly y: number;
  readonly w: number;
  readonly h: number;
}

export interface UiBarSpec {
  /** 0..1 的比例（`max` 缺省 1）。 */
  readonly value: Bind;
  readonly max?: number | Bind;
  readonly thickness?: number;
}

export interface UiOption {
  readonly value: string;
  readonly label: string;
}

export interface UiControlSpec {
  /** 动作名，绘制后经 `onAction(action, value)` 回来；不再给每个按钮绑一次监听。 */
  readonly action: string;
  /** 动作名来自数据（菜单按钮、枪械页签这类重复项）：取不到时回退 `action`。 */
  readonly actionBind?: Bind;
  readonly value?: Bind;
  readonly kind?: 'text' | 'range' | 'select';
  readonly options?: readonly UiOption[];
  /** 选项来自数据（数组元素 `{value,label}`），优先于静态 `options`。 */
  readonly optionsBind?: Bind;
  readonly min?: number;
  readonly max?: number;
  readonly step?: number;
  readonly placeholder?: string;
  /** 占位文案来自数据（配方不写死文案）。 */
  readonly placeholderBind?: Bind;
  /** 条件成立时控件禁用：不发光、不派发动件。 */
  readonly disabledWhen?: UiCondition;
}

/** 任意节点上的交互：卡片、槽位行、页签不必先变成 button。 */
export interface UiInteraction {
  readonly action: string;
  readonly actionBind?: Bind;
  /** 数据路径；值会写进 `data-ui-value` 并随指针/点击回传。 */
  readonly value?: Bind;
  /** 允许拖动：指针按下期间派发 down/move/up/cancel。 */
  readonly drag?: boolean;
  readonly disabledWhen?: UiCondition;
}

/** 响应式覆盖：视口条件成立时按声明顺序覆盖布局/样式字段。 */
export interface UiResponsive extends Partial<Omit<UiNode, 'id' | 'responsive'>> {
  readonly when: UiCondition;
}

export interface UiNode {
  /** 同屏唯一；重复项由框架加 `#下标` 派生出唯一绘制键。 */
  readonly id: string;
  /**
   * 引用组件：声明后本节点被组件模板替换，`params` 做参数插值、`slots`/`children` 填槽。
   * 展开发生在校验与布局之前，运行期与烘焙看到的是同一棵展开后的树。
   */
  readonly use?: string;
  /**
   * 引用部件组（`layers/*.json` 里的一具骨架）：展开成「overlay 子树 + fit」，
   * 部件位置都在骨架的设计坐标里。展开同样发生在布局之前，运行期只需给 `layers` 表。
   */
  readonly layer?: string;
  /**
   * 节点脱离父容器排版（绝对落位、不贡献父尺寸）。骨架部件自动带这个标记：
   * 关节件本来就该伸出父件的框，门禁不能把"小腿伸出大腿框"当布局溢出。
   */
  readonly outOfFlow?: boolean;
  /** 骨架姿势：部件 id → 绕该部件支点的角度增量 / 隐藏。只对 `layer` 节点有意义。 */
  readonly pose?: UiRigPoses;
  /** 设计尺寸自适应：自身矩形是摆放槽，子树在这组设计坐标里排（见 `place()`）。 */
  readonly fit?: UiFitSpec;
  /** 组件参数：模板里用 `{{name}}` 取值；整串命中时保留原始类型（数字/对象）。 */
  readonly params?: Readonly<Record<string, unknown>>;
  /** 具名插槽内容；`children` 等价于 `slots.body`。 */
  readonly slots?: Readonly<Record<string, readonly UiNode[]>>;
  /** 模板侧的槽位占位：`{ "slot": "body" }` 会被替换成实例传进来的节点。 */
  readonly slot?: string;
  readonly kind?: UiNodeKind;
  /** 语义角色，仅用于排查与门禁归组（`panel`/`stat`/`label` …）。 */
  readonly role?: string;
  /** 无障碍标签，取数据路径（输入控件没有可见 label 时用）。 */
  readonly ariaLabel?: Bind;
  readonly flow?: 'row' | 'column' | 'overlay';
  readonly gap?: Length;
  /** 内边距：单值 = 四边；数组按 CSS 顺序 `[上, 右, 下, 左]`。 */
  readonly padding?: Length | readonly [Length, Length, Length, Length];
  readonly align?: 'start' | 'center' | 'end' | 'stretch';
  readonly justify?: 'start' | 'center' | 'end' | 'between';
  readonly width?: Length;
  readonly height?: Length;
  /** 主轴剩余空间的权重；`0` = 不参与分配。 */
  readonly grow?: number;
  readonly minWidth?: Length;
  readonly maxWidth?: Length;
  readonly minHeight?: Length;
  readonly maxHeight?: Length;
  readonly anchor?: UiAnchor;
  /** overlay 子节点的左上角偏移（无锚点时生效）；数值可按数据绑定。 */
  readonly offset?: { readonly x?: UiNumberRef; readonly y?: UiNumberRef };
  /** 同层叠放顺序；越大越上。 */
  readonly z?: number;
  /** 按视口条件覆盖布局字段；不复制子树即可做窄屏单列。 */
  readonly responsive?: readonly UiResponsive[];
  /** 滚动容器：帧本身固定，内容超出后由 DOM 滚动（门禁跳过其后代）。 */
  readonly scroll?: 'y' | 'x' | 'both';
  /** 任意节点的点击/拖动语义；门禁把它当可交互区域。 */
  readonly interaction?: UiInteraction;
  readonly style?: UiStyle;
  readonly states?: Readonly<Record<string, UiState>>;
  readonly visibleWhen?: UiCondition;
  readonly text?: UiTextSpec;
  readonly bar?: UiBarSpec;
  readonly repeat?: UiRepeat;
  readonly grid?: UiGridSpec;
  readonly control?: UiControlSpec;
  readonly children?: readonly UiNode[];
}

export type UiData = Readonly<Record<string, unknown>>;

export interface UiBudget {
  /** 单屏节点上限；超了在门禁里报 `ui/budget`。 */
  readonly nodes?: number;
  /** 单屏绘制帧上限；超了在门禁里报 `ui/frame-budget`。缺省 260。 */
  readonly frames?: number;
}

/** 一屏 = 一个配方文件。`fixtures` 是门禁与预览用的命名数据样本。 */
export interface UiScreen {
  readonly schema: 'ui-screen/v1';
  readonly id: string;
  /** 必须与主题 id 一致；换主题必须显式改配方，避免"看起来像换了皮"。 */
  readonly theme: string;
  readonly layer?: 'hud' | 'overlay';
  readonly pointer?: 'auto' | 'none';
  readonly root: UiNode;
  readonly budget?: UiBudget;
  readonly fixtures?: Readonly<Record<string, UiData>>;
  /**
   * 图片资源表：id → `data:`/`http(s):` URL。节点或夹具里写 `asset:<id>` 即引用这里的一条，
   * 引擎在布局时替换成真 URL。目的是让同一张图在屏内（甚至跨屏）只存一份。
   */
  readonly assets?: UiAssets;
}

/** 资源表：键是 `asset:` 后面的 id，值是可直接塞进 `<img src>` 的 URL。 */
export type UiAssets = Readonly<Record<string, string>>;

/**
 * 组件：一段可参数化的节点模板。等价于建模侧的 `components/*.json` 装配件。
 *
 * 约束：模板里只允许 `{{param}}` 插值、`{ "slot": "name" }` 占位，
 * **不允许**读数据（`bind`）以外的运行时逻辑——组件是结构复用，不是脚本。
 */
export interface UiComponent {
  readonly schema?: 'ui-component/v1';
  readonly id: string;
  /** 参数默认值；实例 `params` 覆盖它。 */
  readonly params?: Readonly<Record<string, unknown>>;
  readonly root: UiNode;
}

/** 组件表：键是 `use` 里写的名字。 */
export type UiComponents = Readonly<Record<string, UiComponent>>;

/**
 * 骨架的一件：一个部件 = 一块图（或纯色占位）+ 在设计坐标里的位置、尺寸、旋转支点。
 *
 * 与组件的区别：组件是**结构**复用（列表、面板），骨架是**一张画的解剖**
 * （头/躯干/上臂/前臂/裙/袜）。同一具骨架在不同槽位复用时靠 `fit` 缩放，
 * 不需要为每个尺寸重写坐标。
 */
export interface UiRigPart {
  readonly id: string;
  /** 部件图：`asset:<id>` 或 `data:`/`http(s):`。没有图时可用 `color` 占位（骨架阶段）。 */
  readonly asset?: string;
  /** 占位色：token 名或字面量。没有素材时先摆色块，之后换成 `asset` 即可。 */
  readonly color?: ColorToken;
  /** 部件左上角（设计坐标）。 */
  readonly at: { readonly x: number; readonly y: number };
  readonly size: { readonly w: number; readonly h: number };
  /**
   * 父部件：本件挂在它下面，跟着它转（靴子跟小腿、手跟前臂、刘海跟头）。
   *
   * `at` 仍写**设计坐标**（不是父局部坐标）——作者只画一张解剖图，
   * 展开时引擎减去父位置，换算成父局部偏移。缺省是根级部件。
   */
  readonly parent?: string;
  /** 旋转支点：0..1 相对部件框（肩/肘/髋/膝）。缺省中心。 */
  readonly pivot?: { readonly x: number; readonly y: number };
  /** 静态角度（deg）：摆姿势写在骨架里，动作角度由实例的 `style.transform` 叠。 */
  readonly rotate?: number;
  /** 叠放顺序：越大越上（头发在脸之上、裙在腿之上）。 */
  readonly z?: number;
  readonly radius?: Length;
  readonly opacity?: number;
  /** 变体：条件不成立时这件不画（换表情/换装备）。条件读屏的数据，骨架里不写死文案。 */
  readonly when?: UiCondition;
}

/**
 * 一具骨架 = 一个 `layers/<id>.json`。
 *
 * 类型名用 `UiRig` 而不是 `UiLayer`：舞台那边的 `UiLayer` 已经占用了"z 轴层"
 * 这个含义（hud/overlay/panel/system），两者混在一个导出面里会读错。
 *
 * 刻意不做嵌套骨架：叠加层（表情、武器）由屏里再放一个 `layer` 节点表达，
 * 比"骨架里再引用骨架"好读，也不会出现循环引用。
 */
export interface UiRig {
  readonly schema: 'ui-rig/v1';
  readonly id: string;
  /** 设计尺寸：部件坐标的坐标系，也是 `fit` 的基准。 */
  readonly design: { readonly w: number; readonly h: number };
  /** 骨架锚点（设计坐标）：整具骨架旋转/缩放时的支点，通常取脚底或握点。 */
  readonly pivot?: { readonly x: number; readonly y: number };
  readonly parts: readonly UiRigPart[];
}

/** 骨架表：键是 `layer` 里写的名字。 */
export type UiRigs = Readonly<Record<string, UiRig>>;

/**
 * 摆在某个部件上的姿势增量：绕该部件自己的 `pivot` 再转多少度。
 *
 * 为什么姿势留在实例上：骨架文件是"解剖"，`pose` 是"这一帧的动作"。
 * 同一具骨架在屏里出现两次（站姿 / 行走），只差一个 `pose` 表。
 */
export interface UiRigPose {
  /** 在骨架静态角度上叠加的角度（deg）。 */
  readonly rotate?: number;
  /** 这件不画（卸装备、断肢、低头藏脸）。 */
  readonly hide?: boolean;
}

/** 实例的姿势表：部件 id → 增量。 */
export type UiRigPoses = Readonly<Record<string, UiRigPose>>;

export interface UiRect {
  readonly x: number;
  readonly y: number;
  readonly w: number;
  readonly h: number;
}

/** 落地样式：token 已解析成具体数值，绘制层不再认识主题。 */
export interface UiPaintStyle {
  readonly bg?: string;
  readonly color?: string;
  readonly borderColor?: string;
  readonly borderWidth?: number;
  readonly radius?: number;
  readonly opacity?: number;
  readonly fontSize?: number;
  readonly lineHeight?: number;
  readonly fontWeight?: number;
  readonly letterSpacing?: number;
  readonly fontFamily?: string;
  readonly align?: 'left' | 'center' | 'right';
  readonly shadow?: string;
  readonly fill?: string;
  readonly track?: string;
  readonly pointerEvents?: 'auto' | 'none';
  readonly cursor?: string;
  readonly uppercase?: boolean;
  readonly ellipsis?: boolean;
  readonly clip?: boolean;
  readonly transition?: number;
  readonly textShadow?: string;
  /** 背景图 URL（已就绪，绘制层直接用）。 */
  readonly image?: string;
  readonly imageFit?: 'cover' | 'contain';
  /** 网格格线（只对 `grid.showCells` 生效）：由绘制层画成背景渐变。 */
  readonly grid?: { readonly cellW: number; readonly cellH: number; readonly gap: number; readonly color: string };
  /** 已解析的变换：角度、倍数、锚点比例。几何与 CSS 都从这里取，不再回读配方。 */
  readonly transform?: UiResolvedTransform;
}

/** 解析后的变换：`ox/oy` 是 0..1 的锚点比例（相对自身边框盒）。 */
export interface UiResolvedTransform {
  readonly rotate: number;
  readonly scale: number;
  readonly ox: number;
  readonly oy: number;
}

/** 一张绘制帧 = 一个绝对矩形 + 一份落地样式；DOM 与预览页都只消费它。 */
export interface UiFrame {
  /** 唯一绘制键（DOM key / 静态页 id）。 */
  readonly key: string;
  /** 所属节点 id（重复项会重复，排查用）。 */
  readonly node: string;
  readonly parent: string | null;
  readonly tag: 'div' | 'span' | 'button' | 'input' | 'select';
  /** 绘制顺序，同时用于 z-index。 */
  readonly order: number;
  readonly rect: UiRect;
  /**
   * **含全部祖先变换**的轴对齐包围盒（世界坐标）。出屏、兄弟重叠、命中尺寸读它；
   * 没有变换链时不写（门禁因此对未变换节点零开销）。
   */
  readonly bounds?: UiRect;
  /**
   * **只含自身变换**的轴对齐包围盒（父局部坐标）。溢出父容器读它——CSS 的
   * `overflow:hidden` 就是在父的局部坐标系里剪的，用世界坐标会误判。
   */
  readonly localBounds?: UiRect;
  /** 容器内容区（border box 去掉 padding）；叶子等于 rect。 */
  readonly inner: UiRect;
  /** 叶子节点的内边距，绘制层据此把文字缩进（容器已按 inner 摆子节点，不再重复）。 */
  readonly pad?: readonly [number, number, number, number];
  readonly style: UiPaintStyle;
  readonly text?: string;
  readonly attrs?: Readonly<Record<string, string>>;
  readonly control?: UiControl;
  readonly interaction?: UiFrameInteraction;
  readonly kind: UiNodeKind;
  /** 滚动方向；DOM 据此设 overflow。 */
  readonly scroll?: 'y' | 'x' | 'both';
  /** 固定网格里的落位（门禁用它查压格）。 */
  readonly gridPlace?: UiGridPlace;
  /** 文本因 maxLines 被截断（末行已补省略号）。 */
  readonly truncated?: boolean;
  /**
   * 脱离父容器排版：绝对落位、不参与父尺寸，因此**越出父框不算缺陷**。
   * 骨架部件就是这种（小腿本来就要伸出大腿的框），门禁据它跳过 `ui/overflow`。
   */
  readonly outOfFlow?: boolean;
}

export interface UiControl {
  readonly action: string;
  readonly kind: 'button' | 'text' | 'range' | 'select';
  readonly value?: string | number;
  readonly min?: number;
  readonly max?: number;
  readonly step?: number;
  readonly placeholder?: string;
  readonly options?: readonly UiOption[];
  readonly disabled?: boolean;
}

/** 落地到帧上的交互：动作已解析，值已从数据取出。 */
export interface UiFrameInteraction {
  readonly action: string;
  readonly value?: string | number;
  readonly drag?: boolean;
}

export type UiActionEvent = 'click' | 'dblclick' | 'input' | 'change';

export interface UiActionMeta {
  readonly event: UiActionEvent;
}

export type UiPointerPhase = 'down' | 'move' | 'up' | 'cancel';

export interface UiPointerEvent {
  readonly action: string;
  readonly value?: string | number;
  readonly phase: UiPointerPhase;
  readonly clientX: number;
  readonly clientY: number;
  readonly pointerId: number;
  readonly pointerType: string;
  readonly button: number;
  readonly frame: UiFrame;
}

export type UiSeverity = 'fail' | 'warn';

/** 门禁条目：code 与 SceneBake 的 `check/*` 同构，便于统一读结论。 */
export interface UiIssue {
  readonly code: string;
  readonly severity: UiSeverity;
  readonly screen: string;
  readonly node?: string;
  readonly detail: string;
}

export type UiVerdict = 'pass' | 'warn' | 'fail';

/** 烘焙产物：一屏在某一视口下的全部绘制帧 + 门禁结论。 */
export interface UiPlan {
  readonly screen: string;
  readonly theme: string;
  readonly viewport: { readonly w: number; readonly h: number };
  readonly frames: readonly UiFrame[];
  readonly issues: readonly UiIssue[];
  readonly verdict: UiVerdict;
  /** 内容哈希（帧序列 + 视口 + 屏 id），同输入必须同哈希。 */
  readonly hash: string;
}

export interface UiMeasureFont {
  readonly size: number;
  readonly weight: number;
  readonly family: string;
  readonly spacing: number;
}

/** 文本度量：默认等宽估算；浏览器里换成 canvas 实测（见 `dom.ts`）。 */
export type UiMeasure = (text: string, font: UiMeasureFont) => number;