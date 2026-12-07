/**
 * 层渲染：把 VoiceLayer 铺到某个 AudioNode 上。
 * 这里只碰 BaseAudioContext 的公共能力，因此同一套代码既能跑在
 * OfflineAudioContext（预烘）里，也能跑在实时 AudioContext（兜底）里。
 */

import type { BedLayer, NoiseLayer, ToneLayer } from "./types.js";

/** 一层过滤后的噪声脉冲，从共享噪声缓冲里随机取一段。 */
export function noiseLayer(
  ctx: BaseAudioContext,
  out: AudioNode,
  noise: AudioBuffer,
  layer: NoiseLayer,
): void {
  const start = ctx.currentTime + (layer.delay ?? 0);
  const source = ctx.createBufferSource();
  source.buffer = noise;
  const filter = ctx.createBiquadFilter();
  filter.type = layer.filter;
  filter.frequency.setValueAtTime(layer.freq, start);
  if (layer.freqEnd) {
    filter.frequency.exponentialRampToValueAtTime(Math.max(20, layer.freqEnd), start + layer.dur);
  }
  filter.Q.value = layer.q ?? 0.7;
  const gain = ctx.createGain();
  gain.gain.setValueAtTime(0.0001, start);
  gain.gain.exponentialRampToValueAtTime(layer.gain, start + Math.min(0.01, layer.dur * 0.3));
  gain.gain.exponentialRampToValueAtTime(0.0001, start + layer.dur);
  source.connect(filter);
  filter.connect(gain);
  gain.connect(out);
  // 每次从噪声缓冲的不同位置起播，避免同一发子弹听起来完全一样。
  source.start(start, Math.random() * 0.4, layer.dur + 0.02);
}

/** 一层振荡器，频率可指数下滑。 */
export function toneLayer(ctx: BaseAudioContext, out: AudioNode, layer: ToneLayer): void {
  const start = ctx.currentTime + (layer.delay ?? 0);
  const osc = ctx.createOscillator();
  osc.type = layer.wave ?? "sine";
  osc.frequency.setValueAtTime(layer.freq, start);
  if (layer.endFreq) {
    osc.frequency.exponentialRampToValueAtTime(Math.max(10, layer.endFreq), start + layer.dur);
  }
  const gain = ctx.createGain();
  gain.gain.setValueAtTime(0.0001, start);
  gain.gain.exponentialRampToValueAtTime(layer.gain, start + Math.min(0.012, layer.dur * 0.25));
  gain.gain.exponentialRampToValueAtTime(0.0001, start + layer.dur);
  osc.connect(gain);
  gain.connect(out);
  osc.start(start);
  osc.stop(start + layer.dur + 0.03);
}

/** 带限噪声床：自己生成样本，因此可以做成可循环的环境底噪。 */
export function bedLayer(
  ctx: BaseAudioContext,
  out: AudioNode,
  layer: BedLayer,
  loop: boolean,
): void {
  const start = ctx.currentTime + (layer.delay ?? 0);
  const rate = ctx.sampleRate;
  const length = Math.max(1, Math.floor(rate * layer.dur));
  const buffer = ctx.createBuffer(1, length, rate);
  const data = buffer.getChannelData(0);
  const flutter = layer.flutter ?? 0;
  let lowpass = 0;
  let slow = 0;
  for (let i = 0; i < length; i++) {
    lowpass += ((Math.random() * 2 - 1) - lowpass) * layer.smooth;
    slow += ((Math.random() * 2 - 1) - slow) * 0.0009;
    const sway = 1 - flutter + flutter * (0.5 + 0.5 * slow * 8);
    data[i] = lowpass * sway;
  }
  const source = ctx.createBufferSource();
  source.buffer = buffer;
  source.loop = loop;
  const gain = ctx.createGain();
  gain.gain.value = layer.gain;
  source.connect(gain);
  gain.connect(out);
  source.start(start);
}
