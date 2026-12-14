/**
 * 渲染探针 / 采集账目部件（three 适配层）。
 *
 * 持有：探针开关、`renderer.info` 按帧清零口径、分段提交 / 三角数读数、节流日志。
 * 不解析 URL、不持有画质档位；后处理分段计数经结构化接口取用。
 *
 * three 默认在每次 `render()` 后清零 `info`，而一帧可能有反射 / 阴影 / 主渲染 / 视图层
 * 多次调用，所以探针模式下必须关掉 autoReset 再按帧手动清零，否则只能看到最后一遍的数字。
 */
import * as THREE from 'three';

/** 后处理分段计数读入口（结构化最小断言，PostPipeline 天然满足）。 */
export interface ProbePassStats {
  passStats(): Record<string, number>;
  passTriangleStats(): Record<string, number>;
}

/** 本帧渲染计数快照。 */
export interface ProbeSnapshot {
  calls: number;
  triangles: number;
  programs: number;
  textures: number;
  geometries: number;
  /** 本帧按 pass 拆开的绘制调用数（阴影 / 反射 / 主 / 视图 / 后处理）。 */
  byPass: Record<string, number>;
  /** 本帧按 pass 拆开的三角形数，与 byPass 同口径。 */
  trisByPass: Record<string, number>;
}

/** 探针日志摘要；画质档位由宿主传入，部件不认识档位枚举。 */
export interface ProbeLogSummary {
  readonly dpr: number;
  readonly scale: number;
  readonly quality: string;
}

export class RenderProbe {
  /** 采集开关；打开后 `info` 按帧清零，供采样器读峰值。 */
  probeEnabled = false;
  private probeFrames = 0;

  constructor(
    private readonly renderer: THREE.WebGLRenderer,
    private readonly post: ProbePassStats | null,
  ) {}

  /** 打开 / 关闭渲染计数采集。 */
  setEnabled(on: boolean): void {
    this.probeEnabled = on;
    this.renderer.info.autoReset = !on;
    if (on) this.probeFrames = 0;
  }

  /** 帧初清零：探针模式下 renderer.info 不自动重置，按帧手动清。 */
  beginFrame(): void {
    if (this.probeEnabled) this.renderer.info.reset();
  }

  /** 读取本帧渲染计数（分段口径来自后处理管线）。 */
  snapshot(): ProbeSnapshot {
    const info = this.renderer.info;
    return {
      calls: info.render.calls,
      triangles: info.render.triangles,
      programs: info.programs?.length ?? 0,
      textures: info.memory.textures,
      geometries: info.memory.geometries,
      byPass: this.post?.passStats() ?? {},
      trisByPass: this.post?.passTriangleStats() ?? {},
    };
  }

  /** 每秒（60 帧）打印一次累计提交 / 三角 / 分辨率档，用于验收对照。 */
  logProbe(summary: ProbeLogSummary): void {
    if (!this.probeEnabled) return;
    this.probeFrames++;
    if (this.probeFrames % 60 !== 0) return;
    const info = this.renderer.info;
    console.info(
      `[perf] calls=${info.render.calls} tris=${info.render.triangles} ` +
        `programs=${info.programs?.length ?? 0} dpr=${summary.dpr.toFixed(2)} ` +
        `scale=${summary.scale.toFixed(2)} quality=${summary.quality}`,
    );
  }
}
