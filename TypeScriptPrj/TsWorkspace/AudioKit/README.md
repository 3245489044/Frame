# AudioKit

与业务无关的音效合成层，零三方依赖（不依赖 `three`，也不依赖任何框架包），只要宿主注入 `OfflineAudioContext` 与 `AudioContext` 就能用。

包从 `Product\SaltlineExtract` 的 `audio/audio.ts` 提取而来：原实现把"怎么合成"和"什么时候播哪个音"写死在一个系统里，结果换个游戏就要重抄一遍噪声/包络参数。这里把**合成配方**（`VoiceSpec`）与**播放时机**（业务侧）拆开：本包只认 `VoiceSpec` 数组，不知道什么叫"步枪"或"脚步"。

## 装了什么

| 文件 | 内容 | 关键点 |
| --- | --- | --- |
| `src/types.ts` | `VoiceLayer` / `VoiceSpec` / `KitOptions` / `MixOptions` / `AudioKit` | 三层配方：`noise`（颗粒噪声）、`tone`（谐波）、`bed`（带限噪声床，用于雨/风这类持续底噪） |
| `src/impulse.ts` | `makeNoiseBuffer` / `makeImpulse` | 冲激响应按指数衰减 + 预延迟生成，供 `ConvolverNode` 做混响，不依赖外部音频文件 |
| `src/render.ts` | `noiseLayer` / `toneLayer` / `bedLayer` | 单层合成，全部用 `OscillatorNode` / `BufferSourceNode` + `GainNode` 包络，无采样素材 |
| `src/mix.ts` | `createMixGraph` / `MIX_DEFAULTS` | **唯一**的总线拓扑：`master → limiter → destination`，干声/音乐/环境/混响发送都在这里接线；混音数字集中定义 |
| `src/duck.ts` | `createMusicDucker` | 事件驱动音乐压低：只动音乐总线增益，不做信号侧链，因此不可能造出反馈环 |
| `src/kit.ts` | `createAudioKit` / `assertVoices` | 每个 voice 预烘成 `AudioBuffer`；并发闸门、环境循环音、事件触发 ducking；未就绪时按 `fallback` 声明兜底 |
| `src/clip.ts` | `createClipChannel` | 采样资产解码缓存；`play` 可指定落点，音乐 stem 必须落在音乐总线 |
| `src/spatial.ts` | `createSpatialSource` / `distanceGain` | PannerNode 封装 + linear/inverse 距离模型；增益曲线抽成纯函数可单测 |
| `src/music.ts` | `createMusicPlayer` | 曲目 stem 分层、交叉淡化、播放头查询；缺资产时安全空转，`audible()` 如实汇报 |
| `src/musicState.ts` | `createMusicStateMachine` / `MUSIC_STATE_DEFAULTS` | 四态转移裁决；`stealth ⇄ combat` 滞后保持 + 切换冷却，时钟外部注入 |
| `src/index.ts` | 全量导出 | — |

## 用法

```ts
import { createAudioKit } from 'audio-kit';

const kit = createAudioKit(ctx, {
  voices: [
    {
      id: 'shot',
      duration: 0.22,
      layers: [
        { kind: 'noise', dur: 0.16, filter: 'lowpass', freq: 1800, q: 0.7, gain: 0.8 },
        { kind: 'tone', dur: 0.1, freq: 220, endFreq: 90, gain: 0.3 },
      ],
      fallback: { freq: 220 },
      limit: { maxConcurrent: 4, minIntervalSeconds: 0.02 },
    },
  ],
  mix: { volume: 0.7, reverb: { seconds: 0.45, decay: 2.6 } },
  music: {
    musicGain: 0.8,
    ducking: { duckGain: 0.45, attackSeconds: 0.03, holdSeconds: 0.12, releaseSeconds: 0.28, threshold: 0.2 },
  },
});

kit.play('shot', { rate: 1.1, gain: 0.8 }); // 会顺带触发音乐压低
kit.ambience('rain');                        // 需要 VoiceSpec.loop 且缓冲已烘好
kit.setVolume(0.6);
kit.dispose();
```

## 设计约束

- **图必须无环**：`DynamicsCompressorNode` 没有侧链端口，只有常规输入。把干声接进压缩器、再把压缩器输出接回干声，就闭合出一条反馈环；压缩器 6ms lookahead 又让它逃过浏览器的"无延迟环消音"，于是一次开火就能把它永久点燃成不衰减的持续音。所以：压缩器只做末端限幅，音乐压低改由 `duck.ts` 用增益自动化完成。`test/audio-kit.test.ts` 里有 DFS 环检测做回归。
- **音乐压低是事件驱动**：`play()` 拿到瞬态音色的合成峰值，超过 `threshold` 才 `ducker.trigger(level)`；`hold` 内连射只顺延窗口，不重复 attack，避免音乐一下一下地喘。环境循环音（`VoiceSpec.loop`）不参与触发。
- **缺资产就安静**：没声明 `fallback` 的音色在缓冲未就绪时不发声，而不是塞一个 520Hz 方波——那会让"缺资产"听起来像电子蜂鸣，是最难排查的噪声。
- **音乐 stem 有落点**：stem 采样接的是本曲目的 stem 总线，再进音乐总线，所以音乐增益与 ducking 都生效；直接接干声等于绕过整条音乐链。
- **宿主能力靠注入**：`KitOptions.offline` 可替换 `OfflineAudioContext`，测试里传一个只实现所需子集的对象即可，不需要真浏览器。
- **配方即数据**：`VoiceSpec` 是纯 JSON 可序列化的结构，音色表放业务侧（如 `content/audio/voices.ts`），框架不知道领域名词。
- **不阻塞首帧**：`ready` 是 Promise，`play` 在缓冲未就绪时静默或走 `fallback`，避免"音频还没烘完就已经开枪"的时序问题。
