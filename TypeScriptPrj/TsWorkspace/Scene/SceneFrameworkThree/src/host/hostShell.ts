/**
 * 宿主渲染壳（产品侧可组合单元）。
 *
 * 持有三条宿主路径（对局壳 / 探针 / 面板）共用的基础件：WebGLRenderer、场景、世界相机、
 * 容器尺寸观察器与释放接线。游戏壳表现模块（后处理链 / 武器层双相机 / 天空 / 自适应 /
 * 环境烘焙 / 阴影预算）由外层按档位插入，壳本身不分配这些子系统。
 */
import * as THREE from 'three';
import { resolveViewportSize, type ViewportSize } from 'scene-framework';
import {
  ShaderErrorCollector,
  type ShaderDiagnosticsSnapshot,
  type ShaderErrorStage,
  type ShaderIssue,
} from './shaderErrorCollector.js';

/** 透视世界相机构造参数。 */
export interface HostPerspectiveCameraOptions {
  readonly type: 'perspective';
  /** 初始视场角（度）。 */
  readonly fov: number;
  /** 近裁剪面。 */
  readonly near: number;
  /** 远裁剪面。 */
  readonly far: number;
}

/** 正交世界相机构造参数（正视阵列 / 检视台等无透视畸变场景）。 */
export interface HostOrthographicCameraOptions {
  readonly type: 'orthographic';
  /** 正交垂直视高（全高，米）。 */
  readonly viewSize: number;
  /** 近裁剪面。 */
  readonly near: number;
  /** 远裁剪面。 */
  readonly far: number;
}

/** 世界相机构造参数：默认透视；显式 `type: 'orthographic'` 才建正交相机。 */
export type HostCameraOptions = HostPerspectiveCameraOptions | HostOrthographicCameraOptions;

/** 渲染器基础开关；影调 / 清色 / 阴影等宿主级配置由外层在构造后按需设置。 */
export interface HostRendererOptions {
  /** 抗锯齿（默认关）。 */
  readonly antialias?: boolean;
  /** 保留绘图缓冲（截图 / 贴图读取用，默认关）。 */
  readonly preserveDrawingBuffer?: boolean;
  /** 影调映射（默认 `NoToneMapping`，对局壳口径；检视宿主可传 `ACESFilmicToneMapping`）。 */
  readonly toneMapping?: THREE.ToneMapping;
  /** 影调曝光（默认 1）。 */
  readonly toneMappingExposure?: number;
  /** 清色（不传则沿用渲染器默认黑；面板 / 检视宿主可按背景声明传入）。 */
  readonly clearColor?: number;
  /** 阴影贴图总开关（默认关）；`autoUpdate` / 具体类型由外层按档位设置。 */
  readonly shadowMapEnabled?: boolean;
  /** 阴影贴图类型（默认不覆盖 three 内置口径）。 */
  readonly shadowMapType?: THREE.ShadowMapType;
}

/** 宿主壳装配选项。 */
export interface HostShellOptions {
  readonly camera: HostCameraOptions;
  readonly renderer?: HostRendererOptions;
}

/**
 * 宿主渲染壳：renderer / scene / 世界相机 / 观察器 / 释放接线。
 *
 * - 视口尺寸唯一来源是挂载容器，窗口尺寸只在容器未布局（0）时兜底；
 * - 观察器与窗口 resize 都回注 `onResize` 回调，由宿主决定如何同步相机 / 渲染目标；
 * - `dispose` 只回收壳持有的基础件，子系统（后处理 / 分层相机等）由外层先释放。
 */
export class RenderHostShell {
  readonly renderer: THREE.WebGLRenderer;
  readonly scene: THREE.Scene;
  /** 透视世界相机；正交分支下为 null。 */
  readonly camera: THREE.PerspectiveCamera | null;
  /** 正交世界相机；透视分支下为 null。 */
  readonly orthoCamera: THREE.OrthographicCamera | null;
  readonly container: HTMLElement;
  /** 着色器编译 / 链接失败采集器（挂 renderer.debug.onShaderError，替代 three 默认只打日志）。 */
  readonly shaderErrors = new ShaderErrorCollector();

  private readonly resizeObserver: ResizeObserver;
  private readonly handleResize: () => void;

  /** 尺寸变化回调；由宿主挂接（如重推视口 / 相机投影 / 后处理 RT）。 */
  onResize?: () => void;
  /** 新着色器失败回调（已去重累加后的记录）；由渲染系统挂接做聚合日志与对外诊断。 */
  onShaderError?: (issue: ShaderIssue) => void;

  constructor(container: HTMLElement, options: HostShellOptions) {
    this.container = container;
    const rendererOptions = options.renderer ?? {};

    this.renderer = new THREE.WebGLRenderer({
      antialias: rendererOptions.antialias ?? false,
      preserveDrawingBuffer: rendererOptions.preserveDrawingBuffer ?? false,
      powerPreference: 'high-performance',
    });
    this.installShaderErrorHook();
    this.renderer.toneMapping = rendererOptions.toneMapping ?? THREE.NoToneMapping;
    this.renderer.toneMappingExposure = rendererOptions.toneMappingExposure ?? 1;
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    if (rendererOptions.clearColor !== undefined) {
      this.renderer.setClearColor(rendererOptions.clearColor, 1);
    }
    if (rendererOptions.shadowMapEnabled !== undefined) {
      this.renderer.shadowMap.enabled = rendererOptions.shadowMapEnabled;
    }
    if (rendererOptions.shadowMapType !== undefined) {
      this.renderer.shadowMap.type = rendererOptions.shadowMapType;
    }

    this.scene = new THREE.Scene();

    if (options.camera.type === 'orthographic') {
      const halfH = options.camera.viewSize / 2;
      this.orthoCamera = new THREE.OrthographicCamera(-halfH, halfH, halfH, -halfH, options.camera.near, options.camera.far);
      this.camera = null;
      this.scene.add(this.orthoCamera);
    } else {
      this.camera = new THREE.PerspectiveCamera(options.camera.fov, 1, options.camera.near, options.camera.far);
      this.camera.rotation.order = 'YXZ';
      this.orthoCamera = null;
      this.scene.add(this.camera);
    }

    this.handleResize = () => this.onResize?.();
    this.resizeObserver = new ResizeObserver(this.handleResize);
    this.resizeObserver.observe(container);
    window.addEventListener('resize', this.handleResize);

    container.appendChild(this.renderer.domElement);
  }

  /** 解析当前视口：容器 CSS 尺寸 → 宽高比 → 像素比（委托框架中性纯函数）。 */
  readViewport(renderScale: number, dprCap: number): ViewportSize {
    return resolveViewportSize({
      containerWidth: this.container.clientWidth,
      containerHeight: this.container.clientHeight,
      windowWidth: window.innerWidth,
      windowHeight: window.innerHeight,
      devicePixelRatio: window.devicePixelRatio,
      renderScale,
      dprCap,
    });
  }

  /** 当前着色器失败诊断快照（HUD / 控制台桥 / 门禁共用口径）。 */
  shaderDiagnostics(): ShaderDiagnosticsSnapshot {
    return this.shaderErrors.snapshot();
  }

  /**
   * 接管 three 的 `debug.onShaderError`：保留「控制台可见」的默认语义，同时把失败事实记入
   * `shaderErrors` 并转交 `onShaderError`。自定义回调会顶掉 three 的默认报错输出，因此这里
   * 自行补一条聚合 `console.error`，不得静默吞掉。
   */
  private installShaderErrorHook(): void {
    this.renderer.debug.checkShaderErrors = true;
    this.renderer.debug.onShaderError = (gl, program, glVertexShader, glFragmentShader) => {
      const programLog = (gl.getProgramInfoLog(program) ?? '').trim();
      const vertexLog = (gl.getShaderInfoLog(glVertexShader) ?? '').trim();
      const fragmentLog = (gl.getShaderInfoLog(glFragmentShader) ?? '').trim();
      const linked = gl.getProgramParameter(program, gl.LINK_STATUS) === true;
      if (linked && programLog.length === 0 && vertexLog.length === 0 && fragmentLog.length === 0) return;
      const stage: ShaderErrorStage = vertexLog.length > 0 && fragmentLog.length > 0
        ? 'program'
        : vertexLog.length > 0
          ? 'vertex'
          : fragmentLog.length > 0
            ? 'fragment'
            : 'program';
      const log = [
        programLog || (linked ? '' : '程序链接失败（无链接日志）'),
        vertexLog ? `vertex:\n${vertexLog}` : '',
        fragmentLog ? `fragment:\n${fragmentLog}` : '',
      ].filter((part) => part.length > 0).join('\n') || '着色器编译失败（无日志）';
      const issue = this.shaderErrors.record({ stage, log });
      console.error(`THREE.WebGLProgram: Shader Error\n${log}`);
      if (issue) this.onShaderError?.(issue);
    };
  }

  /** 释放壳持有的观察器 / 监听 / 渲染器，并摘除画布。子系统释放由外层先完成。 */
  dispose(): void {
    this.resizeObserver.disconnect();
    window.removeEventListener('resize', this.handleResize);
    this.onShaderError = undefined;
    this.renderer.debug.onShaderError = null;
    this.renderer.dispose();
    if (this.renderer.domElement.parentElement === this.container) {
      this.container.removeChild(this.renderer.domElement);
    }
  }
}
