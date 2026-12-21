/**
 * 渲染探针 / 采集账目部件（three 适配层）。
 *
 * 持有：探针开关、`renderer.info` 按帧清零口径、分段提交 / 三角数读数、节流日志、
 * 以及**提交列表的材质切换计数**（对标 Unity SRP Batcher 的 SetPass / material switches 观测）。
 * 不解析 URL、不持有画质档位；后处理分段计数经结构化接口取用。
 *
 * three 默认在每次 `render()` 后清零 `info`，而一帧可能有反射 / 阴影 / 主渲染 / 视图层
 * 多次调用，所以探针模式下必须关掉 autoReset 再按帧手动清零，否则只能看到最后一遍的数字。
 *
 * 材质切换口径：包装 `renderer.renderBufferDirect`（three r180 内部经 `_this.renderBufferDirect`
 * 调用，可被实例属性拦截），按**每帧实际提交顺序**累计 `material.id`；相邻两次提交材质不同计 1 次切换，
 * 首次提交不计。阴影 / 反射 / 主 / 视图 / 后处理全遍计入——运行时新增 / 移除模型下一帧自然反映。
 */
import * as THREE from "three";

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
  /** 本帧提交列表里相邻材质 id 变化次数（SRP 口径的 material switches）。 */
  materialSwitches: number;
  /** 本帧经 `renderBufferDirect` 提交的总绘制数（切换计数的分母 / 自证）。 */
  submittedDraws: number;
}

/** 探针日志摘要；画质档位由宿主传入，部件不认识档位枚举。 */
export interface ProbeLogSummary {
  readonly dpr: number;
  readonly scale: number;
  readonly quality: string;
}

/** 相邻材料切换计数（纯逻辑，可脱离 WebGL 单测）。 */
export class MaterialSwitchCounter {
  private lastMaterialId: number | null = null;
  private submitCount = 0;
  private switchCount = 0;

  /** 记录一次提交；材质 id 缺失（null/undefined）计入提交数但不改切换判据。 */
  note(materialId: number | null | undefined): void {
    this.submitCount += 1;
    if (typeof materialId !== "number" || !Number.isFinite(materialId)) return;
    if (this.lastMaterialId !== null && materialId !== this.lastMaterialId) this.switchCount += 1;
    this.lastMaterialId = materialId;
  }

  reset(): void {
    this.lastMaterialId = null;
    this.submitCount = 0;
    this.switchCount = 0;
  }

  get draws(): number {
    return this.submitCount;
  }

  get switches(): number {
    return this.switchCount;
  }

  snapshot(): { readonly draws: number; readonly switches: number } {
    return { draws: this.submitCount, switches: this.switchCount };
  }
}

export class RenderProbe {
  /** 采集开关；打开后 `info` 按帧清零，供采样器读峰值。 */
  probeEnabled = false;
  private probeFrames = 0;
  private readonly switches = new MaterialSwitchCounter();
  private materialObserver: ((material: THREE.Material) => void) | null = null;
  private readonly originalRenderBufferDirect: THREE.WebGLRenderer["renderBufferDirect"];

  constructor(
    private readonly renderer: THREE.WebGLRenderer,
    private readonly post: ProbePassStats | null,
  ) {
    this.originalRenderBufferDirect = renderer.renderBufferDirect.bind(renderer);
    renderer.renderBufferDirect = (camera, scene, geometry, material, object, group) => {
      this.switches.note((material as (THREE.Material & { id?: number }) | null | undefined)?.id);
      if (material && this.materialObserver) this.materialObserver(material);
      this.originalRenderBufferDirect(camera, scene, geometry, material, object, group);
    };
  }

  /** 打开 / 关闭渲染计数采集。 */
  setEnabled(on: boolean): void {
    this.probeEnabled = on;
    this.renderer.info.autoReset = !on;
    if (on) this.probeFrames = 0;
  }

  /**
   * 提交观察钩子：每次 `renderBufferDirect` 提交材质时回调（变体账本用它发现运行时新组合）。
   * 传 null 卸载；回调异常被吞掉，不得影响渲染主路径。
   */
  setMaterialObserver(observer: ((material: THREE.Material) => void) | null): void {
    this.materialObserver = observer;
  }

  /** 帧初清零：探针模式下 renderer.info 不自动重置，按帧手动清；材质切换计数每帧都清。 */
  beginFrame(): void {
    this.switches.reset();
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
      materialSwitches: this.switches.switches,
      submittedDraws: this.switches.draws,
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
        `programs=${info.programs?.length ?? 0} switches=${this.switches.switches} dpr=${summary.dpr.toFixed(2)} ` +
        `scale=${summary.scale.toFixed(2)} quality=${summary.quality}`,
    );
  }
}