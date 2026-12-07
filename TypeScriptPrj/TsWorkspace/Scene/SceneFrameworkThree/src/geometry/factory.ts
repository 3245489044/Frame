/**
 * Three 几何适配层。
 *
 * 上游 scene-framework 只给引擎无关的 GeometryBuilder 契约与 BuiltGeometry 描述；
 * 本模块负责把描述落成 THREE.BufferGeometry。内置原语在此统一实现，
 * 离线烘焙与运行时装配共用同一份几何来源，避免再各写一套盒/柱。
 */

import * as THREE from "three";
import {
  type BuilderParams,
  GeometryRegistry,
} from "scene-framework";

/** 直接产出 Three 几何的内联工厂（适配器层快捷方式，可不经引擎无关 registry）。 */
export type GeometryFactoryFn = (params: BuilderParams) => THREE.BufferGeometry;

function num(params: BuilderParams, key: string, fallback: number): number {
  const value = params[key];
  return typeof value === "number" && Number.isFinite(value) ? value : fallback;
}

function vec3(params: BuilderParams, key: string, fallback: readonly [number, number, number]): [number, number, number] {
  const value = params[key];
  if (Array.isArray(value) && value.length === 3 && value.every((n) => typeof n === "number")) {
    return [value[0], value[1], value[2]] as [number, number, number];
  }
  return [...fallback] as [number, number, number];
}

/** 圆角盒：参数 size [w,h,d]、bevel 圆角半径。 */
function roundedBoxGeometry(params: BuilderParams): THREE.BufferGeometry {
  const [w, h, d] = vec3(params, "size", [1, 1, 1]);
  const radius = Math.min(num(params, "bevel", 0.02), w / 2 - 1e-4, h / 2 - 1e-4, d / 2 - 1e-4);
  const geometry = new THREE.BoxGeometry(w, h, d, 3, 3, 3);
  if (radius <= 1e-5) return geometry;

  const position = geometry.attributes.position as THREE.BufferAttribute;
  const normal = geometry.attributes.normal as THREE.BufferAttribute;
  const hx = w / 2;
  const hy = h / 2;
  const hz = d / 2;
  const shrink = (value: number, half: number): number => {
    const magnitude = Math.abs(value);
    const sign = Math.sign(value);
    return magnitude > half - 1e-5 ? sign * half : sign * (half - radius);
  };
  const offset = new THREE.Vector3();
  for (let i = 0; i < position.count; i++) {
    const x = shrink(position.getX(i), hx);
    const y = shrink(position.getY(i), hy);
    const z = shrink(position.getZ(i), hz);
    const innerX = Math.max(-(hx - radius), Math.min(hx - radius, x));
    const innerY = Math.max(-(hy - radius), Math.min(hy - radius, y));
    const innerZ = Math.max(-(hz - radius), Math.min(hz - radius, z));
    offset.set(x - innerX, y - innerY, z - innerZ);
    if (offset.lengthSq() > 1e-10) {
      offset.normalize();
      const faces =
        (Math.abs(x) > hx - 1e-5 ? 1 : 0) +
        (Math.abs(y) > hy - 1e-5 ? 1 : 0) +
        (Math.abs(z) > hz - 1e-5 ? 1 : 0);
      if (faces >= 2) {
        position.setXYZ(i, innerX + offset.x * radius, innerY + offset.y * radius, innerZ + offset.z * radius);
        normal.setXYZ(i, offset.x, offset.y, offset.z);
      }
    }
  }
  position.needsUpdate = true;
  normal.needsUpdate = true;
  geometry.computeBoundingSphere();
  return geometry;
}

/** 圆柱：radius / height / segments / axis(x|y|z) / openEnded。 */
function cylinderGeometry(params: BuilderParams): THREE.BufferGeometry {
  const radius = num(params, "radius", 0.25);
  const radiusTop = num(params, "radiusTop", radius);
  const radiusBottom = num(params, "radiusBottom", radius);
  const height = num(params, "height", 1);
  const segments = Math.max(3, Math.round(num(params, "segments", 16)));
  const openEnded = params.openEnded === true;
  const geometry = new THREE.CylinderGeometry(radiusTop, radiusBottom, height, segments, 1, openEnded);
  const axis = typeof params.axis === "string" ? params.axis : "y";
  if (axis === "x") geometry.rotateZ(-Math.PI / 2);
  else if (axis === "z") geometry.rotateX(Math.PI / 2);
  geometry.computeBoundingSphere();
  return geometry;
}

/** 球/椭球：size 为直径三元组，segments / rings。 */
function sphereGeometry(params: BuilderParams): THREE.BufferGeometry {
  const size = vec3(params, "size", [1, 1, 1]);
  const radius = Math.min(size[0], size[1], size[2]) / 2;
  const segments = Math.max(3, Math.round(num(params, "segments", 24)));
  const rings = Math.max(2, Math.round(num(params, "rings", 16)));
  const geometry = new THREE.SphereGeometry(radius, segments, rings);
  geometry.scale(size[0] / (2 * radius), size[1] / (2 * radius), size[2] / (2 * radius));
  return geometry;
}

/** 圆环：radius 中心半径、tube 管半径、radial / tubular 分段。 */
function torusGeometry(params: BuilderParams): THREE.BufferGeometry {
  const radius = num(params, "radius", 0.3);
  const tube = num(params, "tube", 0.05);
  const radial = Math.max(3, Math.round(num(params, "radialSegments", 6)));
  const tubular = Math.max(3, Math.round(num(params, "tubularSegments", 16)));
  return new THREE.TorusGeometry(radius, tube, radial, tubular);
}

/** 圆锥/棱锥：radius 底半径、height 高、segments 圆周分段。 */
function coneGeometry(params: BuilderParams): THREE.BufferGeometry {
  const radius = num(params, "radius", 0.25);
  const height = num(params, "height", 0.6);
  const segments = Math.max(3, Math.round(num(params, "segments", 16)));
  const geometry = new THREE.ConeGeometry(radius, height, segments);
  geometry.computeBoundingSphere();
  return geometry;
}

/** 扁平环/垫圈：inner/outer 半径、segments、厚度（沿 Y）。 */
function ringGeometry(params: BuilderParams): THREE.BufferGeometry {
  const inner = num(params, "innerRadius", 0.1);
  const outer = num(params, "outerRadius", 0.3);
  const segments = Math.max(3, Math.round(num(params, "segments", 32)));
  const geometry = new THREE.RingGeometry(inner, outer, segments);
  const thickness = num(params, "thickness", 0);
  if (thickness > 1e-5) {
    geometry.rotateX(-Math.PI / 2);
    geometry.translate(0, thickness / 2, 0);
  }
  geometry.computeBoundingSphere();
  return geometry;
}

/** 沿样条曲线扫掠的圆管：points 控制点、radius、radialSegments、closed。 */
function tubeGeometry(params: BuilderParams): THREE.BufferGeometry {
  const points = vec3List(params, "points", []);
  const radius = num(params, "radius", 0.03);
  const radialSegments = Math.max(3, Math.round(num(params, "radialSegments", 8)));
  const closed = params.closed === true;
  const vectors = points.map((p) => new THREE.Vector3(p[0], p[1], p[2]));
  const curve = new THREE.CatmullRomCurve3(vectors, closed, "catmullrom", num(params, "tension", 0));
  const length = curve.getLength();
  const tubularSegments = Math.max(2, Math.ceil(length / Math.max(0.08, radius * 3)));
  const geometry = new THREE.TubeGeometry(curve, Math.min(tubularSegments, 400), radius, radialSegments, closed);
  const uv = geometry.attributes.uv as THREE.BufferAttribute | undefined;
  if (uv) {
    for (let i = 0; i < uv.count; i++) {
      uv.setXY(i, uv.getX(i) * length, uv.getY(i) * Math.PI * 2 * radius);
    }
    uv.needsUpdate = true;
  }
  geometry.computeBoundingSphere();
  return geometry;
}

/** 挤出轮廓工厂：由 SceneBake 装配入口注入实现（避免 three-kit 反向依赖 bake 包）。 */
export type ExtrudeFactory = (params: BuilderParams) => THREE.BufferGeometry;

function vec3List(params: BuilderParams, key: string, fallback: [number, number, number][]): [number, number, number][] {
  const value = params[key];
  if (!Array.isArray(value)) return [...fallback];
  return value
    .filter((p): p is [number, number, number] => Array.isArray(p) && p.length === 3 && p.every((n) => typeof n === "number"))
    .map((p) => [p[0], p[1], p[2]] as [number, number, number]);
}

/** 内联原语表：kind → Three 工厂。 */
export const INLINE_GEOMETRY_FACTORIES: Readonly<Record<string, GeometryFactoryFn>> = {
  box: roundedBoxGeometry,
  crate: roundedBoxGeometry,
  wall: roundedBoxGeometry,
  floor: roundedBoxGeometry,
  cylinder: cylinderGeometry,
  pillar: cylinderGeometry,
  pipe: cylinderGeometry,
  sphere: sphereGeometry,
  ellipsoid: sphereGeometry,
  torus: torusGeometry,
  cone: coneGeometry,
  ring: ringGeometry,
  tube: tubeGeometry,
};

/**
 * 几何工厂：优先查引擎无关 GeometryRegistry（BuiltGeometry 描述），
 * 未命中再回落内联 Three 工厂。返回 undefined 表示两种来源都没有该 kind。
 *
 * 扩展 kind（`extrude` / `lathe` / `sweep`）只留注入位：实现由 SceneBake 装配入口
 * 通过 `registerExtrude / registerLathe / registerSweep` 登记，框架不内置专用造型。
 */
export class GeometryFactory {
  private readonly registry?: GeometryRegistry;
  private readonly inline: Map<string, GeometryFactoryFn>;

  constructor(options: { registry?: GeometryRegistry; inline?: Record<string, GeometryFactoryFn> } = {}) {
    this.registry = options.registry;
    this.inline = new Map(Object.entries({ ...INLINE_GEOMETRY_FACTORIES, ...(options.inline ?? {}) }));
  }

  has(kind: string): boolean {
    return this.registry?.has(kind) === true || this.inline.has(kind);
  }

  /** 注册一个内联 Three 工厂（产品扩展原语用）。 */
  registerInline(kind: string, factory: GeometryFactoryFn): void {
    this.inline.set(kind, factory);
  }

  /** 注入挤出轮廓工厂（由 SceneBake 装配入口调用，避免 three-kit 反向依赖 bake 包）。 */
  registerExtrude(factory: ExtrudeFactory): void {
    this.inline.set("extrude", factory);
  }

  /**
   * 注入旋转剖面（lathe）工厂。
   *
   * 为什么不在本包内联实现：lathe 携带烘焙专用参数（refine / ripple / plates / thickness），
   * 实现与表面后处理都在 SceneBake；框架只登记接线（05-C），保持 framework 不反向依赖内容实现。
   */
  registerLathe(factory: GeometryFactoryFn): void {
    this.inline.set("lathe", factory);
  }

  /** 注入脊线扫掠（sweep）工厂；同 lathe，由装配入口注入实现。 */
  registerSweep(factory: GeometryFactoryFn): void {
    this.inline.set("sweep", factory);
  }

  build(kind: string, params: BuilderParams): THREE.BufferGeometry | undefined {
    this.registry?.resolve(kind, params);
    const factory = this.inline.get(kind);
    if (factory) return factory(params);
    return undefined;
  }
}

/** 供测试/调试：从 BuiltGeometry 估算三角数。 */
export function estimateTriangles(geometry: THREE.BufferGeometry): number {
  const index = geometry.getIndex();
  const count = index ? index.count : geometry.attributes.position?.count ?? 0;
  return Math.floor(count / 3);
}
