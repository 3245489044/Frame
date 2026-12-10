/**
 * MusicKit：程序化音乐的配方层与烘焙内核。
 *
 * 设计约束（与 AudioKit 同源）：
 * 1. 配方是纯数据（track/pattern/voice），不含任何运行时状态；
 * 2. 渲染是纯函数，Node 与浏览器逐样本一致，因此可以在构建期烘焙成音频；
 * 3. 随机只走命名流，同配方同种子 → 同一字节，哈希账本才有意义；
 * 4. 运行时不解释音符，只播构建产物，所以构建期校验必须够狠（validate + gates）。
 */

export * from "./types.js";
export * from "./scale.js";
export * from "./rng.js";
export * from "./sequence.js";
export * from "./synth.js";
export * from "./instruments.js";
export * from "./sampler.js";
export * from "./post.js";
export * from "./render.js";
export * from "./validate.js";
export * from "./gates.js";
export * from "./compose.js";
export * from "./bundle.js";
export * from "./analyze.js";
export * from "./stream.js";
