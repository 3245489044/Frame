/**
 * AudioKit 的声明层：只描述“声音长什么样”，不描述“怎么发声”。
 *
 * 换成数据（VoiceSpec）而不是代码的意义：音色可以像关卡配置一样被替换、被
 * 批量校验（id 唯一、时长合法），也可以在离线上下文里预烘成 AudioBuffer，
 * 运行时只剩 BufferSource 的复制，不占主线程。
 */

import type { ClipChannel, ClipChannelOptions } from "./clip.js";
import type { MusicDucker } from "./duck.js";
import type { MixGraph } from "./mix.js";
import type { MusicPlayer } from "./music.js";
import type { MusicStateMachine } from "./musicState.js";
import type { SpatialSource } from "./spatial.js";
import type { VoiceBudget, VoiceBudgetOptions } from "./voiceBudget.js";

export type NoiseFilter = 'lowpass' | 'highpass' | 'bandpass';

/** 一层过滤后的噪声脉冲。 */
export interface NoiseLayer {
  kind: 'noise';
  delay?: number;
  dur: number;
  filter: NoiseFilter;
  freq: number;
  /** 频率指数下滑到该值；不给则保持恒定。 */
  freqEnd?: number;
  q?: number;
  gain: number;
}

/** 一层振荡器，频率可指数下滑。 */
export interface ToneLayer {
  kind: 'tone';
  delay?: number;
  dur: number;
  freq: number;
  endFreq?: number;
  gain: number;
  wave?: OscillatorType;
}

/**
 * 带限噪声床：雨、风、机器轰鸣这类需要持续起伏的底噪。
 * smooth 是低通系数（越小越闷），flutter 是超慢起伏强度。
 */
export interface BedLayer {
  kind: 'bed';
  delay?: number;
  dur: number;
  smooth: number;
  flutter?: number;
  gain: number;
}

export type VoiceLayer = NoiseLayer | ToneLayer | BedLayer;

export interface VoiceSpec {
  id: string;
  /** 缓冲总长（秒），应覆盖最长一层。 */
  duration: number;
  layers: readonly VoiceLayer[];
  /**
   * 未烘完或烘焙失败时的实时兜底模板。
   * 不给就**安静地不发声**——默认塞一个 520Hz 方波会让"缺资产"听起来像
   * 电子蜂鸣，是最难排查的一类噪声；要兜底就显式声明。
   */
  fallback?: { wave?: OscillatorType; freq: number; peak?: number; dur?: number };
  /** 作为环境循环音播放时的参数；不给则该音色只能一次性播放。 */
  loop?: { filterHz: number; q?: number; gain: number; fadeIn?: number; fadeOut?: number };
  /**
   * 并发闸门：连射/密集脚步时防止节点无限堆积。
   * 两个条件都缺省即不限流（保持旧行为）。
   */
  limit?: { maxConcurrent?: number; minIntervalSeconds?: number };
  /**
   * 声部预算声明（voice limiting）：分组与优先级，缺省 group='default'、priority 取预算的 defaultPriority。
   * 优先级越大越重要；槽位吃紧时高优先级请求可以抢占优先级严格更低的在播声部。
   */
  budget?: { group?: string; priority?: number };
}

export interface ReverbOptions {
  seconds?: number;
  decay?: number;
  /** 湿声增益，0.34 约等于“有空间但不淹掉瞬态”。 */
  wet?: number;
}

/**
 * 音乐压低参数：事件驱动，不是信号侧链。
 *
 * 触发条件是"这一发 SFX 的合成峰值"，不是 dBFS——旧实现把它写成 12 再当成
 * 压缩器阈值用，语义与实现是对不上的。
 */
export interface MusicDuckingOptions {
  /** 压低幅度（0..1）：SFX 响起时音乐增益乘上的剩余比例，0.3 表示压到三成。 */
  duckGain?: number;
  /** attack 秒数：SFX 出现后多久压到目标值。 */
  attackSeconds?: number;
  /** hold 秒数：压住不放的时间；连射时窗口顺延，避免一下一下地喘。 */
  holdSeconds?: number;
  /** release 秒数：保持结束后多久回弹到基准增益。 */
  releaseSeconds?: number;
  /** 触发压低所需的最小瞬时峰值（0..1）；低于此值（脚步、雨声）不压。 */
  threshold?: number;
}

export interface MusicOptions {
  /** 默认交叉淡化秒数，可被 playTrack 入参覆盖。 */
  crossfade?: number;
  /** 状态机滞后与冷却参数。 */
  hysteresis?: HysteresisOptions;
  /** 音乐总线相对总音量的增益，(0,1]。 */
  musicGain?: number;
  /** SFX 瞬态时自动压低音乐的事件驱动 ducking；不传则不压。 */
  ducking?: MusicDuckingOptions;
}

/** 总线末端的软限幅；只在接近满刻度时介入，防多音叠加削波。 */
export interface LimiterOptions {
  /** dBFS，默认 -1。 */
  threshold?: number;
  ratio?: number;
  attack?: number;
  release?: number;
  knee?: number;
}

/**
 * 混音总线参数：这些数字决定"整体听起来多大声、多湿"，
 * 与具体音色无关，因此独立于 VoiceSpec。
 */
export interface MixOptions {
  /** 总音量（0..1）。 */
  volume?: number;
  /** 总线上限，给叠加留余量。 */
  masterGain?: number;
  dryGain?: number;
  /** 音乐总线增益；缺省跟随 MusicOptions.musicGain。 */
  musicGain?: number;
  reverb?: ReverbOptions | false;
  limiter?: LimiterOptions | false;
}

export interface KitOptions {
  voices: readonly VoiceSpec[];
  /** @deprecated 用 `mix.reverb`；保留仅为平滑迁移。 */
  reverb?: ReverbOptions | false;
  /** @deprecated 用 `mix.dryGain`；保留仅为平滑迁移。 */
  dryGain?: number;
  /** @deprecated 用 `mix.volume`；保留仅为平滑迁移。 */
  volume?: number;
  /** 总线拓扑参数（音量/干湿/限幅）。 */
  mix?: MixOptions;
  /** 噪声源长度（秒），需长于最长 noise 层的 delay + dur。 */
  noiseSeconds?: number;
  /** 注入离线渲染构造器，便于在无 WebAudio 的环境里替换。 */
  offline?: typeof OfflineAudioContext;
  /** Clip 资产通道选项（解码器注入等）。 */
  clips?: ClipChannelOptions;
  /** 空间化距离模型参数。 */
  spatial?: SpatialOptions;
  /** 音乐轨默认交叉淡化、状态机滞后与音乐总线增益。 */
  music?: MusicOptions;
  /** 声部预算（voice limiting）：全局 / 分组上限、默认优先级、虚拟语音开关；缺省不限（保持旧行为）。 */
  voiceBudget?: VoiceBudgetOptions;
}

export interface PlayOptions {
  gain?: number;
  rate?: number;
  pan?: number;
  /** 只走干声，用于 UI 之类不该被混响拖尾的提示音。 */
  dryOnly?: boolean;
  /** 本次播放的预算优先级（覆盖 VoiceSpec.budget.priority）；运行时 spawn 的音源用动态优先级时传。 */
  priority?: number;
}

// ---------------------------------------------------------------------------
// 资产通道（Clip）：解码缓存的采样素材，缺件时由调用方落回合成室。
// ---------------------------------------------------------------------------

export interface ClipPlayOptions {
  loop?: boolean;
  /** 循环区间（秒）；只在 loop 为真时生效，越界或倒置会被忽略。 */
  loopStart?: number;
  loopEnd?: number;
  rate?: number;
  offset?: number;
  gain?: number;
  /** 落点；缺省为 ClipChannel 构造时的输出。音乐 stem 必须传音乐总线。 */
  output?: AudioNode;
}

// ---------------------------------------------------------------------------
// 空间化：PannerNode 封装 + 距离模型；位置由调用方给，监听者由 kit 维护。
// ---------------------------------------------------------------------------

export type DistanceModel = 'linear' | 'inverse';

export interface SpatialOptions {
  model?: DistanceModel;
  /** 开始衰减的参考距离（米）。 */
  refDistance?: number;
  /** 满衰减距离（米）；linear 模型在此距离到增益下限。 */
  maxDistance?: number;
  rolloff?: number;
  /** 距离增益下限，避免远端完全无声。 */
  minGain?: number;
}

// ---------------------------------------------------------------------------
// 音乐：曲目 stem 分层 + 状态机。
// ---------------------------------------------------------------------------

export type MusicState = 'idle' | 'menu' | 'stealth' | 'combat' | 'extraction';

export interface StemSpec {
  id: string;
  /** 对应 ClipChannel 里的采样 id；null 表示该 stem 暂用占位。 */
  clip: string | null;
  gain?: number;
  fadeIn?: number;
  fadeOut?: number;
  /** 该层的循环区间（秒），覆盖曲目的 loopStart/loopEnd；烘焙产物整段即循环，通常不用填。 */
  loopStart?: number;
  loopEnd?: number;
}

export interface MusicTrackSpec {
  id: string;
  stems: readonly StemSpec[];
  /** 整轨增益（0..1），用于不同曲目之间的响度对齐。 */
  gain?: number;
  loopStart?: number;
  loopEnd?: number;
  bpm?: number;
}

export interface HysteresisOptions {
  /** 进入交火态需持续满足的秒数，避免擦枪走火立刻切歌。 */
  enterHoldSeconds: number;
  /** 退回潜入态需安静持续的秒数。 */
  exitHoldSeconds: number;
  /** 一次切换后的冷却秒数，冷却内拒绝反向抖动请求。 */
  cooldownSeconds: number;
  /**
   * 挂滞后窗口的状态对：`from>to` 形式。未列出的状态转移直切。
   * 缺省为潜入 ⇄ 交火一对；方向上“从潜入进交火”吃 enterHold，反向吃 exitHold。
   */
  pairs?: readonly string[];
  /** 进入交火一侧（`pairs` 里 from 端）的状态；决定哪一侧用 enterHold。 */
  enterStates?: readonly MusicState[];
}

export interface AudioKit {
  /** 全部音色烘完即 resolve；失败不 reject，播放时会走实时兜底。 */
  readonly ready: Promise<void>;
  has(id: string): boolean;
  play(id: string, options?: PlayOptions): void;
  /**
   * 运行时登记新音色（如运行时新增载具 / 设备音源）：立即预烘并加入与静态音色同一张声部预算表。
   * 重复 id 幂等返回；spec 不合法时 reject。
   */
  registerVoice(spec: VoiceSpec): Promise<void>;
  /** 切换环境循环音；传 null 淡出。 */
  ambience(id: string | null): void;
  setVolume(value: number): void;
  dispose(): void;
  /** 采样资产通道：解码缓存，缺件落回合成室。 */
  readonly clips: ClipChannel;
  /** 3D 声源封装。 */
  readonly spatial: SpatialSource;
  /** 音乐轨播放器。 */
  readonly music: MusicPlayer;
  /** 音乐状态机（纯逻辑，时钟外部注入）。 */
  readonly musicState: MusicStateMachine;
  /** 总线拓扑（master/dry/music/ambience/reverb），供诊断与二次接线。 */
  readonly mix: MixGraph;
  /** 事件驱动音乐压低；只在配置了 `music.ducking` 时真实动作。 */
  readonly ducker: MusicDucker;
  /** 声部预算与虚拟语音（voice limiting）：诊断读数与测试直接读它。 */
  readonly voiceBudget: VoiceBudget;
}
