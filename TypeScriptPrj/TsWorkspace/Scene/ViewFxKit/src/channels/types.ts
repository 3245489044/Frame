/**
 * 特效材质通道分类与深度/排序策略。
 *
 * 三类通道对应渲染器的提交队列：
 * - opaque：不透明，写深度，先提交；
 * - alphaTest：镂空裁剪（铁丝网/笼网/贴标），写深度；
 * - transparent：半透明叠加（焰/烟/光效），不写深度，后提交。
 *
 * 框架给出每类通道的默认深度写、深度测试、renderOrder 区间，
 * 项目侧新增特效只需选通道 kind，不再逐材质重复判断。
 */

/** 材质通道。 */
export type MaterialChannel = 'opaque' | 'alphaTest' | 'transparent';

/** 混合模式（与 THREE.Blending 数值对齐的等价标记）。 */
export type BlendMode = 'normal' | 'additive' | 'subtractive';

/** 一个特效/材质的通道策略描述。 */
export interface ChannelPolicy {
  readonly channel: MaterialChannel;
  /** 是否写深度缓冲。 */
  readonly depthWrite: boolean;
  /** 是否测试深度缓冲。 */
  readonly depthTest: boolean;
  /** alphaTest 裁剪阈值（0 = 不裁剪）。 */
  readonly alphaTest: number;
  /** 混合模式。 */
  readonly blending: BlendMode;
  /** renderOrder 基准。 */
  readonly renderOrder: number;
  /** 是否参与世界雾。 */
  readonly fog: boolean;
}

/** 通道默认策略表。 */
export const CHANNEL_POLICIES: Record<MaterialChannel, ChannelPolicy> = {
  opaque: {
    channel: 'opaque',
    depthWrite: true,
    depthTest: true,
    alphaTest: 0,
    blending: 'normal',
    renderOrder: 10,
    fog: true,
  },
  alphaTest: {
    channel: 'alphaTest',
    depthWrite: true,
    depthTest: true,
    alphaTest: 0.3,
    blending: 'normal',
    renderOrder: 11,
    fog: true,
  },
  transparent: {
    channel: 'transparent',
    depthWrite: false,
    depthTest: true,
    alphaTest: 0,
    blending: 'additive',
    renderOrder: 20,
    fog: false,
  },
};

/** 特效种类标识 → 通道策略。框架内置常见视图特效，项目侧可覆盖/扩展。 */
export type FxKind = 'muzzle' | 'smoke' | 'shell' | 'tracer' | 'ring' | 'glow';

/** 特效通道描述：种类 + 可覆盖的策略项。 */
export interface FxDescriptor {
  readonly kind: FxKind | string;
  readonly channel: MaterialChannel;
  readonly depthWrite?: boolean;
  readonly depthTest?: boolean;
  readonly alphaTest?: number;
  readonly blending?: BlendMode;
  readonly renderOrder?: number;
  readonly fog?: boolean;
}
