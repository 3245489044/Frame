# MusicKit

程序化音乐的**配方层 + 烘焙内核**。与 AudioKit 的分工：AudioKit 描述"这一枪多低、多远"，MusicKit 描述"这一小节弹什么音、在哪一拍"。

零三方依赖，不依赖 WebAudio、不依赖 DOM，Node 与浏览器逐样本一致。

## 为什么不是"运行时合成"

音效是 0.1–0.4s 的瞬态，运行时现算没问题；音乐是 8–16 小节的时序结构，运行时逐音符合成会带来三个不可接受的代价：

1. 每个音符都要建节点，一次 chords 就是几十个节点，移动端直接卡；
2. 没法进 CI——音频图只在浏览器里成立，改动无法用测试守住；
3. 无法做哈希账本——同一份配方在两次运行里可能差几个样本，diff 失去意义。

所以：**构建期烘焙成音频，运行期只播缓冲**。配方是纯数据，产物是 WAV，`music.lock.json` 记录 sha256。

## 四层数据模型

| 层 | 文件 | 作用 |
| --- | --- | --- |
| `MusicVoice` | `src/content/music/voices.json` | 音色：波形/包络/滤波/噪声，**音高由音级给** |
| `Pattern` | 曲目文件内 `patterns` | 乐句：细分网格 + 每步的音级/力度/时值/概率 |
| `MusicTrack` | 曲目文件内 `track` | 曲目：bpm/小节数/调式 + stem 分层 + 段落区间 |
| 状态映射 | 产品 `src/content/audio/music.json` | 战斗/潜行/撤离 → 曲目 + 层开关 |

音高用**音级度数**（degree）而不是 Hz：`0` = 主音，`1` = 音阶第二音，负数与超过音阶长度的度数自动跨八度。换调、换调式只改 `track.key`，pattern 一个字节都不动。

## 构建产物

`npm run music:build` 只写三样东西：

- `public/audio/music/<曲目>/<层>.wav` —— 运行期资产，`clip id` 与 URL 一一对应；
- `BuildOutput/music/<曲目>/preview.wav` —— 各层相加归一的试听混音，**落在 gitignore 内、不进 `public/`**，运行期从不加载；
- `src/content/config/music.lock.json` —— 唯一的产物账本（sha256 + 采样率）。

没有再额外的 manifest：clip→URL 已是约定，`bytes/bpm/bars` 都能推导，多存一份只会多一个会漂移的真相。

采样率是**构建声明**，写在 `src/content/music/build.json`（当前 32000）。不要用两个 npm 脚本写同一批路径——那等于两份真相，账本会对不上；`--sample-rate` 只用于一次性实验。

## API

```ts
import { renderTrack, runMusicGates, validateTrack, encodeWavMono } from 'music-kit';

const result = renderTrack(track, { patterns, voices }, { sampleRate: 48000 });
// result.stems["bed"] → Float32Array（长度 = 整小节，尾部已折回）
// result.stats["bed"] → peakDb/rmsDb/activeRmsDb/edgeJump/dcOffset/centroidHz
```

配套纯函数：`expandStem`（序列器）、`renderNote`（单音合成）、`degreeToMidi`、`createChannelRng`、`runMusicGates`（门禁）。

## 三条硬约束

1. **随机只走命名流**：`createChannelRng(trackId, "stem:pattern:小节")`。禁 `Math.random`，否则哈希账本失效；新增小节不得扰动其它小节的序列。
2. **尾部折叠**：渲染多留 `tail` 个样本，再把 `[length, length+tail)` 加回开头。混响尾巴与跨小节长音因此自然接回循环点，运行期不需要交叉淡化。
3. **归一在混音总和上**：逐层按峰值归一会把打击层压掉十几 dB（实测 9.6dB），配方里的 gain 就失去可比性。每音符内部也做峰值归一（封顶 8×），让"gain 1.0 的鼓"与"gain 0.85 的贝斯"真的可比。

## 门禁（构建期 fail / warn）

- fail：空轨 / 峰值低于 −60dB / 循环点台阶 > 0.08 / 直流偏移 > 2e-3
- warn：峰值 > −0.5dBFS / 层间有效响度差 > 12dB / 亮度 < 110Hz（低频糊成嗡鸣）/ 两层内容完全相同

"有效响度"按 50ms 窗统计，只算有声窗，否则稀疏层永远被静音段拖死。

## 加一首曲目

1. 写 `src/content/music/tracks/<id>.json`（`track` + `patterns`），音色复用 `voices.json` 或新增；
2. `npm run music:build` → `public/audio/music/<曲目>/<层>.wav` + 预览 + 账本；
3. 在 `src/content/audio/music.json` 把状态指向 `music/<曲目>/<层>`。

clip id 与 URL 只有一个约定：`music/<曲目>/<层>` ↔ `/audio/music/<曲目>/<层>.wav`，两侧都不维护第二份索引。
