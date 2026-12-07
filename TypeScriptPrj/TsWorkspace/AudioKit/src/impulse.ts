/** 音频源的生成：噪声体、噪声床、卷积脉冲。全部纯程序化，不加载任何资源。 */

/** 白噪声样本；离线与实时上下文共用。 */
export function makeNoiseBuffer(ctx: BaseAudioContext, seconds: number): AudioBuffer {
  const length = Math.floor(ctx.sampleRate * seconds);
  const buffer = ctx.createBuffer(1, length, ctx.sampleRate);
  const data = buffer.getChannelData(0);
  for (let i = 0; i < length; i++) data[i] = Math.random() * 2 - 1;
  return buffer;
}

/** 卷积混响的 impulse response：短预延迟 + 指数衰减的双声道噪声。 */
export function makeImpulse(
  ctx: BaseAudioContext,
  seconds = 0.45,
  decay = 2.6,
  preDelay = 0.008,
): AudioBuffer {
  const rate = ctx.sampleRate;
  const length = Math.floor(rate * seconds);
  const pre = Math.floor(rate * preDelay);
  const buffer = ctx.createBuffer(2, length, rate);
  for (let channel = 0; channel < 2; channel++) {
    const data = buffer.getChannelData(channel);
    let lowpass = 0;
    for (let i = 0; i < length; i++) {
      const t = Math.max(0, (i - pre) / Math.max(1, length - pre));
      const envelope = Math.pow(1 - t, decay);
      // 两个声道用不同的平滑系数，避免左右完全同相听起来像单声道。
      lowpass += ((Math.random() * 2 - 1) - lowpass) * (channel === 0 ? 0.22 : 0.26);
      data[i] = i < pre ? 0 : lowpass * envelope * 0.6;
    }
  }
  return buffer;
}
