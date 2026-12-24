/**
 * 太阳平行光 + 阴影相机装配部件。
 *
 * 持有：平行光及其 target、阴影贴图档位、按场景包围盒收紧阴影视锥、Vogel 盘软阴影
 * chunk 注入。不解析 URL、不持有画质档位表；包围盒来源与贴图分辨率由宿主注入。
 *
 * 注意：软阴影核大小相关常量是**编译期烧进 chunk** 的（见下），窗口半径 / 覆盖范围
 * 会话内固定；运行期改半径等价于全场景材质重编译，本部件不提供这条入口。
 */
import * as THREE from 'three';
import { applyShaderChunkPatch } from './shaderChunkPatch.js';

/** 阴影贴图覆盖的世界空间尺寸（米），供软阴影 chunk 换算核大小。 */
export interface ShadowFitSize {
  readonly width: number;
  readonly height: number;
  readonly depth: number;
}

/** 太阳部件装配选项。 */
export interface SunShadowRigOptions {
  /** 太阳方向（单位向量，部件内克隆）。 */
  readonly dir: THREE.Vector3;
  /** 太阳颜色。 */
  readonly color: THREE.Color;
  /** 太阳直射强度（曝光预算口径）。 */
  readonly intensity: number;
  /** 阴影贴图是否启用（能力位 `shadows !== 'off'`）。 */
  readonly castShadow: boolean;
  /** 阴影窗口半径（米）；0 = 整图覆盖。 */
  readonly windowRadius: number;
}

/**
 * 按场景包围盒把太阳阴影相机收紧到最小范围。
 * 返回阴影贴图覆盖的米数，供软阴影 chunk 换算世界空间核大小。
 */
function fitSunShadow(
  sun: THREE.DirectionalLight,
  dir: THREE.Vector3,
  bMin: THREE.Vector3,
  bMax: THREE.Vector3,
  fMin: THREE.Vector3,
  fMax: THREE.Vector3,
): ShadowFitSize {
  const center = bMin.clone().add(bMax).multiplyScalar(0.5);
  sun.target.position.copy(center);
  sun.position.copy(center).addScaledVector(dir, 200);
  sun.updateMatrixWorld(true);
  sun.target.updateMatrixWorld(true);

  const view = new THREE.Matrix4().lookAt(sun.position, center, new THREE.Vector3(0, 1, 0));
  view.setPosition(sun.position);
  view.invert();

  const v = new THREE.Vector3();
  let xmin = Infinity, xmax = -Infinity, ymin = Infinity, ymax = -Infinity;
  let zmin = Infinity, zmax = -Infinity;
  const corners = (a: THREE.Vector3, b: THREE.Vector3, cb: (p: THREE.Vector3) => void): void => {
    for (let i = 0; i < 8; i++) {
      v.set(i & 1 ? b.x : a.x, i & 2 ? b.y : a.y, i & 4 ? b.z : a.z).applyMatrix4(view);
      cb(v);
    }
  };
  corners(bMin, bMax, (p) => {
    xmin = Math.min(xmin, p.x); xmax = Math.max(xmax, p.x);
    ymin = Math.min(ymin, p.y); ymax = Math.max(ymax, p.y);
    zmin = Math.min(zmin, -p.z); zmax = Math.max(zmax, -p.z);
  });
  corners(fMin, fMax, (p) => { zmin = Math.min(zmin, -p.z); });

  const cam = sun.shadow.camera;
  const pad = 1;
  cam.left = xmin - pad;
  cam.right = xmax + pad;
  cam.bottom = ymin - pad;
  cam.top = ymax + pad;
  cam.near = Math.max(1, zmin - 4);
  cam.far = zmax + 4;
  cam.updateProjectionMatrix();
  return { width: cam.right - cam.left, height: cam.top - cam.bottom, depth: cam.far - cam.near };
}

/** 软阴影 chunk 补丁登记项（全局唯一；见 shaderChunkPatch.ts）。 */
const SOFT_SHADOW_PATCH_ID = 'sun-shadow-soft-vogel';
const SOFT_SHADOW_CHUNK = 'shadowmap_pars_fragment';
const SOFT_SHADOW_MARKER = '// SALTLINE_SHADOW';
const SOFT_SHADOW_FN_ANCHOR = 'float getShadow(';
const SOFT_SHADOW_END_ANCHOR = 'vec2 cubeToUV';

/**
 * 软阴影块在 chunk 中的替换区间。
 *
 * 未注入：从原 `float getShadow(` 起到 `vec2 cubeToUV`（若运行时 chunk 带 `// cubeToUV()` 注释，
 * 到注释行为止）；已注入：从 marker 起到 `vec2 cubeToUV`——必须把 marker 起的整块（含 `SL_FRUSTUM`
 * 常量与辅助函数）都纳入替换区间，只从 `float getShadow(` 起换会留下旧常量并造成重复定义。
 */
function locateShadowBlock(src: string): { readonly start: number; readonly end: number } | null {
  const cube = src.indexOf(SOFT_SHADOW_END_ANCHOR);
  if (cube < 0) return null;
  const marker = src.indexOf(SOFT_SHADOW_MARKER);
  const start = marker >= 0 ? marker : src.indexOf(SOFT_SHADOW_FN_ANCHOR);
  if (start < 0 || cube <= start) return null;
  const comment = src.lastIndexOf('// cubeToUV()', cube);
  return { start, end: comment > start ? comment : cube };
}

/** 按当前阴影覆盖尺寸生成软阴影块 GLSL（常量内嵌，重拟合时整块刷新）。 */
function buildSoftShadowGlsl(size: ShadowFitSize): string {
  return /* glsl */ `// SALTLINE_SHADOW
const vec2 SL_FRUSTUM = vec2(${size.width.toFixed(3)}, ${size.height.toFixed(3)});
const float SL_DEPTH = ${size.depth.toFixed(3)};
float slIGN(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }
vec2 slVogel(int i, int n, float phi) {
  float r = sqrt((float(i) + 0.5) / float(n));
  float th = float(i) * 2.39996323 + phi;
  return r * vec2(cos(th), sin(th));
}
float getShadow(sampler2D shadowMap, vec2 shadowMapSize, float shadowIntensity, float shadowBias, float shadowRadius, vec4 shadowCoord) {
  shadowCoord.xyz /= shadowCoord.w;
  vec3 sc = shadowCoord.xyz;
  vec3 dx = dFdx(sc), dy = dFdy(sc);
  bool inFrustum = sc.x >= 0.0 && sc.x <= 1.0 && sc.y >= 0.0 && sc.y <= 1.0;
  if (!(inFrustum && sc.z <= 1.0)) return 1.0;
  float det = dx.x * dy.y - dx.y * dy.x;
  vec2 dz = vec2(0.0);
  if (abs(det) > 1e-12) dz = vec2(dy.y * dx.z - dx.y * dy.z, dx.x * dy.z - dx.y * dx.z) / det;
  vec2 texel = 1.0 / shadowMapSize;
  float maxSlope = 0.0030 / max(texel.x, texel.y);
  dz = clamp(dz, vec2(-maxSlope), vec2(maxSlope));
  float zr = sc.z + shadowBias - (abs(dz.x) * texel.x + abs(dz.y) * texel.y) * 0.35;
  float phi = slIGN(gl_FragCoord.xy) * 6.2831853;
  vec2 searchR = (0.55 * shadowRadius) / SL_FRUSTUM;
  float blk = 0.0, nb = 0.0;
  for (int i = 0; i < 8; i++) {
    vec2 o = slVogel(i, 8, phi) * searchR;
    float d = unpackRGBAToDepth(texture2D(shadowMap, sc.xy + o));
    float z = zr + dot(o, dz);
    if (d < z) { blk += d; nb += 1.0; }
  }
  if (nb < 0.5) return 1.0;
  float avg = blk / nb;
  float distM = max(zr - avg, 0.0) * SL_DEPTH;
  float penM = clamp(distM * 0.022 * shadowRadius, 0.012 * shadowRadius, 0.60 * shadowRadius);
  vec2 filtR = max(vec2(penM) / SL_FRUSTUM, texel * 1.25);
  float lit = 0.0;
  for (int i = 0; i < 16; i++) {
    vec2 o = slVogel(i, 16, phi + 1.7) * filtR;
    float d = unpackRGBAToDepth(texture2D(shadowMap, sc.xy + o));
    lit += step(zr + dot(o, dz), d);
  }
  lit /= 16.0;
  vec2 e = min(sc.xy, 1.0 - sc.xy);
  lit = mix(1.0, lit, smoothstep(0.0, 0.02, min(e.x, e.y)));
  return mix(1.0, lit, shadowIntensity);
}
`;
}

/**
 * 覆写 three 的 shadowmap_pars_fragment，用 Vogel 盘做可变半影软阴影
 * （blocker 搜索 + receiver-plane depth bias）。
 *
 * chunk 是全局单例；注入统一走 `applyShaderChunkPatch` 托管入口：已注入时整块替换（刷新尺寸常量），
 * 不会二次插入 `SL_FRUSTUM` / `slVogel` 导致全场景片元着色器重复定义编译失败。
 */
function installSoftShadows(size: ShadowFitSize): boolean {
  const receipt = applyShaderChunkPatch({
    id: SOFT_SHADOW_PATCH_ID,
    chunk: SOFT_SHADOW_CHUNK,
    marker: SOFT_SHADOW_MARKER,
    locate: locateShadowBlock,
    build: () => buildSoftShadowGlsl(size),
  });
  return receipt.skipped === undefined;
}

/** 太阳平行光 + 阴影相机部件。 */
export class SunShadowRig {
  readonly sun: THREE.DirectionalLight;
  readonly dir: THREE.Vector3;
  readonly windowRadius: number;
  private readonly scene: THREE.Scene;
  private fitted: ShadowFitSize;

  constructor(scene: THREE.Scene, options: SunShadowRigOptions) {
    this.scene = scene;
    this.dir = options.dir.clone();
    this.windowRadius = options.windowRadius;
    this.sun = new THREE.DirectionalLight(options.color, options.intensity);
    this.sun.castShadow = options.castShadow;
    this.sun.shadow.bias = -0.00012;
    this.sun.shadow.normalBias = 0.02;
    this.sun.shadow.radius = 1;
    scene.add(this.sun);
    scene.add(this.sun.target);
    // 占位尺寸；首次 fitBounds 后替换为实际覆盖范围。
    this.fitted = { width: 1, height: 1, depth: 1 };
  }

  /** 最近一次包围盒拟合得到的阴影覆盖尺寸。 */
  get fitSize(): ShadowFitSize {
    return this.fitted;
  }

  /** 太阳灯当前是否参与光照（方案切到工作室时整体隐藏；不改 castShadow / 灯数量之外的编译期结构）。 */
  get enabled(): boolean {
    return this.sun.visible;
  }

  /** 整灯显隐（光照方案切换用）。 */
  setEnabled(enabled: boolean): void {
    this.sun.visible = enabled;
  }

  /** 运行期调太阳方向（单位向量）；阴影相机在宿主下次 refit 时按新方向重拟合。 */
  setDirection(dir: THREE.Vector3): void {
    if (!(dir.lengthSq() > 1e-12)) return;
    this.dir.copy(dir).normalize();
  }

  /** 运行期调太阳强度（O(1)，不触发重编译）。 */
  setIntensity(intensity: number): void {
    if (!Number.isFinite(intensity)) return;
    this.sun.intensity = Math.max(0, intensity);
  }

  /** 运行期调太阳颜色（十六进制或 Color，O(1)）。 */
  setColor(color: number | THREE.Color): void {
    if (typeof color === 'number') this.sun.color.set(color);
    else this.sun.color.copy(color);
  }

  /** 按场景 / 远景包围盒收紧阴影相机，并安装软阴影 chunk。返回覆盖尺寸。 */
  fitBounds(
    bMin: THREE.Vector3,
    bMax: THREE.Vector3,
    fMin: THREE.Vector3,
    fMax: THREE.Vector3,
  ): ShadowFitSize {
    this.fitted = fitSunShadow(this.sun, this.dir, bMin, bMax, fMin, fMax);
    const size = this.windowRadius > 0
      ? { width: this.windowRadius * 2, height: this.windowRadius * 2, depth: this.windowRadius * 4 }
      : this.fitted;
    installSoftShadows(size);
    return this.fitted;
  }

  /**
   * 更换阴影贴图分辨率；旧贴图先释放。
   * `autoUpdate=false` 下换了 mapSize 必须显式置脏，否则阴影一直空着。
   */
  setMapSize(size: number): void {
    this.sun.shadow.mapSize.set(size, size);
    if (this.sun.shadow.map) {
      this.sun.shadow.map.dispose();
      this.sun.shadow.map = null;
    }
  }

  /** 摘除太阳灯 / 目标体并释放阴影贴图；与 StudioLightRig 同一释放口径。 */
  dispose(): void {
    this.scene.remove(this.sun);
    this.scene.remove(this.sun.target);
    if (this.sun.shadow.map) {
      this.sun.shadow.map.dispose();
      this.sun.shadow.map = null;
    }
  }
}
