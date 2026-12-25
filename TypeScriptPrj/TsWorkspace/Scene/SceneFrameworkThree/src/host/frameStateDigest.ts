/**
 * 场景状态摘要（SceneFrameDigest · B1 兜底脏判定）。
 *
 * 引擎无关的 `FrameDemand` 只认显式 `invalidate` 与动画态；任何漏通知的脏源（材质参数原位改写、
 * 贴图置换、灯光调参、显隐切换、叠加层换材质、环境/雾变化……）都会让画面停在旧帧。
 * 本模块对「相机 × 渲染器 × 场景树」做一遍只读遍历，折叠成一个 32 位摘要：
 * - 摘要相同 ⇒ 本帧提交渲染与上一帧的输入完全一致（逐像素等价），可安全跳过；
 * - 摘要不同 ⇒ 至少有一项可见状态变了，必须提交渲染。
 *
 * 只读约束：不创建 THREE 对象、不改任何状态（仅 `updateMatrixWorld` 同步由相机/场景自身计算的
 * 矩阵，与 `WebGLRenderer.render` 开头做的事同口径）。时间驱动 uniform（天空 uTime / 水体时钟 /
 * 后处理 grain）不在摘要内——这类宿主必须由调用方声明为动画态。
 */

import * as THREE from "three";

const FNV_OFFSET = 2166136261;
const FNV_PRIME = 16777619;

const f32 = new Float32Array(1);
const u32 = new Uint32Array(f32.buffer);

function mixInt(h: number, v: number): number {
  return Math.imul(h ^ (v | 0), FNV_PRIME) >>> 0;
}

function mixFloat(h: number, v: number): number {
  // -0 与 +0 视为同值（逐像素无差异），NaN 统一折叠，避免抖动。
  const value = v === 0 ? 0 : Number.isFinite(v) ? v : NaN;
  f32[0] = value;
  return Math.imul(h ^ u32[0]!, FNV_PRIME) >>> 0;
}

function mixString(h: number, text: string): number {
  let out = h;
  for (let i = 0; i < text.length; i++) out = Math.imul(out ^ text.charCodeAt(i), FNV_PRIME) >>> 0;
  return mixInt(out, text.length);
}

function mixMatrix(h: number, m: THREE.Matrix4 | null | undefined): number {
  if (!m) return mixInt(h, 0);
  const e = m.elements;
  let out = h;
  for (let i = 0; i < 16; i++) out = mixFloat(out, e[i]!);
  return out;
}

function mixTexture(h: number, tex: THREE.Texture | null | undefined): number {
  if (!tex) return mixInt(h, 0);
  let out = mixInt(h, tex.id);
  out = mixInt(out, tex.version);
  out = mixInt(out, tex.colorSpace.length);
  return mixString(out, tex.colorSpace);
}

function mixMaterial(h: number, material: THREE.Material | null | undefined): number {
  if (!material) return mixInt(h, 0);
  let out = mixInt(h, (material as THREE.Material & { id?: number }).id ?? 0);
  out = mixInt(out, material.version);
  out = mixInt(out, material.visible === false ? 0 : 1);
  out = mixInt(out, material.side);
  out = mixInt(out, material.transparent ? 1 : 0);
  out = mixFloat(out, material.opacity);
  out = mixInt(out, material.depthWrite ? 1 : 0);
  out = mixInt(out, material.depthTest ? 1 : 0);
  out = mixInt(out, material.colorWrite ? 1 : 0);
  out = mixInt(out, material.toneMapped ? 1 : 0);
  const std = material as THREE.MeshStandardMaterial;
  if (std.color) {
    out = mixFloat(out, std.color.r);
    out = mixFloat(out, std.color.g);
    out = mixFloat(out, std.color.b);
  }
  if (std.emissive) {
    out = mixFloat(out, std.emissive.r);
    out = mixFloat(out, std.emissive.g);
    out = mixFloat(out, std.emissive.b);
  }
  if (typeof std.emissiveIntensity === "number") out = mixFloat(out, std.emissiveIntensity);
  if (typeof std.roughness === "number") out = mixFloat(out, std.roughness);
  if (typeof std.metalness === "number") out = mixFloat(out, std.metalness);
  if (typeof std.envMapIntensity === "number") out = mixFloat(out, std.envMapIntensity);
  if (typeof std.alphaTest === "number") out = mixFloat(out, std.alphaTest);
  if (typeof std.normalScale === "object" && std.normalScale) {
    out = mixFloat(out, std.normalScale.x);
    out = mixFloat(out, std.normalScale.y);
  }
  if (typeof std.wireframe === "boolean") out = mixInt(out, std.wireframe ? 1 : 0);
  if (typeof std.vertexColors === "boolean") out = mixInt(out, std.vertexColors ? 1 : 0);
  if (typeof std.flatShading === "boolean") out = mixInt(out, std.flatShading ? 1 : 0);
  out = mixTexture(out, std.map);
  out = mixTexture(out, std.alphaMap);
  out = mixTexture(out, std.normalMap);
  out = mixTexture(out, std.bumpMap);
  out = mixTexture(out, std.roughnessMap);
  out = mixTexture(out, std.metalnessMap);
  out = mixTexture(out, std.aoMap);
  out = mixTexture(out, std.displacementMap);
  out = mixTexture(out, std.emissiveMap);
  out = mixTexture(out, std.lightMap);
  if (typeof std.aoMapIntensity === "number") out = mixFloat(out, std.aoMapIntensity);
  if (typeof std.bumpScale === "number") out = mixFloat(out, std.bumpScale);
  // 自定义 uniform（runtime-plan / grain / 裁剪面等）：逐项折叠标量与颜色/向量。
  const uniforms = (material as THREE.ShaderMaterial).uniforms as
    | Record<string, { value: unknown }>
    | undefined;
  if (uniforms) {
    for (const key of Object.keys(uniforms).sort()) {
      const value = uniforms[key]?.value;
      out = mixString(out, key);
      if (typeof value === "number") out = mixFloat(out, value);
      else if (typeof value === "boolean") out = mixInt(out, value ? 1 : 0);
      else if (value && typeof value === "object") {
        const v = value as { r?: number; g?: number; b?: number; x?: number; y?: number; z?: number; w?: number };
        if (typeof v.x === "number") out = mixFloat(out, v.x);
        if (typeof v.y === "number") out = mixFloat(out, v.y);
        if (typeof v.z === "number") out = mixFloat(out, v.z);
        if (typeof v.w === "number") out = mixFloat(out, v.w);
        if (typeof v.r === "number") out = mixFloat(out, v.r);
        if (typeof v.g === "number") out = mixFloat(out, v.g);
        if (typeof v.b === "number") out = mixFloat(out, v.b);
      }
    }
  }
  return out;
}

type AttrLike = { readonly version?: number; readonly count?: number; readonly array?: ArrayLike<number> } | null | undefined;

function attrCount(attr: AttrLike): number {
  return typeof attr?.count === "number" ? attr.count : 0;
}

function attrVersion(attr: AttrLike): number {
  return typeof attr?.version === "number" ? attr.version : 0;
}

function mixGeometry(h: number, geometry: THREE.BufferGeometry | null | undefined): number {
  if (!geometry) return mixInt(h, 0);
  let out = mixInt(h, geometry.id);
  const position = geometry.attributes.position as AttrLike;
  out = mixInt(out, attrCount(position));
  out = mixInt(out, attrVersion(position));
  out = mixInt(out, position?.array?.length ?? 0);
  out = mixInt(out, attrCount(geometry.index as AttrLike));
  out = mixInt(out, attrVersion(geometry.index as AttrLike));
  const dr = geometry.drawRange;
  if (dr) {
    out = mixInt(out, Number.isFinite(dr.start) ? dr.start : -1);
    out = mixInt(out, Number.isFinite(dr.count) ? dr.count : -1);
  }
  out = mixInt(out, geometry.groups?.length ?? 0);
  for (const attrName of ["normal", "uv", "uv1", "uv2", "color", "tangent", "skinIndex", "skinWeight"]) {
    const attr = geometry.attributes[attrName] as AttrLike;
    if (attr) {
      out = mixString(out, attrName);
      out = mixInt(out, attrVersion(attr));
      out = mixInt(out, attrCount(attr));
    }
  }
  return out;
}

function mixLight(h: number, light: THREE.Light): number {
  let out = mixInt(h, light.color ? light.color.getHex() : 0);
  out = mixFloat(out, light.intensity);
  const hemi = light as THREE.HemisphereLight;
  if (hemi.isHemisphereLight) out = mixInt(out, hemi.groundColor.getHex());
  const point = light as THREE.PointLight;
  if (typeof point.distance === "number") out = mixFloat(out, point.distance);
  if (typeof point.decay === "number") out = mixFloat(out, point.decay);
  const spot = light as THREE.SpotLight;
  if (spot.isSpotLight) {
    out = mixFloat(out, spot.angle);
    out = mixFloat(out, spot.penumbra);
  }
  const directional = light as THREE.DirectionalLight;
  if (directional.isDirectionalLight && directional.target) {
    out = mixMatrix(out, directional.target.matrixWorld);
  }
  out = mixInt(out, light.castShadow ? 1 : 0);
  const shadow = light.shadow;
  if (shadow) {
    out = mixInt(out, shadow.mapSize ? shadow.mapSize.x : 0);
    out = mixInt(out, shadow.mapSize ? shadow.mapSize.y : 0);
    out = mixFloat(out, shadow.bias);
    out = mixFloat(out, shadow.normalBias);
    out = mixFloat(out, shadow.radius);
    const cam = shadow.camera as THREE.OrthographicCamera;
    if (cam) {
      out = mixFloat(out, cam.near);
      out = mixFloat(out, cam.far);
      out = mixFloat(out, cam.left);
      out = mixFloat(out, cam.right);
      out = mixFloat(out, cam.top);
      out = mixFloat(out, cam.bottom);
      out = mixMatrix(out, cam.matrixWorld);
    }
  }
  return out;
}

function mixObject(h: number, object: THREE.Object3D): number {
  let out = mixInt(h, object.id);
  out = mixInt(out, object.visible ? 1 : 0);
  out = mixInt(out, object.layers ? (object.layers.mask | 0) : 0);
  out = mixInt(out, object.renderOrder);
  out = mixInt(out, object.frustumCulled === false ? 0 : 1);
  out = mixInt(out, object.matrixAutoUpdate ? 1 : 0);
  out = mixMatrix(out, object.matrixWorld);
  if ((object as THREE.Light).isLight) return mixLight(out, object as THREE.Light);
  const mesh = object as THREE.Mesh;
  if (mesh.isMesh || (object as THREE.Line).isLine || (object as THREE.Points).isPoints || (object as THREE.Sprite).isSprite) {
    out = mixInt(out, mesh.castShadow ? 1 : 0);
    out = mixInt(out, mesh.receiveShadow ? 1 : 0);
    out = mixGeometry(out, mesh.geometry);
    const material = mesh.material;
    if (Array.isArray(material)) {
      out = mixInt(out, material.length);
      for (let i = 0; i < material.length; i++) out = mixMaterial(out, material[i]);
    } else {
      out = mixInt(out, 1);
      out = mixMaterial(out, material);
    }
    const inst = object as THREE.InstancedMesh;
    if (inst.isInstancedMesh) {
      out = mixInt(out, inst.count);
      out = mixInt(out, inst.instanceMatrix?.version ?? 0);
      out = mixInt(out, inst.instanceMatrix?.count ?? 0);
      if (inst.instanceColor) {
        out = mixInt(out, inst.instanceColor.version);
        out = mixInt(out, inst.instanceColor.count);
      }
    }
  }
  const children = object.children;
  out = mixInt(out, children.length);
  for (let i = 0; i < children.length; i++) out = mixObject(out, children[i]!);
  return out;
}

// 摘要遍历每帧调用一次：临时量复用，避免每帧在堆上分配 Vector2 / Color。
const scratchSize = new THREE.Vector2();
const scratchColor = new THREE.Color();

function mixRenderer(h: number, renderer: THREE.WebGLRenderer): number {
  let out = h;
  const size = renderer.getDrawingBufferSize(scratchSize);
  out = mixInt(out, size.x);
  out = mixInt(out, size.y);
  out = mixFloat(out, renderer.getPixelRatio());
  out = mixInt(out, renderer.toneMapping);
  out = mixFloat(out, renderer.toneMappingExposure);
  out = mixString(out, renderer.outputColorSpace ?? "");
  out = mixInt(out, renderer.shadowMap.enabled ? 1 : 0);
  out = mixInt(out, renderer.shadowMap.autoUpdate ? 1 : 0);
  out = mixInt(out, renderer.shadowMap.type);
  const clear = renderer.getClearColor(scratchColor);
  out = mixFloat(out, clear.r);
  out = mixFloat(out, clear.g);
  out = mixFloat(out, clear.b);
  out = mixFloat(out, renderer.getClearAlpha());
  return out;
}

function mixScene(h: number, scene: THREE.Scene): number {
  let out = h;
  const fog = scene.fog as THREE.Fog | null;
  if (!fog) out = mixInt(out, 0);
  else {
    out = mixInt(out, (fog as unknown as THREE.FogExp2).isFogExp2 ? 2 : 1);
    out = mixInt(out, fog.color.getHex());
    out = mixFloat(out, fog.near);
    out = mixFloat(out, fog.far);
    const density = (fog as { density?: number }).density;
    if (typeof density === "number") out = mixFloat(out, density);
  }
  const background = scene.background;
  if (!background) out = mixInt(out, 0);
  else if ((background as THREE.Color).isColor) {
    out = mixInt(out, 1);
    out = mixInt(out, (background as THREE.Color).getHex());
  } else out = mixTexture(mixInt(out, 2), background as THREE.Texture);
  const env = scene.environment as THREE.Texture | null;
  if (!env) out = mixInt(out, 0);
  else out = mixTexture(mixInt(out, 1), env);
  out = mixFloat(out, scene.environmentIntensity ?? 1);
  // 跳过 scene 自身的矩阵（永远是单位阵），直接折叠其子树。
  out = mixInt(out, scene.children.length);
  for (let i = 0; i < scene.children.length; i++) out = mixObject(out, scene.children[i]!);
  return out;
}

function mixCamera(h: number, camera: THREE.Camera | null | undefined): number {
  if (!camera) return mixInt(h, 0);
  let out = mixInt(h, camera.id);
  out = mixMatrix(out, camera.matrixWorld);
  out = mixMatrix(out, camera.projectionMatrix);
  out = mixMatrix(out, camera.projectionMatrixInverse);
  out = mixInt(out, camera.layers ? (camera.layers.mask | 0) : 0);
  const perspective = camera as THREE.PerspectiveCamera;
  if (typeof perspective.fov === "number") {
    out = mixFloat(out, perspective.fov);
    out = mixFloat(out, perspective.aspect);
    out = mixFloat(out, perspective.near);
    out = mixFloat(out, perspective.far);
    out = mixFloat(out, perspective.zoom);
  }
  return out;
}

export interface SceneFrameDigestInput {
  readonly scene: THREE.Scene;
  readonly camera: THREE.Camera;
  readonly renderer: THREE.WebGLRenderer;
  /** 额外参与摘要的宿主侧标量（后处理参数 / 曝光 / 自定义开关）；每次调用现读。 */
  readonly extras?: () => readonly number[];
}

/**
 * 计算场景当前帧状态摘要（32 位无符号整数）。每次调用同步相机与场景的世界矩阵
 * （`WebGLRenderer.render` 开头同口径），随后只读折叠所有影响像素的状态。
 */
export function sceneFrameDigest(input: SceneFrameDigestInput): number {
  input.camera.updateMatrixWorld();
  input.scene.updateMatrixWorld();
  let h = FNV_OFFSET;
  h = mixRenderer(h, input.renderer);
  h = mixCamera(h, input.camera);
  h = mixScene(h, input.scene);
  if (input.extras) {
    const extras = input.extras();
    h = mixInt(h, extras.length);
    for (let i = 0; i < extras.length; i++) h = mixFloat(h, extras[i]!);
  }
  return h >>> 0;
}