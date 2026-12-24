import * as THREE from 'three';
import { qualityBelow, qualityRank, type Quality } from './quality.js';
import type { PlanarReflectionSink } from './planarReflection.js';
import { RenderTargetPool, type RenderTargets } from './core/renderTargetPool.js';
import { BloomPass } from './passes/bloomPass.js';
import { CompositePass } from './passes/compositePass.js';
import { DepthBlurPass } from './passes/depthBlurPass.js';
import { ExposurePass } from './passes/exposurePass.js';
import { FinalPass } from './passes/finalPass.js';
import { GRADE_STATE_KEYS, GradePass } from './passes/gradePass.js';
import { SsaoPass } from './passes/ssaoPass.js';
import { SunVisibilityPass } from './passes/sunVisibilityPass.js';
import { ShadowRegion } from './shadowRegion.js';
import { ShadowWindow } from './shadowWindow.js';
import { VolumetricPass } from './passes/volumetricPass.js';
import { createLensDirt } from './passes/lensDirt.js';
import { msaaSamples, planarReflectionScale, ssaoPolicy } from './core/renderTargetPolicy.js';
import { POST_HANDLES } from './core/postHandles.js';
import { FrameGraph, type CompiledFrameGraph, type CompiledFrameGraphNode } from './core/frameGraph.js';
import type { FrameContext, RenderPass } from './core/renderPass.js';
import { RENDER_POST_SHARED_KEYS, SharedResourceRegistry } from './core/sharedResources.js';

/**
 * Saltline 风格 HDR 后处理管线：
 * scene(HDR) → SSAO → 体积光 → 合成 → Bloom/Streak → 调色 → FXAA/颗粒 → 画布
 *
 * 结构调整（03 切片）：
 * - 每个后处理级都是一个 `RenderPass`，只通过 `FrameContext.inputs/outputs` 交换纹理句柄；
 * - 管线只做三件「非 Pass」的事：平面反射（镜像相机渲一遍场景）、武器层覆盖（补渲 depth）、
 *   以及给调色准备好的帧标量（太阳屏幕位置/可见度、相机拖尾、曝光）；
 * - 管线稍微积到的提升态在这里归口：`clamp` 玩法键 → `ctx.state` 只读传入，Pass 不认识语义。
 */

export interface PostState {
  damage: number;
  lowHealth: number;
  ads: number;
}

/**
 * 帧时间自适应降档的旋钮。
 * 判定口径全部用「秒」而不是帧数，这样 30Hz / 60Hz / 120Hz 设备的行为一致；
 * 统计窗口与连续时长分开，避免单帧尖峰直接把画质打下去。
 */
export interface AdaptiveQualityOptions {
  /** 判定为慢帧的帧时间阈值（秒），默认 0.030。 */
  slowFrame?: number;
  /** 连续慢多少秒才降档，默认 5。 */
  demoteAfter?: number;
  /** 统计窗口（秒），默认 0.5。 */
  window?: number;
  /** 最低档位，默认 'low'。 */
  floor?: Quality;
  /** 降档后回调：宿主需要同步阴影分辨率、像素比等管线外参数时用。 */
  onDemote?: (quality: Quality) => void;
}

export class PostPipeline {
  private readonly quadScene = new THREE.Scene();
  private readonly quadCam = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
  private readonly quad: THREE.Mesh;
  private readonly quadGeometry: THREE.BufferGeometry;
  private readonly quadInitialMaterial: THREE.MeshBasicMaterial;

  private resources!: RenderTargets;
  private readonly rtPool: RenderTargetPool;
  private readonly shared: SharedResourceRegistry;

  private get rtScene(): THREE.WebGLRenderTarget { return this.resources.scene!; }
  /** @internal */ get rtDown(): THREE.WebGLRenderTarget[] { return this.resources.down!; }
  /** @internal */ get rtUp(): THREE.WebGLRenderTarget[] { return this.resources.up!; }
  /** @internal */ get rtStreakA(): THREE.WebGLRenderTarget { return this.resources.streakA!; }
  /** @internal */ get rtStreakB(): THREE.WebGLRenderTarget { return this.resources.streakB!; }
  private get rtReflect(): THREE.WebGLRenderTarget { return this.resources.reflect!; }
  /** @internal */ get matSsao(): THREE.ShaderMaterial { return this.ssaoPass.material; }
  /** @internal */ get matBlur(): THREE.ShaderMaterial { return this.blurPass.material; }
  /** @internal */ get matVol(): THREE.ShaderMaterial { return this.volumetricPass.material; }
  /** @internal */ get matComposite(): THREE.ShaderMaterial { return this.compositePass.material; }
  /** @internal */ get matAdapt(): THREE.ShaderMaterial { return this.exposurePass.material; }
  /** @internal */ get matDown(): THREE.ShaderMaterial { return this.bloomPass.downMaterial; }
  /** @internal */ get matUp(): THREE.ShaderMaterial { return this.bloomPass.upMaterial; }
  /** @internal */ get matStreak(): THREE.ShaderMaterial { return this.bloomPass.streakMaterial; }
  /** @internal */ get matSunVis(): THREE.ShaderMaterial { return this.sunVisibilityPass.material; }
  /** @internal */ get matGrade(): THREE.ShaderMaterial { return this.gradePass.material; }
  /** @internal */ get matFinal(): THREE.ShaderMaterial { return this.finalPass.material; }

  private readonly mirrorCam = new THREE.PerspectiveCamera();
  private readonly tmpRefPos = new THREE.Vector3();
  private readonly tmpRefFwd = new THREE.Vector3();
  private readonly tmpRefUp = new THREE.Vector3();
  private readonly tmpRefTarget = new THREE.Vector3();

  private readonly blurPass: DepthBlurPass;
  private readonly ssaoPass: SsaoPass;
  private readonly volumetricPass: VolumetricPass;
  private readonly compositePass: CompositePass;
  private readonly bloomPass: BloomPass;
  private readonly sunVisibilityPass: SunVisibilityPass;
  private readonly exposurePass: ExposurePass;
  private readonly gradePass: GradePass;
  private readonly finalPass: FinalPass;
  /** 注册顺序即调度顺序；resize/dispose 也按此顺序。 */
  private readonly passes: RenderPass[];
  /** 声明式帧图：节点只声明读写与开关，编译期裁剪死 pass 并按需申请 RT。 */
  private readonly graph = new FrameGraph<RenderPass>();
  private compiledGraph: CompiledFrameGraph<RenderPass> | null = null;
  private graphSignature = '';
  /** 上一帧各活动 pass 的 execute 耗时（ms）；未执行的 pass 不出现。 */
  private lastPassTimings: Record<string, number> = {};
  private readonly framePassTimings: Record<string, number> = {};

  /** 本帧命名纹理句柄：Pass 产出一项，管线就并给后续 Pass。帧末清空。 */
  private readonly handles: Record<string, THREE.Texture | null> = {};
  /** 本帧 clamp 后的玩法态：只读传给每个 Pass。 */
  private readonly frameState: Record<string, number> = {};
  /** 本帧各段提交计数：主场景 / 反射 / 阴影 / 武器层 / 各后处理 pass。 */
  private readonly framePassCalls: Record<string, number> = {};
  private lastPassCalls: Record<string, number> = {};
  /** 本帧各段三角形数；与调用数同口径，用来证明"合批没有少画东西"。 */
  private readonly framePassTriangles: Record<string, number> = {};
  private lastPassTriangles: Record<string, number> = {};
  private frameDt = 0;
  private frameTime = 0;

  private width = 1;
  private height = 1;
  private hdr: boolean;
  private readonly webgl2: boolean;
  private quality: Quality;
  private exposure = 1.0;
  private frame = 0;
  /** 参考 quality.planar：high 0.5 / ultra 0.75 / medium 0.5 / low 0。 */
  private planarScale = 0.5;
  /**
   * 平面反射的重算间隔（帧）。1 = 每帧重画（旧行为）。
   *
   * 反射是一整趟场景提交（本工程实测与主场景同量级），而它在水里只是半分辨率、还被法线扰动过，
   * 隔帧复用上一张的视觉差≈一帧的时间差；代价却直接砍掉 1/N 的反射提交。
   * 两张目标纹理共用同一份 (纹理, 镜像 VP)，跳过时两者一起不动，投影关系不会错位。
   */
  private reflectInterval = 1;
  private reflectTick = 0;
  /** 目标纹理里已经有内容（首帧必须真渲一次，否则水面会采到空纹理）。 */
  private reflectReady = false;
  private readonly tmpSunDir = new THREE.Vector3();
  private readonly tmpCamPos = new THREE.Vector3();
  private readonly tmpSunNdc = new THREE.Vector3();
  private readonly tmpSunScreen = new THREE.Vector2();
  private readonly tmpCamFwd = new THREE.Vector3();
  private readonly prevCamQuat = new THREE.Quaternion();
  private readonly tmpCamQuat = new THREE.Quaternion();
  private readonly tmpCamEuler = new THREE.Euler();
  private readonly motion = new THREE.Vector2();
  private hasPrevCam = false;
  private motionBlur = 0;
  private sunStrength = 0;
  private adaptive: AdaptiveQualityOptions | null = null;
  private perfTime = 0;
  private perfFrames = 0;
  private slowTime = 0;
  /**
   * 阴影刷新由谁决定：
   * - `auto`：管线按档位间隔强制刷新（旧行为，兼容只关心"画面别糊"的调用方）；
   * - `host`：宿主通过 `requestShadowRefresh()` 逐帧上报，管线不再覆盖
   *   `shadowMap.needsUpdate`（想接 ShadowBudget 这类"静态零开销"策略时用）。
   */
  private shadowDriver: 'auto' | 'host' = 'auto';
  private shadowRefreshPending = false;
  private readonly shadowRegion = new ShadowRegion();
  /**
   * 阴影窗口：把阴影相机收成观察者周围的方盒，半径 0 时完全不介入（保持整图覆盖）。
   * 它改的是**阴影视锥的体积**，与合批改的"视锥内提交数"是两个独立维度。
   */
  private readonly shadowWindow = new ShadowWindow();
  /** 关掉后 `shadowRefreshRelevant()` 一律返回 true（等价于只看"有没有东西在动"）。 */
  private shadowRegionGate = true;
  /**
   * 体积光通道宿主开关。默认 `true`（跟随档位 / HDR 口径）；置 `false` 时强制关闭，
   * 用于"要透明空气透视、不要雾中光柱"的场景档位。由 `setVolumetricEnabled` 写入。
   */
  private volumetricGate = true;
  private disposed = false;

  constructor(
    private readonly renderer: THREE.WebGLRenderer,
    readonly scene: THREE.Scene,
    readonly camera: THREE.PerspectiveCamera,
    readonly viewCamera: THREE.PerspectiveCamera,
    private readonly sun: THREE.DirectionalLight,
    /**
     * 地面平面反射写入口；为 null 时整段跳过平面反射。
     * 由调用方拥有（材质侧），管线只写不建。
     */
    private readonly reflection: PlanarReflectionSink | null = null,
    /**
     * 共享资源注册表（全屏四边形几何、镜头脏污贴图）。
     * 多条管线要共享同一份资源就传同一个实例；不传则各自一份，模块顶层因此没有全局态。
     */
    shared?: SharedResourceRegistry,
  ) {
    this.shared = shared ?? new SharedResourceRegistry();

    this.quadInitialMaterial = new THREE.MeshBasicMaterial();
    this.quadGeometry = this.shared.acquire(
      RENDER_POST_SHARED_KEYS.quadGeometry,
      () => this.makeQuadGeometry(),
    );
    this.quad = new THREE.Mesh(this.quadGeometry, this.quadInitialMaterial);
    this.quadScene.add(this.quad);

    const gl = this.renderer.getContext();
    const webgl2 = gl instanceof WebGL2RenderingContext;
    this.webgl2 = webgl2;
    this.hdr = webgl2
      ? !!gl.getExtension('EXT_color_buffer_float') || !!gl.getExtension('EXT_color_buffer_half_float')
      : false;
    this.rtPool = new RenderTargetPool(this.hdr, webgl2);

    const draw = (material: THREE.ShaderMaterial, target: THREE.WebGLRenderTarget | null): void => {
      this.pass(material, target);
    };
    // 模糊核在 AO 与体积光里各被复用两次（目标不同），所以是共享子步骤而非独立流水级。
    this.blurPass = new DepthBlurPass(draw);
    this.ssaoPass = new SsaoPass(draw, this.blurPass);
    this.volumetricPass = new VolumetricPass(draw, this.blurPass);
    this.compositePass = new CompositePass(draw);
    this.bloomPass = new BloomPass(draw);
    this.sunVisibilityPass = new SunVisibilityPass(draw);
    this.exposurePass = new ExposurePass(draw);
    this.gradePass = new GradePass(
      draw,
      this.shared.acquire(RENDER_POST_SHARED_KEYS.lensDirt, () => createLensDirt()),
    );
    this.finalPass = new FinalPass(draw);

    this.passes = [
      this.ssaoPass,
      this.volumetricPass,
      this.compositePass,
      this.bloomPass,
      this.sunVisibilityPass,
      this.exposurePass,
      this.gradePass,
      this.finalPass,
    ];
    this.registerGraphNodes();

    this.quality = 'high';
    // 反射倍率默认值必须与档位策略同源，否则首次 setSize 会按策略建 RT、却按常量算镜像。
    this.planarScale = planarReflectionScale(this.quality);
    this.ssaoPass.applyPolicy(ssaoPolicy(this.quality));
    // 构造末尾必须真正建一次目标：width/height 先归零，避免 setSize(1,1) 的等值短路。
    this.width = 0;
    this.height = 0;
    this.setSize(1, 1);
  }

  /** 各 pass 的资源声明；开关读实时状态，不在这里缓存。 */
  private registerGraphNodes(): void {
    const H = POST_HANDLES;
    this.graph
      .addNode({
        name: this.ssaoPass.name,
        writes: [H.ao],
        reads: { [H.sceneDepth]: { from: H.sceneDepth } },
        enabled: () => this.ssaoEnabled(),
        payload: this.ssaoPass,
      })
      .addNode({
        name: this.volumetricPass.name,
        writes: [H.volumetric],
        reads: { [H.sceneDepth]: { from: H.sceneDepth } },
        enabled: () => this.volumetricEnabled(),
        payload: this.volumetricPass,
      })
      .addNode({
        name: this.compositePass.name,
        writes: [H.composite],
        reads: {
          [H.sceneColor]: { from: H.sceneColor },
          [H.ao]: { from: H.ao, optional: true },
          [H.volumetric]: { from: H.volumetric, optional: true },
        },
        payload: this.compositePass,
      })
      .addNode({
        name: this.bloomPass.name,
        writes: [H.bloom, H.streak, H.luminance],
        reads: { [H.composite]: { from: H.composite } },
        enabled: () => this.bloomEnabled(),
        payload: this.bloomPass,
      })
      .addNode({
        name: this.sunVisibilityPass.name,
        writes: [H.sunVisibility],
        payload: this.sunVisibilityPass,
      })
      .addNode({
        name: this.exposurePass.name,
        writes: [H.adaptation],
        reads: {
          [H.luminance]: { from: H.luminance },
          [H.sunVisibility]: { from: H.sunVisibility },
        },
        payload: this.exposurePass,
      })
      .addNode({
        name: this.gradePass.name,
        writes: [H.ldr],
        reads: {
          [H.composite]: { from: H.composite },
          // Bloom 被裁时按「关闭」处理：直接采样合成结果，强度由管线写 0。
          [H.bloom]: { from: H.bloom, fallback: H.composite },
          [H.streak]: { from: H.streak, fallback: H.composite },
          // 曝光被裁（低档关闭 Bloom → 无亮度源）时缺省：调色关掉自动曝光。
          [H.adaptation]: { from: H.adaptation, optional: true },
          [H.sunVisibility]: { from: H.sunVisibility, optional: true },
        },
        payload: this.gradePass,
      })
      .addNode({
        name: this.finalPass.name,
        terminal: true,
        reads: { [H.ldr]: { from: H.ldr } },
        payload: this.finalPass,
      });
  }

  private ssaoEnabled(): boolean {
    return qualityRank(this.quality) >= 2;
  }

  private volumetricEnabled(): boolean {
    return qualityRank(this.quality) >= 2 && this.hdr && this.volumetricGate;
  }

  private bloomEnabled(): boolean {
    return qualityRank(this.quality) >= 2;
  }

  /** 资源 → 目标池字段映射；未列出的资源不占 RT（如 sceneDepth 与 sceneColor 共用 scene）。 */
  private graphResourceTargets(): Readonly<Record<string, readonly string[]>> {
    const H = POST_HANDLES;
    return {
      [H.sceneColor]: ['scene'],
      [H.sceneDepth]: ['scene'],
      [H.ao]: ['aoTmp', 'ao'],
      [H.volumetric]: ['volTmp', 'vol'],
      [H.composite]: ['composite'],
      [H.bloom]: ['down', 'up'],
      [H.streak]: ['streakA', 'streakB'],
      [H.luminance]: ['down', 'up'],
      [H.adaptation]: ['adaptA', 'adaptB'],
      [H.sunVisibility]: ['sunVis'],
      [H.ldr]: ['ldr'],
    };
  }

  /**
   * 按当前档位/开关重编译帧图。
   *
   * 图签名变化（如体积光开关）时重建目标；`force` 用于尺寸/采样变化（图签名不变也要重建）。
   */
  private recompileGraph(force: boolean): void {
    const extraTargets: string[] = [];
    // high/medium/ultra 默认持有一张半分辨率反射目标（real reflection sink 可为 null，
    // 但目标分配口径保持旧管线一致）；low/test 的 planarScale=0 不分配。
    if (this.planarScale > 0 && this.hdr) extraTargets.push('reflect');
    const compiled = this.graph.compile({
      resourceTargets: this.graphResourceTargets(),
      externalResources: [POST_HANDLES.sceneColor, POST_HANDLES.sceneDepth],
      extraTargets,
    });
    const changed = compiled.signature !== this.graphSignature;
    if (!changed && !force) return;
    this.graphSignature = compiled.signature;
    this.compiledGraph = compiled;
    this.resources = this.rtPool.rebuild(
      this.width,
      this.height,
      this.quality,
      new Set(compiled.requiredTargets),
    );
    for (const pass of this.passes) pass.resize(this.width, this.height);
  }

  private makeQuadGeometry(): THREE.BufferGeometry {
    const geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 3, -1, 0, -1, 3, 0], 3));
    geo.setAttribute('uv', new THREE.Float32BufferAttribute([0, 0, 2, 0, 0, 2], 2));
    return geo;
  }

  /**
   * 一次性应用视口：像素比 → 画布尺寸 → 按 drawing buffer 重建全部目标。
   *
   * 这是"像素比 / 画布尺寸 / 目标尺寸"三者的唯一同步点。调用方（渲染系统）只负责
   * 提供 logical 尺寸与像素比，不再自己算 `getDrawingBufferSize`，否则一旦新增
   * 一个 render target，就得在 4 个地方各补一次，漏一处就是一帧拉伸。
   */
  applyViewport(logicalWidth: number, logicalHeight: number, pixelRatio?: number): void {
    if (pixelRatio !== undefined) this.renderer.setPixelRatio(pixelRatio);
    this.renderer.setSize(logicalWidth, logicalHeight);
    const size = this.renderer.getDrawingBufferSize(new THREE.Vector2());
    this.setSize(size.x, size.y);
  }

  setSize(width: number, height: number): void {
    const w = Math.max(2, Math.floor(width));
    const h = Math.max(2, Math.floor(height));
    if (w === this.width && h === this.height) return;
    this.width = w;
    this.height = h;
    this.recompileGraph(true);
  }

  setQuality(quality: Quality): void {
    if (quality === this.quality) return;
    const prevSamples = msaaSamples(this.quality, this.webgl2);
    const prevPlanar = this.planarScale;
    this.quality = quality;
    this.planarScale = planarReflectionScale(quality);
    this.ssaoPass.applyPolicy(ssaoPolicy(quality));
    // 采样数或反射分辨率变化都必须重建 RT；图结构变化（开关/裁剪）也要重编译。
    if (msaaSamples(quality, this.webgl2) !== prevSamples || this.planarScale !== prevPlanar) {
      const w = this.width;
      const h = this.height;
      this.width = 0;
      this.height = 0;
      this.setSize(w, h);
    } else {
      this.recompileGraph(false);
    }
  }

  setExposure(exposure: number): void {
    this.exposure = exposure;
  }

  /**
   * 切换阴影刷新策略。`host` 模式下管线不再按档位强制刷新，
   * 由宿主在需要的那一帧调用 `requestShadowRefresh()`。
   */
  setShadowDriver(driver: 'auto' | 'host'): void {
    this.shadowDriver = driver;
  }

  /** 请求下一帧重算阴影贴图（仅 `host` 模式有意义；多次调用合并为一次）。 */
  requestShadowRefresh(): void {
    this.shadowRefreshPending = true;
  }

  /**
   * 按当前相机重算"阴影活跃区"。
   *
   * 必须由宿主在**渲染之前**（相机矩阵已定稿之后）调用：`shadowRefreshRelevant()`
   * 用的就是这里算出来的盒子，晚一帧收窄/放宽都会让判据落到错的帧上。
   */
  updateShadowRegion(): void {
    if (!this.shadowRegionGate) return;
    this.camera.updateMatrixWorld();
    // 先摆光源再算活跃区：`ShadowRegion` 用的是光源矩阵，顺序反了就会拿上一帧的盒子判据。
    this.shadowWindow.apply(this.camera.position, this.sun, this.sun.shadow.mapSize.x);
    this.shadowRegion.update(this.camera, this.sun, 0);
  }

  /**
   * 设置阴影窗口半径（米）。0 = 关闭，光源姿态回到调用方设定的整图覆盖。
   *
   * 语义是"以主相机为中心、边长 2r 的方盒内保证有影子"，盒外不投影。半径越小，
   * 阴影遍的提交越少、单位面积纹素越密（影子越锐），代价是远处物体失去投影。
   */
  setShadowWindow(radius: number): void {
    this.shadowWindow.setRadius(radius);
  }

  /** 当前阴影窗口半径（0 表示未启用）；报告与诊断读它。 */
  get shadowWindowRadius(): number {
    return this.shadowWindow.windowRadius;
  }

  /**
   * 这些会动的投影体里，有没有任何一个的影子上得了屏？
   *
   * 用来让"有东西在动就重算阴影"变成"有东西动、且它的影子可能在画面里才重算"。
   * 判据见 `ShadowRegion`：影子落在接收面上的点在光的坐标系里与投影体共享 xy，
   * 所以只要投影体不在"可见接收面的 xy 包围盒 × 阴影相机 z 量程"里，重算一遍得到的
   * 贴图与上一帧完全一样——可以直接跳过，像素不变。
   *
   * 还没算过区域时返回 true（宁可多算，不漏算）。
   */
  shadowRefreshRelevant(points: readonly { x: number; y: number; z: number }[], radius = 1.2): boolean {
    if (!this.shadowRegionGate) return true;
    return this.shadowRegion.anyRelevant(points, radius);
  }

  /** 关掉"投影体不可见就不重算阴影"的判据（排障用：想确认某帧的影子是否真的没变）。 */
  setShadowRegionGate(enabled: boolean): void {
    this.shadowRegionGate = enabled;
  }

  /**
   * 体积光通道宿主开关。
   *
   * `enabled = false`：强制关闭体积光（场景要透明空气透视，不要雾中光柱）；
   * `enabled = true`：回到管线默认口径（medium 及以上 + HDR 才启用）。
   * 与档位判定取交集，宿主不能在低档强制打开。
   */
  setVolumetricEnabled(enabled: boolean): void {
    if (this.volumetricGate === enabled) return;
    this.volumetricGate = enabled;
    // 体积光开关改变图节点与 RT 分配：重编译（签名不变不会重建）。
    if (this.resources) this.recompileGraph(false);
  }

  /**
   * 停止按对象剔投影体（2026-12-10 实测结论，别再往回走）。
   *
   * 装配后的世界里 1,948 个投影体有 1,720 个是 InstancedMesh（49,117 实例），一批的
   * 包围盒覆盖整张图，三家的视锥剔除已经"全都要"；装配后的几何
   * `geometry.boundingSphere` 还是无效值（实测半径 ~5.7e4 m），基于包围球的判据只会
   * 退化成永不否决。证据在 `scripts/shadow-cull-audit.mjs`。要压阴影段 draw 只能减少
   * 全量重算次数（静态/动态分图），不是按对象剔。
   */


  /** 开启/关闭帧时间自适应降档；管线自己降档后通过 onDemote 通知宿主。 */
  setAdaptiveQuality(options: AdaptiveQualityOptions | null): void {
    this.adaptive = options;
    this.perfTime = 0;
    this.perfFrames = 0;
    this.slowTime = 0;
  }

  /** 每帧调用；窗口满了才评估一次，避免个别卡顿直接触发降档。 */
  private trackFrame(dt: number): void {
    const adaptive = this.adaptive;
    if (!adaptive) return;
    const window = adaptive.window ?? 0.5;
    this.perfTime += Math.min(Math.max(dt, 0), 0.1);
    this.perfFrames += 1;
    if (this.perfTime < window) return;
    const average = this.perfTime / this.perfFrames;
    this.perfTime = 0;
    this.perfFrames = 0;
    this.slowTime = average > (adaptive.slowFrame ?? 0.03) ? this.slowTime + window : 0;
    if (this.slowTime < (adaptive.demoteAfter ?? 5)) return;
    this.slowTime = 0;
    const next = qualityBelow(this.quality, adaptive.floor ?? 'low');
    if (!next) return;
    this.setQuality(next);
    adaptive.onDemote?.(next);
  }

  /** 整屏绘制：本管线唯一持有全屏三角形与渲染器的地方。 */
  private pass(mat: THREE.ShaderMaterial, target: THREE.WebGLRenderTarget | null): void {
    this.quad.material = mat;
    this.renderer.setRenderTarget(target);
    this.renderer.render(this.quadScene, this.quadCam);
  }

  /**
   * 包一段渲染，累计该段的 draw call。
   *
   * 口径：两次 `info.render.calls` 的差。`autoReset` 开着时每次 render 后清零、
   * 差值与单次调用数一致；性能模式下宿主关掉 autoReset，差值同样成立。
   */
  private measure(key: string, work: () => void): void {
    // 测试替身常常没有 `info.render`：计量只做"有就记"，不能因此让整帧渲染抛错。
    const counters = this.renderer.info?.render as { calls?: number; triangles?: number } | undefined;
    const before = counters?.calls ?? 0;
    const beforeTriangles = counters?.triangles ?? 0;
    work();
    const after = counters?.calls ?? 0;
    const afterTriangles = counters?.triangles ?? 0;
    const delta = after - before;
    const triangleDelta = afterTriangles - beforeTriangles;
    this.framePassCalls[key] = (this.framePassCalls[key] ?? 0) + (delta > 0 ? delta : 0);
    this.framePassTriangles[key] = (this.framePassTriangles[key] ?? 0) + (triangleDelta > 0 ? triangleDelta : 0);
  }

  /**
   * 调度一个流水级：建一帧只读 ctx（inputs 是本帧已产出的句柄，outputs 为空收集器），
   * execute 完把 outputs 并回句柄表，供下一级按名消费。
   */
  private runPass(pass: RenderPass, inputs: Readonly<Record<string, THREE.Texture | null>>): void {
    const outputs: Record<string, THREE.Texture | null> = {};
    const ctx: FrameContext = {
      renderer: this.renderer,
      camera: this.camera,
      viewCamera: this.viewCamera,
      sun: this.sun,
      dt: this.frameDt,
      time: this.frameTime,
      width: this.width,
      height: this.height,
      targets: this.resources!,
      state: this.frameState,
      inputs,
      outputs,
      exposure: this.exposure,
      bloomStrength: this.bloomPass.strength,
      streakStrength: this.bloomPass.streakStrength,
      sunScreen: this.tmpSunScreen,
      sunStrength: this.sunStrength,
      motion: this.motion,
    };
    const startedAt = nowMs();
    this.measure(pass.name, () => pass.execute(ctx));
    this.framePassTimings[pass.name] = Math.max(0, nowMs() - startedAt);
    for (const name of Object.keys(outputs)) this.handles[name] = outputs[name];
  }

  /** 把编译后的槽位解析翻译成此刻可用的纹理；缺失（optional/被裁）一律显式 null。 */
  private resolvePassInputs(node: CompiledFrameGraphNode<RenderPass>): Record<string, THREE.Texture | null> {
    const inputs: Record<string, THREE.Texture | null> = {};
    for (const [slot, resource] of Object.entries(node.inputs)) {
      inputs[slot] = resource === null ? null : (this.handles[resource] ?? null);
    }
    return inputs;
  }

  /** 帧初：句柄表只留场景输入；帧末清空，Pass 无法跨帧缓存纹理引用。 */
  private beginFrame(): void {
    for (const name of Object.keys(this.handles)) delete this.handles[name];
    this.handles[POST_HANDLES.sceneColor] = this.rtScene.texture;
    this.handles[POST_HANDLES.sceneDepth] = this.rtScene.depthTexture;
  }

  private endFrame(): void {
    for (const name of Object.keys(this.handles)) delete this.handles[name];
  }

  /** 玩法键只在这里 clamp 一次；missing/非有限数给 0，Pass 侧再兜一层。 */
  private collectState(state: PostState | undefined): void {
    this.frameState[GRADE_STATE_KEYS.damage] = clampUnit(state?.damage);
    this.frameState[GRADE_STATE_KEYS.lowHealth] = clampUnit(state?.lowHealth);
    this.frameState[GRADE_STATE_KEYS.ads] = clampUnit(state?.ads);
  }

  /** 平面反射：镜像相机渲染一次场景，供地面水洼按投影坐标采样。 */
  private renderReflection(cam: THREE.PerspectiveCamera): void {
    const sink = this.reflection;
    if (!sink || this.planarScale <= 0 || !this.hdr) {
      if (sink) sink.uReflectOn.value = 0;
      return;
    }
    // 隔帧复用：目标纹理与镜像 VP 一起保留，等价于"反射慢 N 帧"，不会出现错位。
    this.reflectTick += 1;
    if (this.reflectInterval > 1 && this.reflectReady && this.reflectTick % this.reflectInterval !== 0) {
      sink.tReflect.value = this.rtReflect.texture;
      sink.uReflectOn.value = 1;
      return;
    }
    const hidden: THREE.Object3D[] = [];
    this.scene.traverse((o) => {
      if ((o.userData.noReflect || o.userData.weapon) && o.visible) {
        o.visible = false;
        hidden.push(o);
      }
    });
    for (const child of cam.children) {
      if (child.visible && child.type !== 'Light') {
        child.visible = false;
        hidden.push(child);
      }
    }

    cam.updateMatrixWorld();
    this.tmpRefPos.setFromMatrixPosition(cam.matrixWorld);
    this.tmpRefFwd.set(0, 0, -1).applyQuaternion(cam.quaternion);
    this.tmpRefUp.set(0, 1, 0).applyQuaternion(cam.quaternion);
    // S3：镜面高度参数化（sink.uPlaneY 缺省 0 = 旧 y=0 行为；湖面 ≈0.35 / 海面 −0.85）
    const planeY = sink.uPlaneY?.value ?? 0;
    this.mirrorCam.position.set(this.tmpRefPos.x, 2 * planeY - this.tmpRefPos.y, this.tmpRefPos.z);
    this.tmpRefFwd.y *= -1;
    this.tmpRefUp.y *= -1;
    this.mirrorCam.up.copy(this.tmpRefUp);
    this.tmpRefTarget.copy(this.mirrorCam.position).add(this.tmpRefFwd);
    this.mirrorCam.lookAt(this.tmpRefTarget);
    this.mirrorCam.fov = cam.fov;
    this.mirrorCam.aspect = cam.aspect;
    this.mirrorCam.near = cam.near;
    this.mirrorCam.far = cam.far;
    this.mirrorCam.updateProjectionMatrix();
    this.mirrorCam.updateMatrixWorld();
    sink.uMirrorVP.value
      .copy(this.mirrorCam.projectionMatrix)
      .multiply(this.mirrorCam.matrixWorldInverse);

    this.renderer.setRenderTarget(this.rtReflect);
    this.renderer.clear();
    this.renderer.render(this.scene, this.mirrorCam);

    for (const o of hidden) o.visible = true;
    sink.tReflect.value = this.rtReflect.texture;
    sink.uReflectOn.value = 1;
    this.reflectReady = true;
  }

  /** 平面反射的重算间隔（帧）：1 = 每帧，N = 每 N 帧重画一次（其余帧复用上一张）。 */
  setReflectionInterval(frames: number): void {
    this.reflectInterval = Math.max(1, Math.floor(frames));
    if (this.reflectInterval === 1) this.reflectTick = 0;
  }

  get reflectionInterval(): number {
    return this.reflectInterval;
  }

  /** 武器层：所有世界深度消费者（SSAO/体积光）跑完后再补渲并清深度。 */
  private drawViewLayer(): void {
    this.renderer.setRenderTarget(this.rtScene);
    this.renderer.autoClear = false;
    this.renderer.clearDepth();
    this.renderer.render(this.scene, this.viewCamera);
    this.renderer.autoClear = true;
  }

  /** 相机角速度近似成屏幕位移（只做单向拖尾），并算太阳屏幕位置与可见度。 */
  private updateFrameScalars(cam: THREE.PerspectiveCamera): void {
    if (this.hasPrevCam && this.motionBlur > 0) {
      this.tmpCamQuat.copy(this.prevCamQuat).invert().multiply(cam.quaternion);
      this.tmpCamEuler.setFromQuaternion(this.tmpCamQuat, 'YXZ');
      const targetX = THREE.MathUtils.clamp(-this.tmpCamEuler.y * 0.18, -0.03, 0.03);
      const targetY = THREE.MathUtils.clamp(this.tmpCamEuler.x * 0.18, -0.03, 0.03);
      this.motion.x += (targetX - this.motion.x) * 0.55;
      this.motion.y += (targetY - this.motion.y) * 0.55;
    } else {
      this.motion.set(0, 0);
    }
    this.prevCamQuat.copy(cam.quaternion);
    this.hasPrevCam = true;

    this.tmpSunDir.copy(this.sun.position).normalize();
    this.tmpCamPos.setFromMatrixPosition(cam.matrixWorld);
    this.tmpSunNdc.copy(this.tmpCamPos).addScaledVector(this.tmpSunDir, 600).project(cam);
    this.tmpCamFwd.set(0, 0, -1).applyQuaternion(cam.quaternion);
    const facing = Math.max(0, this.tmpCamFwd.dot(this.tmpSunDir));
    const onScreen =
      this.tmpSunNdc.z < 1 &&
      Math.abs(this.tmpSunNdc.x) < 1.15 &&
      Math.abs(this.tmpSunNdc.y) < 1.15;
    this.tmpSunScreen.set(this.tmpSunNdc.x * 0.5 + 0.5, this.tmpSunNdc.y * 0.5 + 0.5);
    this.sunStrength = onScreen ? Math.pow(facing, 1.5) : 0;
  }

  /** 0 关闭，1 正常强度；只影响调色阶段的相机拖尾。 */
  setMotionBlur(strength: number): void {
    this.motionBlur = Math.max(0, Math.min(1, strength));
    if (this.motionBlur === 0) this.motion.set(0, 0);
  }

  render(dt: number, time: number, state?: PostState): void {
    this.trackFrame(dt);
    this.frameDt = dt;
    this.frameTime = time;
    this.collectState(state);
    for (const key of Object.keys(this.framePassCalls)) delete this.framePassCalls[key];
    for (const key of Object.keys(this.framePassTriangles)) delete this.framePassTriangles[key];
    for (const key of Object.keys(this.framePassTimings)) delete this.framePassTimings[key];

    const cam = this.camera;
    const rank = qualityRank(this.quality);
    const compiled = this.compiledGraph;
    if (!compiled) throw new Error('PostPipeline: 帧图尚未编译（先 setSize）');

    // 0. 平面反射（阴影贴图通常也在这里更新，主渲染复用）
    this.frame++;
    if (this.shadowDriver === 'host') {
      // 宿主策略（如 ShadowBudget）：只兑现它上报的这一次刷新，首帧兜底一次。
      this.renderer.shadowMap.needsUpdate = this.shadowRefreshPending || this.frame < 2;
      this.shadowRefreshPending = false;
    } else {
      // test/low 每 4 帧、medium 每 3 帧、high 每 2 帧、ultra 每帧刷新阴影。
      const shadowInterval = rank >= 4 ? 1 : rank === 3 ? 2 : rank === 2 ? 3 : 4;
      this.renderer.shadowMap.needsUpdate = this.frame < 2 || this.frame % shadowInterval === 0;
    }
    // 阴影不再单独手调 `shadowMap.render`：`autoUpdate=false` 只是"不每帧重算"，
    // 置脏后的那一次由下面反射段/主场景的 `renderer.render` 内部消费 `needsUpdate` 完成。
    // 在 `renderer.render` 之外直接调阴影，three 的 `setProgram` 会读到 null 的
    // `currentRenderState.state` 并抛 TypeError；`FrameLoop.tick` 一旦抛错就不再排下一帧，
    // 整局定格——线上表现就是"进图就卡死"。代价是阴影的 draw call 记进反射/主场景段。
    this.measure('reflection', () => this.renderReflection(cam));

    // 1. 场景 → HDR
    this.measure('main', () => {
      this.renderer.setRenderTarget(this.rtScene);
      this.renderer.clear();
      this.renderer.render(this.scene, cam);
    });
    this.beginFrame();

    // 图裁剪与 Pass 自身开关保持同一口径：被裁的 pass 不出现在编译结果里，也不会被调用。
    this.ssaoPass.enabled = this.ssaoEnabled();
    this.volumetricPass.enabled = this.volumetricEnabled();
    this.bloomPass.enabled = this.bloomEnabled();
    // Bloom 被裁时清掉上一帧残留强度：调色按「关闭」采样。
    if (!compiled.names.includes(this.bloomPass.name)) {
      this.bloomPass.strength = 0;
      this.bloomPass.streakStrength = 0;
    }

    for (const node of compiled.nodes) {
      // 武器层：所有世界深度消费者（SSAO/体积光）跑完后、合成前再补渲并清深度。
      if (node.name === this.compositePass.name) {
        this.measure('view', () => this.drawViewLayer());
      }
      if (node.name === this.gradePass.name) this.updateFrameScalars(cam);
      this.runPass(node.payload, this.resolvePassInputs(node));
    }

    this.lastPassCalls = { ...this.framePassCalls };
    this.lastPassTriangles = { ...this.framePassTriangles };
    this.lastPassTimings = { ...this.framePassTimings };
    this.endFrame();
  }

  /**
   * 上一帧的分段提交计数：`main` / `reflection` / `shadow` / `view` / 各后处理 pass 名。
   *
   * 只在整帧渲染完成后更新，读到的永远是完整一帧；性能门禁按「最贵单段」判定，
   * 避免总数下降但某一段（例如阴影）反而变贵的假优化。
   */
  passStats(): Record<string, number> {
    return { ...this.lastPassCalls };
  }

  /**
   * 上一帧的分段三角形数。与 `passStats()` 配合是"无损"的硬证据：
   * 同机位同冻结时钟下，合批前后每段三角形应完全一致——数字不变，说明没有少画。
   */
  passTriangleStats(): Record<string, number> {
    return { ...this.lastPassTriangles };
  }

  /** 上一帧各活动后处理 pass 的 execute 耗时（毫秒）。被图裁掉的 pass 不出现。 */
  passTimings(): Record<string, number> {
    return { ...this.lastPassTimings };
  }

  /** 当前帧图快照（诊断/测试）：活动节点、被裁节点、按需分配的目标与签名。 */
  frameGraphState(): {
    readonly names: readonly string[];
    readonly culled: readonly string[];
    readonly requiredTargets: readonly string[];
    readonly builtTargets: readonly string[];
    readonly signature: string;
  } {
    const compiled = this.compiledGraph;
    return {
      names: compiled?.names ?? [],
      culled: compiled?.culled ?? [],
      requiredTargets: compiled?.requiredTargets ?? [],
      builtTargets: [...this.rtPool.builtTargets],
      signature: this.graphSignature,
    };
  }

  /** 阴影窗口当前状态（中心 + 光空间基）；未启用时 `active=false`。宿主据此预筛投影候选。 */
  shadowWindowState(): {
    readonly active: boolean;
    readonly radius: number;
    readonly center: { readonly x: number; readonly y: number; readonly z: number };
    readonly right: { readonly x: number; readonly y: number; readonly z: number };
    readonly up: { readonly x: number; readonly y: number; readonly z: number };
  } {
    return this.shadowWindow.state();
  }

  /**
   * 门面释放收口：先逐个 Pass 释放（材质/自建模糊核），再释目标池，
   * 最后把共享几何/贴图按引用计数归还（最后一个使用者才真正 dispose）。
   * 幂等：重复调用直接返回。
   */
  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;

    for (const pass of this.passes) pass.dispose();
    this.blurPass.dispose();
    this.quadInitialMaterial.dispose();
    this.rtPool.dispose();

    this.shared.release(RENDER_POST_SHARED_KEYS.quadGeometry);
    this.shared.release(RENDER_POST_SHARED_KEYS.lensDirt);
    this.endFrame();
  }

  /** @internal 存活 RT 数；自检与测试断言「连续多帧无泄漏、dispose 后归零」。 */
  get renderTargetCount(): number {
    return this.rtPool.liveCount;
  }
}

/** 玩法键 clamp 到 0..1；缺失或非有限数一律 0（不静默当 1 放行）。 */
function clampUnit(value: number | undefined): number {
  if (typeof value !== 'number' || !Number.isFinite(value)) return 0;
  return Math.min(1, Math.max(0, value));
}

/** 高精度时钟兜底：测试替身/极老环境没有 performance 时退化为 0。 */
function nowMs(): number {
  return typeof performance !== 'undefined' && typeof performance.now === 'function'
    ? performance.now()
    : 0;
}
