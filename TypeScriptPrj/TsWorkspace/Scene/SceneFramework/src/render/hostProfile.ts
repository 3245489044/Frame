/**
 * 宿主渲染能力档位契约（引擎无关，零 THREE / DOM / fs）。
 *
 * 框架内核按 profile 解析出能力集；未启用的子系统不分配对象 / 渲染目标 / 贴图。
 * 三个档位对应三类宿主：
 * - `game-shell`：对局壳，完整表现栈；
 * - `probe`：离线隔离探针，最小环绕视口 + 必要表面合批；
 * - `studio`：面板 / 模型检视，工作室灯光 + 按需分层相机。
 *
 * 本文件只声明档位、能力位与纯解析函数；具体子系统的装配在 three 适配器层完成。
 */

/** 宿主档位标识。 */
export type RenderProfile = 'game-shell' | 'probe' | 'studio';

/** 阴影档位：预算窗口 / 基础投影 / 关闭。 */
export type ShadowProfile = 'budget' | 'basic' | 'off';

/** 光照口径：太阳直射 + 天空 IBL，或工作室多灯 + 环境 PMREM。 */
export type LightingProfile = 'studio' | 'sun';

/** 后处理链能力位；未启用的 pass 不创建材质 / RT，不进入调度顺序。 */
export interface PostPipelineCapabilities {
  readonly ssao: boolean;
  readonly volumetric: boolean;
  readonly bloom: boolean;
  readonly grade: boolean;
}

/** 宿主能力集：逐子系统声明启用项，构造期快照，运行期不动态插拔。 */
export interface RenderCapabilities {
  /** 平面反射（镜像相机 + 反射 RT + 反射 sink）。 */
  readonly reflection: boolean;
  /** 武器层双相机 / 视图层特效 / 法阵。 */
  readonly layeredWeaponCamera: boolean;
  /** 后处理链各 pass。 */
  readonly postPipeline: PostPipelineCapabilities;
  /** 自适应降档 / 动态分辨率调度。 */
  readonly adaptiveQuality: boolean;
  /** 天空环境贴图烘焙（sky IBL capture）。 */
  readonly skyEnvironmentBake: boolean;
  /** 阴影档位。 */
  readonly shadows: ShadowProfile;
  /** 距离雾。 */
  readonly fog: boolean;
  /** 光照口径。 */
  readonly lighting: LightingProfile;
  /** 程序化天空盒（天空 shader 网格 + 天空材质）。工作室检视用环境 PMREM，不挂程序化天空。 */
  readonly sky: boolean;
}

/** 对局壳：完整表现栈。 */
export const GAME_SHELL_CAPABILITIES: RenderCapabilities = {
  reflection: true,
  layeredWeaponCamera: true,
  postPipeline: { ssao: true, volumetric: true, bloom: true, grade: true },
  adaptiveQuality: true,
  skyEnvironmentBake: true,
  shadows: 'budget',
  fog: true,
  lighting: 'sun',
  sky: true,
};

/** 离线隔离探针：最小环绕视口，只保留基础光照 / 雾 / 天空 / 必要合批。 */
export const PROBE_CAPABILITIES: RenderCapabilities = {
  reflection: false,
  layeredWeaponCamera: false,
  postPipeline: { ssao: false, volumetric: false, bloom: false, grade: false },
  adaptiveQuality: false,
  skyEnvironmentBake: false,
  shadows: 'basic',
  fog: true,
  lighting: 'sun',
  sky: true,
};

/** 面板 / 模型检视：工作室灯光 + 环境 PMREM；分层相机按需挂载，默认不挂。 */
export const STUDIO_CAPABILITIES: RenderCapabilities = {
  reflection: false,
  layeredWeaponCamera: false,
  postPipeline: { ssao: false, volumetric: false, bloom: false, grade: false },
  adaptiveQuality: false,
  skyEnvironmentBake: false,
  shadows: 'basic',
  fog: false,
  lighting: 'studio',
  sky: false,
};

/** 档位 → 能力集映射表；解析结果为只读快照。 */
const PROFILE_CAPABILITIES: Readonly<Record<RenderProfile, RenderCapabilities>> = {
  'game-shell': GAME_SHELL_CAPABILITIES,
  probe: PROBE_CAPABILITIES,
  studio: STUDIO_CAPABILITIES,
};

/** 按档位解析能力集；未知档位回退对局壳完整栈，保证老调用方行为不变。 */
export function resolveCapabilities(profile: RenderProfile): RenderCapabilities {
  return PROFILE_CAPABILITIES[profile] ?? GAME_SHELL_CAPABILITIES;
}

/**
 * 视口契约（中立数值口径；three 适配器据此写相机投影 / 渲染器画布 / 后处理 RT）。
 * 容器是唯一视口来源；窗口尺寸只在容器尚未布局（0）时兜底。
 */
export interface ViewportSize {
  /** CSS 像素宽；视口未就绪时为 0（不再兜底到 1）。 */
  readonly width: number;
  /** CSS 像素高；视口未就绪时为 0（不再兜底到 1）。 */
  readonly height: number;
  /** 宽 / 高；未就绪时取安全值 1，避免 0 除。 */
  readonly aspect: number;
  /** 像素比（已按档位 / DPR / 分辨率倍率收口）。 */
  readonly pixelRatio: number;
  /**
   * 视口是否已就绪：容器与窗口都未提供有效正尺寸时为 `false`。
   * 未就绪时适配层不应把画布压成 1×1，应跳过渲染目标写入，待尺寸就绪后由观察器 /
   * 窗口 resize 回调二次同步。
   */
  readonly ready: boolean;
}
