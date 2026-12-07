/**
 * 离屏 PBR 预览（切片 04-A）。
 *
 * 目标：给预览补一条 three 的离屏渲染路径——PBR 材质、方向光阴影、环境光探针（IBL）、
 * 抗锯齿（MSAA）——出的是「同一套相机」的位图，方便与 CPU 光栅逐视图对账。
 *
 * 三条纪律：
 * 1. **相机不由这里决定**：一律从 `camera.ts` 的 `ViewFrame` 建正交相机，取景规则与
 *    CPU 路径完全同源，否则两条路径的位图无法比较。
 * 2. **不可用就明说**：离屏上下文是可选能力。Node/CI 没有 WebGL 上下文时返回
 *    `status: "unavailable"`，由调用方回退 `raster.ts` 并把兜底来源写进 report——
 *    绝不在这里偷偷出一张「看起来像 PBR」的图。
 * 3. **资源必须收回**：渲染器、几何、材质、环境探针、RenderTarget 全部在 finally 里释放，
 *    与切片 03-E 的释放口径一致（谁创建谁释放，不留悬空引用）。
 *
 * 刻意不做：不跑玩法后处理（PostPipeline 的 Pass 链留给运行时画面），不回读深度缓冲
 * （因此 `meanDepth` 记为 null，而不是编一个数）。
 */

import * as THREE from "three";
import { type ViewFrame, type ViewName, frameView } from "./camera.js";
import { averageHash } from "./raster.js";
import type { TriSoup } from "./soup.js";

/** 离屏上下文句柄：渲染器由本模块释放，句柄自身（canvas/gl 上下文）由提供方释放。 */
export interface OffscreenHandle {
  readonly renderer: THREE.WebGLRenderer;
  readonly dispose?: () => void;
  /** 用于 report 标注来源（如 "headless-gl" / "OffscreenCanvas" / 测试注入）。 */
  readonly label?: string;
}

/** 上下文获取器：给不到上下文返回 null（而不是抛错）。 */
export type OffscreenAcquirer = (size: number) => OffscreenHandle | null;

export interface OffscreenOptions {
  readonly size: number;
  readonly views: readonly ViewName[];
  readonly gutter: number;
  /** MSAA 采样数；<2 视为关闭，缺省 4。 */
  readonly samples?: number;
  /** 方向光阴影贴图，缺省 true。 */
  readonly shadows?: boolean;
  /** 环境光探针强度；0 关闭 IBL，缺省 0.6。 */
  readonly environmentIntensity?: number;
  /** 上下文获取器（测试注入或宿主注入）；缺省按当前宿主探测。 */
  readonly acquire?: OffscreenAcquirer;
}

/** 单视图统计；离屏路径不回读深度，`meanDepth` 恒为 null（不是 0）。 */
export interface OffscreenViewSummary {
  readonly view: ViewName;
  readonly coverage: number;
  readonly bbox: readonly [number, number, number, number];
  readonly meanDepth: null;
  readonly hash: string;
}

export interface OffscreenRender {
  readonly status: "rendered";
  readonly rgba: Uint8Array;
  readonly width: number;
  readonly height: number;
  readonly size: number;
  readonly gutter: number;
  readonly views: readonly OffscreenViewSummary[];
  readonly rendererLabel: string;
  readonly samples: number;
  readonly shadows: boolean;
  readonly environmentIntensity: number;
  /** 环境探针是否真的生效（PMREM 失败时降级为无 IBL，并如实记 false）。 */
  readonly environmentApplied: boolean;
}

export type OffscreenUnavailableReason = "context-unavailable" | "render-failed";

export interface OffscreenUnavailable {
  readonly status: "unavailable";
  readonly reason: OffscreenUnavailableReason;
  readonly message: string;
}

export type OffscreenResult = OffscreenRender | OffscreenUnavailable;

/** 与 CPU 光栅同一光向，便于两条路径观感一致。 */
const LIGHT_DIRECTION: readonly [number, number, number] = (() => {
  const x = 0.35;
  const y = 0.8;
  const z = 0.45;
  const length = Math.hypot(x, y, z);
  return [x / length, y / length, z / length];
})();

const AMBIENT_INTENSITY = 0.35;
const KEY_INTENSITY = 2.2;

/**
 * 默认上下文获取：优先 OffscreenCanvas，其次 document canvas。
 *
 * Node 里两者都没有（也没有 headless-gl），于是拿不到 webgl2 上下文 → 返回 null，
 * 上层回退 CPU 光栅。这是「能力缺失」而不是「渲染失败」，两者在 report 里要能区分。
 */
function defaultAcquire(size: number): OffscreenHandle | null {
  const globalScope = globalThis as unknown as {
    OffscreenCanvas?: new (width: number, height: number) => {
      width: number;
      height: number;
      getContext: (type: string, attributes?: Record<string, unknown>) => unknown;
    };
    document?: { createElement: (tag: string) => unknown };
  };

  let canvas: unknown = null;
  let label = "";
  try {
    if (typeof globalScope.OffscreenCanvas === "function") {
      canvas = new globalScope.OffscreenCanvas(size, size);
      label = "OffscreenCanvas";
    } else if (globalScope.document) {
      const element = globalScope.document.createElement("canvas") as {
        width: number;
        height: number;
        getContext: (type: string, attributes?: Record<string, unknown>) => unknown;
      };
      element.width = size;
      element.height = size;
      canvas = element;
      label = "DOMCanvas";
    }
  } catch {
    return null;
  }
  if (!canvas) return null;

  try {
    const context = (canvas as { getContext: (type: string, attributes?: Record<string, unknown>) => unknown }).getContext(
      "webgl2",
      { antialias: false, alpha: true, depth: true, stencil: false, preserveDrawingBuffer: false },
    );
    if (!context) return null;
    const renderer = new THREE.WebGLRenderer({
      canvas: canvas as HTMLCanvasElement,
      context: context as WebGL2RenderingContext,
      antialias: false,
      alpha: true,
    });
    return { renderer, label };
  } catch {
    return null;
  }
}

/** 三角汤 → 非索引几何（位置 / 法线 / 顶点色），与光栅路径吃同一份数据。 */
function buildGeometry(soup: TriSoup): THREE.BufferGeometry {
  const vertexCount = soup.triangleCount * 3;
  const positions = new Float32Array(vertexCount * 3);
  const normals = new Float32Array(vertexCount * 3);
  const colors = new Float32Array(vertexCount * 3);

  positions.set(soup.positions.subarray(0, vertexCount * 3));
  normals.set(soup.normals.subarray(0, vertexCount * 3));
  for (let triangle = 0; triangle < soup.triangleCount; triangle++) {
    const tintIndex = triangle * 3;
    const r = soup.tints[tintIndex];
    const g = soup.tints[tintIndex + 1];
    const b = soup.tints[tintIndex + 2];
    for (let corner = 0; corner < 3; corner++) {
      const at = (triangle * 3 + corner) * 3;
      colors[at] = r;
      colors[at + 1] = g;
      colors[at + 2] = b;
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.BufferAttribute(normals, 3));
  geometry.setAttribute("color", new THREE.BufferAttribute(colors, 3));
  return geometry;
}

/** 世界空间环境探针：一张等距柱状投影的天地渐变，经 PMREM 卷积成 IBL。 */
function buildEnvironment(
  renderer: THREE.WebGLRenderer,
): { texture: THREE.Texture; dispose: () => void } | null {
  const width = 32;
  const height = 16;
  const rgba = new Uint8Array(width * height * 4);
  for (let y = 0; y < height; y++) {
    // v=0 为天顶，v=1 为地面：上亮下暗，给出稳定的方向感。
    const t = y / (height - 1);
    const sky = 214 - 128 * t;
    const ground = 96 - 40 * t;
    const value = Math.round(t < 0.5 ? sky : ground);
    for (let x = 0; x < width; x++) {
      const at = (y * width + x) * 4;
      rgba[at] = value;
      rgba[at + 1] = value;
      rgba[at + 2] = Math.min(255, value + 8);
      rgba[at + 3] = 255;
    }
  }

  const source = new THREE.DataTexture(rgba, width, height, THREE.RGBAFormat);
  source.mapping = THREE.EquirectangularReflectionMapping;
  source.colorSpace = THREE.SRGBColorSpace;
  source.needsUpdate = true;

  let pmrem: THREE.PMREMGenerator | null = null;
  try {
    pmrem = new THREE.PMREMGenerator(renderer);
    pmrem.compileEquirectangularShader();
    const target = pmrem.fromEquirectangular(source);
    const texture = target.texture;
    return {
      texture,
      dispose: () => {
        target.dispose();
        pmrem?.dispose();
        source.dispose();
      },
    };
  } catch {
    // 上下文不足以卷积探针（如注入的测试渲染器）：如实降级为无 IBL，由结果里的
    // environmentApplied=false 标注，不假装探针生效。
    pmrem?.dispose();
    source.dispose();
    return null;
  }
}

/** ViewFrame → 正交相机：取景半宽、中心、上方向全部由 frame 决定。 */
function buildCamera(soup: TriSoup, frame: ViewFrame): THREE.OrthographicCamera {
  const scale = frame.scale;
  const near = Math.max(1e-3, scale * 0.01);
  const far = Math.max(near * 2, scale * 16);
  const distance = (near + far) / 2;

  const camera = new THREE.OrthographicCamera(-scale, scale, scale, -scale, near, far);
  camera.position.set(
    frame.center[0] + frame.forward[0] * distance,
    frame.center[1] + frame.forward[1] * distance,
    frame.center[2] + frame.forward[2] * distance,
  );
  camera.up.set(frame.up[0], frame.up[1], frame.up[2]);
  camera.lookAt(frame.center[0], frame.center[1], frame.center[2]);
  return camera;
}

function buildLights(soup: TriSoup, shadows: boolean): { group: THREE.Group; dispose: () => void } {
  const group = new THREE.Group();

  const ambient = new THREE.HemisphereLight(0xffffff, 0x333338, AMBIENT_INTENSITY);
  group.add(ambient);

  const key = new THREE.DirectionalLight(0xffffff, KEY_INTENSITY);
  key.position.set(LIGHT_DIRECTION[0], LIGHT_DIRECTION[1], LIGHT_DIRECTION[2]);
  key.target.position.set(0, 0, 0);
  if (shadows) {
    key.castShadow = true;
    const diagonal = Math.max(
      1e-3,
      Math.hypot(
        soup.bounds.max[0] - soup.bounds.min[0],
        soup.bounds.max[1] - soup.bounds.min[1],
        soup.bounds.max[2] - soup.bounds.min[2],
      ),
    );
    key.shadow.mapSize.set(512, 512);
    key.shadow.bias = -0.0005;
    const shadowCamera = key.shadow.camera as THREE.OrthographicCamera;
    shadowCamera.left = -diagonal;
    shadowCamera.right = diagonal;
    shadowCamera.top = diagonal;
    shadowCamera.bottom = -diagonal;
    shadowCamera.near = 0;
    shadowCamera.far = Math.max(1, diagonal * 4);
    shadowCamera.updateProjectionMatrix();
  }
  group.add(key);
  group.add(key.target);

  return {
    group,
    dispose: () => {
      // DirectionalLight / HemisphereLight 不持有 GPU 资源；阴影贴图由渲染器随
      // light.shadow.dispose 回收，这里显式调用一次。
      key.shadow.dispose();
    },
  };
}

/** 单视图 RGBA：从 RenderTarget 回读并按光栅路径的 y 向下约定翻转行序。 */
function readViewBuffer(
  renderer: THREE.WebGLRenderer,
  target: THREE.WebGLRenderTarget,
  size: number,
): Uint8Array {
  const raw = new Uint8Array(size * size * 4);
  renderer.readRenderTargetPixels(target, 0, 0, size, size, raw);

  // glReadPixels 的行从底往上；光栅路径的像素 y 从上往下，所以这里必须翻转，
  // 否则同一视角两条路径的位图上下颠倒，对账会全错。
  const flipped = new Uint8Array(size * size * 4);
  for (let y = 0; y < size; y++) {
    const source = (size - 1 - y) * size * 4;
    flipped.set(raw.subarray(source, source + size * 4), y * size * 4);
  }
  return flipped;
}

function computeSummary(view: ViewName, rgba: Uint8Array, size: number): OffscreenViewSummary {
  const total = size * size;
  const mask = new Uint8Array(total);
  let covered = 0;
  let minX = size;
  let minY = size;
  let maxX = -1;
  let maxY = -1;

  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const at = y * size + x;
      if (rgba[at * 4 + 3] <= 127) continue;
      mask[at] = 255;
      covered++;
      if (x < minX) minX = x;
      if (x > maxX) maxX = x;
      if (y < minY) minY = y;
      if (y > maxY) maxY = y;
    }
  }

  const bbox: [number, number, number, number] =
    covered === 0 ? [0, 0, 0, 0] : [minX / size, minY / size, (maxX - minX + 1) / size, (maxY - minY + 1) / size];

  return {
    view,
    coverage: covered / total,
    bbox,
    // 离屏路径不回读深度：null = 未知，0 会被误读成「表面都在原点」。
    meanDepth: null,
    hash: averageHash(mask, size),
  };
}

/**
 * 离屏渲染多视角并拼成横条（与 `raster.renderViews` 同布局）。
 *
 * 返回 `status: "unavailable"` 时调用方必须回退 CPU 光栅，并在产物里标注兜底来源。
 */
export function renderOffscreenViews(soup: TriSoup, options: OffscreenOptions): OffscreenResult {
  const { size, views, gutter } = options;
  if (soup.triangleCount === 0) {
    return { status: "unavailable", reason: "render-failed", message: "三角汤为空，无可渲染内容" };
  }

  const samples = Math.max(0, Math.floor(options.samples ?? 4));
  const shadows = options.shadows !== false;
  const environmentIntensity = Math.max(0, options.environmentIntensity ?? 0.6);
  const acquire = options.acquire ?? defaultAcquire;

  let handle: OffscreenHandle | null = null;
  try {
    handle = acquire(size);
  } catch (error) {
    return {
      status: "unavailable",
      reason: "context-unavailable",
      message: `离屏上下文获取失败: ${error instanceof Error ? error.message : String(error)}`,
    };
  }
  if (!handle) {
    return {
      status: "unavailable",
      reason: "context-unavailable",
      message: "当前宿主没有可用的 WebGL2 离屏上下文（Node/CI 常态）",
    };
  }

  const renderer = handle.renderer;
  let geometry: THREE.BufferGeometry | null = null;
  let material: THREE.MeshStandardMaterial | null = null;
  let mesh: THREE.Mesh | null = null;
  let targets: THREE.WebGLRenderTarget[] = [];
  let environment: { texture: THREE.Texture; dispose: () => void } | null = null;
  let lights: { group: THREE.Group; dispose: () => void } | null = null;
  let scene: THREE.Scene | null = null;

  try {
    renderer.setPixelRatio?.(1);
    renderer.setSize?.(size, size, false);
    renderer.setClearColor?.(new THREE.Color(0, 0, 0), 0);
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    renderer.toneMapping = THREE.NoToneMapping;
    if (renderer.shadowMap) {
      renderer.shadowMap.enabled = shadows;
      renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    }

    geometry = buildGeometry(soup);
    material = new THREE.MeshStandardMaterial({
      vertexColors: true,
      metalness: 0.12,
      roughness: 0.86,
      side: THREE.FrontSide,
    });
    mesh = new THREE.Mesh(geometry, material);
    mesh.castShadow = shadows;
    mesh.receiveShadow = shadows;

    scene = new THREE.Scene();

    if (environmentIntensity > 0) {
      environment = buildEnvironment(renderer);
      if (environment) {
        scene.environment = environment.texture;
        scene.environmentIntensity = environmentIntensity;
      }
    }

    lights = buildLights(soup, shadows);
    scene.add(lights.group);
    scene.add(mesh);

    const width = views.length * size + Math.max(0, views.length - 1) * gutter;
    const strip = new Uint8Array(width * size * 4);

    const pixelRatio = 1;
    const renderSize = Math.max(1, Math.round(size * pixelRatio));
    const target = new THREE.WebGLRenderTarget(renderSize, renderSize, {
      samples: samples >= 2 ? samples : 0,
      // 目标声明为 sRGB，渲染时即完成编码；回读得到的就是可直接写 PNG 的字节。
      colorSpace: THREE.SRGBColorSpace,
      depthBuffer: true,
      stencilBuffer: false,
      type: THREE.UnsignedByteType,
    });
    targets.push(target);

    const summaries: OffscreenViewSummary[] = [];
    views.forEach((view, viewIndex) => {
      const frame = frameView(soup, view);
      const camera = buildCamera(soup, frame);
      renderer.setRenderTarget(target);
      renderer.render(scene as THREE.Scene, camera);
      renderer.setRenderTarget(null);

      const buffer = readViewBuffer(renderer, target, renderSize);
      const offsetX = viewIndex * (size + gutter);
      for (let y = 0; y < size; y++) {
        const source = y * renderSize * 4;
        strip.set(buffer.subarray(source, source + size * 4), (y * width + offsetX) * 4);
      }
      summaries.push(computeSummary(view, buffer, size));
    });

    return {
      status: "rendered",
      rgba: strip,
      width,
      height: size,
      size,
      gutter,
      views: summaries,
      rendererLabel: handle.label ?? "injected",
      samples: samples >= 2 ? samples : 0,
      shadows,
      environmentIntensity,
      environmentApplied: environment !== null,
    };
  } catch (error) {
    return {
      status: "unavailable",
      reason: "render-failed",
      message: `离屏渲染失败: ${error instanceof Error ? error.message : String(error)}`,
    };
  } finally {
    // 与 03-E 释放口径一致：先断引用再释放，任何一步抛错都不影响后续回收。
    for (const target of targets) {
      try {
        target.dispose();
      } catch {
        /* 释放失败不掩盖主流程结果 */
      }
    }
    targets = [];
    if (scene) {
      scene.environment = null;
      scene.clear();
    }
    lights?.dispose();
    environment?.dispose();
    geometry?.dispose();
    material?.dispose();
    mesh = null;
    try {
      renderer.dispose?.();
      renderer.forceContextLoss?.();
    } catch {
      /* 渲染器释放失败同样不掩盖结果 */
    }
    handle.dispose?.();
  }
}
