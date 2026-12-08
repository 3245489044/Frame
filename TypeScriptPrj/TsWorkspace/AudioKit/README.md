# AudioKit

与业务无关的音效合成层，零三方依赖（不依赖 `three`，也不依赖任何框架包），只要宿主注入 `OfflineAudioContext` 与 `AudioContext` 就能用。

包从 `Product\SaltlineExtract` 的 `audio/audio.ts` 提取而来：原实现把"怎么合成"和"什么时候播哪个音"写死在一个系统里，结果换个游戏就要重抄一遍噪声/包络参数。这里把**合成配方**（`VoiceSpec`）与**播放时机**（业务侧）拆开：本包只认 `VoiceSpec` 数组，不知道什么叫"步枪"或"脚步"。

## 装了什么

| 文件 | 内容 | 关键点 |
| --- | --- | --- |
| `src/types.ts` | `VoiceLayer` / `VoiceSpec` / `KitOptions` / `AudioKit` | 三层配方：`noise`（颗粒噪声）、`tone`（谐波）、`bed`（带限噪声床，用于雨/风这类持续底噪） |
| `src/impulse.ts` | `makeNoiseBuffer` / `makeImpulse` | 冲激响应按指数衰减 + 预延迟生成，供 `ConvolverNode` 做混响，不依赖外部音频文件 |
| `src/render.ts` | `noiseLayer` / `toneLayer` / `bedLayer` | 单层合成，全部用 `OscillatorNode` / `BufferSourceNode` + `GainNode` 包络，无采样素材 |
| `src/kit.ts` | `createAudioKit` / `assertVoices` | 每个 voice 用 `OfflineAudioContext` 预烘成 `AudioBuffer`，播放时只做 buffer 源与增益；未就绪且给了 `fallback` 时降级成单振荡器 |
| `src/clip.ts` | `createClipChannel` | 采样资产解码缓存；缺件返回 false 并落回合成室，解码器可注入以便测试 |
| `src/spatial.ts` | `createSpatialSource` / `distanceGain` | PannerNode 封装 + linear/inverse 距离模型；增益曲线抽成纯函数可单测 |
| `src/music.ts` | `createMusicPlayer` | 曲目 stem 分层、交叉淡化、播放头查询；无资产时安全空转 |
| `src/musicState.ts` | `createMusicStateMachine` | 四态转移裁决；`stealth ⇄ combat` 滞后保持 + 切换冷却，时钟外部注入 |
| `src/index.ts` | 全量导出 | — |

## 用法

```ts
import { createAudioKit } from 'audio-kit';

const kit = createAudioKit({
  voices: [
    {
      id: 'shot',
      duration: 0.22,
      layers: [
        { type: 'noise', gain: 0.8, decay: 0.16, filterHz: 1800, filterQ: 0.7 },
        { type: 'tone', freq: 220, gain: 0.3, decay: 0.1, sweepTo: 90 },
      ],
      fallback: { freq: 220 },
    },
  ],
  reverb: { seconds: 0.45, decay: 2.6 },
});

kit.play('shot', { rate: 1.1, gain: 0.8 });
kit.ambience('rain');       // VoiceSpec.loop 存在才生效，内部 setTargetAtTime 淡入淡出
kit.setVolume(0.6);
kit.dispose();
```

## 设计约束

- **宿主能力靠注入**：`KitOptions.offline` 可替换 `OfflineAudioContext`，测试里传一个只实现所需子集的对象即可，不需要真浏览器。
- **配方即数据**：`VoiceSpec` 是纯 JSON 可序列化的结构，音色表放业务侧（如 `content/audio/voices.ts`），框架不知道领域名词。
- **不阻塞首帧**：`ready` 是 Promise，`play` 在缓冲未就绪时静默或走 `fallback`，避免"音频还没烘完就已经开枪"的时序问题。
