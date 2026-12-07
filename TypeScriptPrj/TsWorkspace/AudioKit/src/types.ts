/**
 * AudioKit 的声明层：只描述“声音长什么样”，不描述“怎么发声”。
 *
 * 换成数据（VoiceSpec）而不是代码的意义：音色可以像关卡配置一样被替换、被
 * 批量校验（id 唯一、时长合法），也可以在离线上下文里预烘成 AudioBuffer，
 * 运行时只剩 BufferSource 的复制，不占主线程。
 */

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
  /** 未烘完或烘焙失败时的实时兜底：单振荡器短音。 */
  fallback?: { wave?: OscillatorType; freq: number; peak?: number; dur?: number };
  /** 作为环境循环音播放时的参数；不给则该音色只能一次性播放。 */
  loop?: { filterHz: number; q?: number; gain: number; fadeIn?: number; fadeOut?: number };
}

export interface ReverbOptions {
  seconds?: number;
  decay?: number;
  /** 湿声增益，0.34 约等于“有空间但不淹掉瞬态”。 */
  wet?: number;
}

export interface KitOptions {
  voices: readonly VoiceSpec[];
  /** 传 false 关闭卷积混响（低端机/小游戏）。 */
  reverb?: ReverbOptions | false;
  dryGain?: number;
  volume?: number;
  /** 噪声源长度（秒），需长于最长 noise 层的 delay + dur。 */
  noiseSeconds?: number;
  /** 注入离线渲染构造器，便于在无 WebAudio 的环境里替换。 */
  offline?: typeof OfflineAudioContext;
}

export interface PlayOptions {
  gain?: number;
  rate?: number;
  pan?: number;
  /** 只走干声，用于 UI 之类不该被混响拖尾的提示音。 */
  dryOnly?: boolean;
}

export interface AudioKit {
  /** 全部音色烘完即 resolve；失败不 reject，播放时会走实时兜底。 */
  readonly ready: Promise<void>;
  has(id: string): boolean;
  play(id: string, options?: PlayOptions): void;
  /** 切换环境循环音；传 null 淡出。 */
  ambience(id: string | null): void;
  setVolume(value: number): void;
  dispose(): void;
}
