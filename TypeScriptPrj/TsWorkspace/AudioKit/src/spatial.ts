/**
 * 空间化封装：PannerNode + 距离模型。
 *
 * 距离增益抽成纯函数 `distanceGain`，便于在无浏览器环境对 5/20/45m 这类
 * 测点做单调性单测；节点封装只负责把位置/朝向接到 WebAudio 图上。
 * 遮挡简化与 HRTF 朝向开关留作扩展位，本轮不实现。
 */

import type { SpatialOptions } from "./types.js";

/** 按距离模型计算增益（0..1）；纯函数，不碰音频节点。 */
export function distanceGain(options: SpatialOptions, distance: number): number {
  const model = options.model ?? "inverse";
  const ref = Math.max(0, options.refDistance ?? 1);
  const max = Math.max(ref, options.maxDistance ?? 100);
  const rolloff = Math.max(0, options.rolloff ?? 1);
  const minGain = options.minGain ?? 0;
  const d = Math.max(0, distance);

  if (model === "linear") {
    const t = max > ref ? (d - ref) / (max - ref) : 1;
    return Math.max(minGain, 1 - Math.max(0, Math.min(1, t)));
  }
  const attenuation = ref / (ref + rolloff * Math.max(0, d - ref));
  return Math.max(minGain, attenuation);
}

export interface SpatialSource {
  setPosition(x: number, y: number, z: number): void;
  /** 监听者位姿（预留：HRTF 朝向与后续遮挡判断使用）。 */
  setListener(x: number, y: number, z: number, yaw: number): void;
  connect(destination: AudioNode): void;
  disconnect(): void;
}

export function createSpatialSource(
  ctx: BaseAudioContext,
  options: SpatialOptions = {},
): SpatialSource {
  const panner = ctx.createPanner();
  panner.panningModel = "HRTF";
  panner.distanceModel = options.model ?? "inverse";
  panner.refDistance = options.refDistance ?? 1;
  panner.maxDistance = options.maxDistance ?? 100;
  panner.rolloffFactor = options.rolloff ?? 1;

  const bus = ctx.createGain();
  panner.connect(bus);

  const listenerPose = { x: 0, y: 0, z: 0, yaw: 0 };

  return {
    setPosition(x, y, z) {
      panner.positionX.value = x;
      panner.positionY.value = y;
      panner.positionZ.value = z;
    },
    setListener(x, y, z, yaw) {
      listenerPose.x = x;
      listenerPose.y = y;
      listenerPose.z = z;
      listenerPose.yaw = yaw;
    },
    connect(destination) {
      bus.connect(destination);
    },
    disconnect() {
      bus.disconnect();
    },
  };
}
