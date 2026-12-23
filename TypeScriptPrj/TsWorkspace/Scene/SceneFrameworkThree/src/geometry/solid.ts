/**
 * 放样实体内核（Solid Kernel）—— 与参考 Saltline 枪械/道具同一套造形语言。
 *
 * 参考只用六个算子就覆盖了整座港区（集装箱、岸桥、仓库、机械狗、枪）：
 *   profile（圆角轮廓）→ extrude（带倒角与孔）→ loft（多截面）→ revolve（车削）
 *   → 顶点表面（颜色 + 磨损/区域）→ 体素接触 AO → 按材质合并。
 * 本文件把这套算子落到 Three 适配层，产品侧（枪、道具、关卡件）共用同一份实现。
 *
 * 约定：
 * - 轮廓在 XY 平面，挤出沿 +Z；`extrudeSide()` 把"侧视图"竖起来做成宽度方向的板。
 * - 所有算子生成时即定位到最终局部坐标（参考也是"生成即定位"），合并前不再变换。
 * - 颜色按 three 的颜色管理转线性空间；材质统一 `vertexColors: true`。
 */

import * as THREE from "three";
import { deriveAppearance, encodeSVariant } from "scene-framework";

export type P2 = readonly [number, number];
export type V3 = readonly [number, number, number];

/** 表面涂装：颜色 + 磨损/裸金属/区域，写进顶点色与 `aSurf`。 */
export interface SurfacePaint {
  /** 十六进制（按 sRGB 解释）或线性三元组。 */
  readonly color: number | readonly [number, number, number];
  /** 边缘磨损倍率（0 关闭）。 */
  readonly wear?: number;
  /** 裸金属露出，写 aSurf.z。 */
  readonly bare?: number;
  /** 区域标记，写 aSurf.w。 */
  readonly zone?: number;
  /** 基础 AO（0..1，1 表示不压暗）。 */
  readonly ao?: number;
}

export interface SolidOptions {
  /** 顶点表面；不给就只出几何（库里大量件不带顶点色）。 */
  readonly paint?: SurfacePaint;
  /** 折痕角（度）。 */
  readonly crease?: number;
}

const MIN_DEPTH = 1e-4;

// ─── 轮廓 ───────────────────────────────────────────────────────

/** 去掉连续重合点：重复点会让挤出侧壁退化成零面积三角形。 */
export function dedupeProfile(points: readonly P2[], epsilon = 1e-7): P2[] {
  const out: P2[] = [];
  for (const [x, y] of points) {
    const last = out[out.length - 1];
    if (last && Math.abs(last[0] - x) <= epsilon && Math.abs(last[1] - y) <= epsilon) continue;
    out.push([x, y]);
  }
  const first = out[0];
  const last = out[out.length - 1];
  if (first && last && out.length > 1 && Math.abs(first[0] - last[0]) <= epsilon && Math.abs(first[1] - last[1]) <= epsilon) {
    out.pop();
  }
  return out;
}

/**
 * 剔除轮廓上的共线冗余顶点（含近共线：正弦夹角 ≤ epsilon）。
 *
 * 为什么需要：THREE.ExtrudeGeometry 的端盖三角化（earcut）对「设计上共线、浮点噪声下不严格共线」的
 * 顶点会切出零面积三角——阶梯剖面各级踏步外角都落在同一条斜线上，三点叉积常是 1e-17 量级，
 * 量化进 GLB 就成了 geom-degenerate。共线点对轮廓几何没有任何贡献，去掉后形状严格不变，
 * 端盖/侧壁还少几片碎三角。
 */
export function pruneCollinear(points: readonly P2[], epsilon = 1e-9): P2[] {
  const out: P2[] = points.map(([x, y]) => [x, y] as P2);
  let changed = true;
  while (changed && out.length > 3) {
    changed = false;
    for (let i = 0; i < out.length; i += 1) {
      const a = out[(i + out.length - 1) % out.length]!;
      const b = out[i]!;
      const c = out[(i + 1) % out.length]!;
      const ux = b[0] - a[0];
      const uy = b[1] - a[1];
      const vx = c[0] - b[0];
      const vy = c[1] - b[1];
      const lu = Math.hypot(ux, uy);
      const lv = Math.hypot(vx, vy);
      if (lu === 0 || lv === 0) continue; // 重复点由 dedupeProfile 处理
      const sin = Math.abs(ux * vy - uy * vx) / (lu * lv);
      // 只删严格落在 a→c 段内的点（点积 > 0 且投影不过端点），避免误删 180° 回折的尖刺。
      const dot = ux * vx + uy * vy;
      if (sin <= epsilon && dot > 0) {
        out.splice(i, 1);
        changed = true;
        break;
      }
    }
  }
  return out;
}

/**
 * 圆角多边形：逐角半径 + 相切圆弧。
 *
 * 半径 0 或夹角接近平角时保留尖角；`segs` 决定圆角带宽段数。
 * 枪的机匣侧视、护木截面、枪托轮廓、弹匣截面全部由它生成。
 */
export function roundProfile(points: readonly P2[], radii: number | readonly number[], segs = 2): P2[] {
  const n = points.length;
  const out: P2[] = [];
  for (let i = 0; i < n; i++) {
    const r = points[i] as P2;
    const a = points[(i + n - 1) % n] as P2;
    const b = points[(i + 1) % n] as P2;
    let radius = typeof radii === "number" ? radii : radii[i] ?? 0;
    const ux = a[0] - r[0];
    const uy = a[1] - r[1];
    const vx = b[0] - r[0];
    const vy = b[1] - r[1];
    const du = Math.hypot(ux, uy);
    const dv = Math.hypot(vx, vy);
    const angle = du > 1e-9 && dv > 1e-9
      ? Math.acos(Math.max(-1, Math.min(1, (ux * vx + uy * vy) / (du * dv))))
      : Math.PI;

    if (radius <= 0 || angle > 3.05) {
      out.push([r[0], r[1]]);
      continue;
    }

    let tangent = radius / Math.tan(angle / 2);
    const limit = 0.45 * Math.min(du, dv);
    if (tangent > limit) {
      tangent = limit;
      radius = tangent * Math.tan(angle / 2);
    }

    const bx = ux / du + vx / dv;
    const by = uy / du + vy / dv;
    const bl = Math.hypot(bx, by);
    const centerDist = radius / Math.sin(angle / 2);
    const cx = r[0] + (bx / bl) * centerDist;
    const cy = r[1] + (by / bl) * centerDist;

    const start = Math.atan2(r[1] + (uy / du) * tangent - cy, r[0] + (ux / du) * tangent - cx);
    let sweep = Math.atan2(r[1] + (vy / dv) * tangent - cy, r[0] + (vx / dv) * tangent - cx) - start;
    while (sweep > Math.PI) sweep -= Math.PI * 2;
    while (sweep < -Math.PI) sweep += Math.PI * 2;

    for (let s = 0; s <= segs; s++) {
      const t = start + (sweep * s) / segs;
      out.push([cx + Math.cos(t) * radius, cy + Math.sin(t) * radius]);
    }
  }
  return dedupeProfile(out);
}

/** 圆角矩形轮廓。 */
export function rectProfile(x0: number, y0: number, x1: number, y1: number, radius: number, segs = 2): P2[] {
  return roundProfile([[x0, y0], [x1, y0], [x1, y1], [x0, y1]], radius, segs);
}

/** 圆形轮廓。 */
export function circleProfile(cx: number, cy: number, radius: number, segs = 16): P2[] {
  const out: P2[] = [];
  for (let i = 0; i < segs; i++) {
    const t = (i / segs) * Math.PI * 2;
    out.push([cx + Math.cos(t) * radius, cy + Math.sin(t) * radius]);
  }
  return out;
}

/** 胶囊/长圆槽轮廓：弹匣底板、拉柄槽、螺钉孔。 */
export function capsuleProfile(x0: number, y0: number, length: number, width: number, segs = 4): P2[] {
  const out: P2[] = [];
  const r = width / 2;
  const half = length / 2 - r;
  for (let i = 0; i <= segs; i++) {
    const t = -Math.PI / 2 + (i / segs) * Math.PI;
    out.push([x0 + half + Math.cos(t) * r, y0 + Math.sin(t) * r]);
  }
  for (let i = 0; i <= segs; i++) {
    const t = Math.PI / 2 + (i / segs) * Math.PI;
    out.push([x0 - half + Math.cos(t) * r, y0 + Math.sin(t) * r]);
  }
  return dedupeProfile(out);
}

/** 环形轮廓：管、消音器、镜筒、扳机护圈。 */
export function ringProfile(cx: number, cy: number, outer: number, inner: number, segs = 16): {
  profile: P2[];
  holes: P2[][];
} {
  return { profile: circleProfile(cx, cy, outer, segs), holes: [circleProfile(cx, cy, inner, segs)] };
}

// ─── 顶点表面 ───────────────────────────────────────────────────

function smoothstep(edge0: number, edge1: number, x: number): number {
  const t = Math.max(0, Math.min(1, (x - edge0) / (edge1 - edge0)));
  return t * t * (3 - 2 * t);
}

function linearColor(color: number | readonly [number, number, number]): [number, number, number] {
  if (typeof color === "number") {
    const c = new THREE.Color(color);
    return [c.r, c.g, c.b];
  }
  return [color[0], color[1], color[2]];
}

interface FaceData {
  readonly face: Float32Array;
  readonly mag: Float32Array;
  readonly triCount: number;
}

function faceData(geometry: THREE.BufferGeometry): FaceData {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  const triCount = Math.floor(position.count / 3);
  const face = new Float32Array(triCount * 3);
  const mag = new Float32Array(triCount);
  for (let f = 0; f < triCount; f++) {
    const a = f * 3;
    const x0 = position.getX(a);
    const y0 = position.getY(a);
    const z0 = position.getZ(a);
    const x1 = position.getX(a + 1);
    const y1 = position.getY(a + 1);
    const z1 = position.getZ(a + 1);
    const x2 = position.getX(a + 2);
    const y2 = position.getY(a + 2);
    const z2 = position.getZ(a + 2);
    const e1x = x1 - x0;
    const e1y = y1 - y0;
    const e1z = z1 - z0;
    const e2x = x2 - x0;
    const e2y = y2 - y0;
    const e2z = z2 - z0;
    const nx = e1y * e2z - e1z * e2y;
    const ny = e1z * e2x - e1x * e2z;
    const nz = e1x * e2y - e1y * e2x;
    const len = Math.hypot(nx, ny, nz) || 1;
    face[f * 3] = nx / len;
    face[f * 3 + 1] = ny / len;
    face[f * 3 + 2] = nz / len;
    mag[f] = len;
  }
  return { face, mag, triCount };
}

/**
 * 按位置哈希 + 折痕角重算法线。
 *
 * 这是"倒角读作金属"的关键：0.4 mm 的圆角带只有两三条窄面，
 * 共享法线才会连成一条连续高光；逐面平法线则退化成折痕。
 */
export function creaseNormals(geometry: THREE.BufferGeometry, creaseDeg = 50): void {
  const data = faceData(geometry);
  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  const count = position.count;
  const cosLimit = Math.cos((creaseDeg * Math.PI) / 180);

  const groups = new Map<string, number[]>();
  for (let v = 0; v < count; v++) {
    const key = `${Math.round(position.getX(v) * 1e5)},${Math.round(position.getY(v) * 1e5)},${Math.round(position.getZ(v) * 1e5)}`;
    const list = groups.get(key);
    if (list) list.push(v);
    else groups.set(key, [v]);
  }

  const out = new Float32Array(count * 3);
  for (const list of groups.values()) {
    const f0 = Math.floor((list[0] as number) / 3);
    const nx0 = data.face[f0 * 3] as number;
    const ny0 = data.face[f0 * 3 + 1] as number;
    const nz0 = data.face[f0 * 3 + 2] as number;
    for (const v of list) {
      let sx = 0;
      let sy = 0;
      let sz = 0;
      for (const u of list) {
        const f = Math.floor(u / 3);
        const nx = data.face[f * 3] as number;
        const ny = data.face[f * 3 + 1] as number;
        const nz = data.face[f * 3 + 2] as number;
        if (nx * nx0 + ny * ny0 + nz * nz0 >= cosLimit) {
          const m = data.mag[f] as number;
          sx += nx * m;
          sy += ny * m;
          sz += nz * m;
        }
      }
      const len = Math.hypot(sx, sy, sz);
      if (len > 1e-20) {
        out[v * 3] = sx / len;
        out[v * 3 + 1] = sy / len;
        out[v * 3 + 2] = sz / len;
      } else {
        out[v * 3] = nx0;
        out[v * 3 + 1] = ny0;
        out[v * 3 + 2] = nz0;
      }
    }
  }
  geometry.setAttribute("normal", new THREE.BufferAttribute(out, 3));
}

export interface PaintOptions extends Omit<SurfacePaint, "color"> {
  /** 不给颜色就只做折痕法线（"只要几何"的调用走这条）。 */
  readonly color?: number | readonly [number, number, number];
  readonly crease?: number;
  /** 平面投影 UV 的尺度（米 → 纹理单位）；只在几何本身没有 uv 时生效。 */
  readonly uvScale?: number;
  /** 几何自带解析法线时保留（圆角盒、车削已按折痕算过）。 */
  readonly keepNormals?: boolean;
}

/**
 * 焊接重复顶点并出索引：放样面逐三角形产点，不焊的话一个三角就是三个顶点。
 *
 * 键 = 全部属性量化后的拼接（法线单独用更细的容差），所以硬边不会被打通，
 * 只是把「同一个面上的同一个点」合并成一个索引。
 */
export function weldSolid(input: THREE.BufferGeometry, eps = 1e-5, normalEps = 1e-3): THREE.BufferGeometry {
  const position = input.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position || position.count === 0) return input;
  const names = Object.keys(input.attributes);
  const index = input.getIndex();
  const count = index ? index.count : position.count;
  const quant = (value: number, step: number): number => Math.round(value / step);

  const sources: number[] = [];
  const cache = new Map<string, number>();
  const indices = new Uint32Array(count);
  let key = "";
  for (let i = 0; i < count; i++) {
    const source = index ? index.getX(i) : i;
    key = "";
    for (const name of names) {
      const attribute = input.getAttribute(name) as THREE.BufferAttribute;
      const step = name === "normal" ? normalEps : eps;
      for (let c = 0; c < attribute.itemSize; c++) {
        key += `${quant(attribute.getComponent(source, c) as number, step)},`;
      }
      key += "|";
    }
    let target = cache.get(key);
    if (target === undefined) {
      target = sources.length;
      sources.push(source);
      cache.set(key, target);
    }
    indices[i] = target;
  }

  const welded = new THREE.BufferGeometry();
  for (const name of names) {
    const attribute = input.getAttribute(name) as THREE.BufferAttribute;
    const itemSize = attribute.itemSize;
    const out = new Float32Array(sources.length * itemSize);
    for (let i = 0; i < sources.length; i++) {
      const source = sources[i] as number;
      for (let c = 0; c < itemSize; c++) {
        out[i * itemSize + c] = attribute.getComponent(source, c) as number;
      }
    }
    welded.setAttribute(name, new THREE.BufferAttribute(out, itemSize));
  }
  welded.setIndex(new THREE.BufferAttribute(indices, 1));
  welded.computeBoundingBox();
  welded.computeBoundingSphere();
  return welded;
}

/**
 * 给几何补一份平面投影 UV（按顶点法线的最大分量挑投影面）。
 *
 * 为什么不是展开：产品管线的 uv 只服务 TEXCOORD_0 的存在性与可重复采样
 * （atlas 会重新排布），不吃岛屿形状；为 UV 展开付一套算法不值。
 */
export function ensurePlanarUv(geometry: THREE.BufferGeometry, scale = 1): void {
  if (geometry.getAttribute("uv")) return;
  const positions = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!positions) return;
  const normals = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  const count = positions.count;
  const out = new Float32Array(count * 2);
  for (let i = 0; i < count; i++) {
    const nx = Math.abs(normals?.getX(i) ?? 0);
    const ny = Math.abs(normals?.getY(i) ?? 1);
    const nz = Math.abs(normals?.getZ(i) ?? 0);
    const x = positions.getX(i) * scale;
    const y = positions.getY(i) * scale;
    const z = positions.getZ(i) * scale;
    if (ny >= nx && ny >= nz) {
      out[i * 2] = x;
      out[i * 2 + 1] = z;
    } else if (nx >= nz) {
      out[i * 2] = z;
      out[i * 2 + 1] = y;
    } else {
      out[i * 2] = x;
      out[i * 2 + 1] = y;
    }
  }
  geometry.setAttribute("uv", new THREE.BufferAttribute(out, 2));
}

/**
 * 写顶点色与 `aSurf`（参考 `vh`）：剔除退化三角、按折痕角重算法线、
 * 用相邻面的法线变化估计曲率，凸边出磨损、凹边出 AO。
 */
export function paintGeometry(input: THREE.BufferGeometry, options: PaintOptions): THREE.BufferGeometry {
  // 没有颜色就只做折痕法线：库里的件大多不带顶点表面。
  const paintColor = options.color;
  if (paintColor === undefined || paintColor === null) {
    const plain = input.getIndex() ? input.toNonIndexed() : input.clone();
    if (!(options.keepNormals && input.getAttribute("normal"))) {
      creaseNormals(plain, options.crease ?? 50);
    }
    ensurePlanarUv(plain, options.uvScale);
    return plain;
  }
  const source = input.getIndex() ? input.toNonIndexed() : input;
  const position = source.getAttribute("position") as THREE.BufferAttribute;
  const normal = source.getAttribute("normal") as THREE.BufferAttribute | undefined;
  const uvSource = source.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const uvRaw = uvSource?.array as Float32Array | undefined;
  const raw = position.array as Float32Array;

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  for (let i = 0; i < raw.length; i += 9) {
    const e1x = (raw[i + 3] as number) - (raw[i] as number);
    const e1y = (raw[i + 4] as number) - (raw[i + 1] as number);
    const e1z = (raw[i + 5] as number) - (raw[i + 2] as number);
    const e2x = (raw[i + 6] as number) - (raw[i] as number);
    const e2y = (raw[i + 7] as number) - (raw[i + 1] as number);
    const e2z = (raw[i + 8] as number) - (raw[i + 2] as number);
    if (Math.hypot(e1y * e2z - e1z * e2y, e1z * e2x - e1x * e2z, e1x * e2y - e1y * e2x) < 1e-11) continue;
    for (let k = 0; k < 9; k++) positions.push(raw[i + k] as number);
    if (normal) {
      for (let k = 0; k < 9; k++) normals.push(normal.array[i + k] as number);
    }
    // 解析 UV 随滤后三角顶点同步复制：重建几何不得丢弃输入 UV，否则柱/环面回退平面投影。
    if (uvRaw) {
      const uvBase = (i / 3) * 2;
      for (let k = 0; k < 6; k++) uvs.push(uvRaw[uvBase + k] as number);
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  if (uvs.length > 0) {
    geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  }
  if (options.keepNormals && normals.length === positions.length) {
    geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  } else {
    creaseNormals(geometry, options.crease ?? 50);
  }

  const count = positions.length / 3;
  const color = linearColor(paintColor);
  const colors = new Float32Array(count * 3);
  const surfaces = new Float32Array(count * 4);
  const normalsAttr = geometry.getAttribute("normal") as THREE.BufferAttribute;

  // 曲率代理（参考算法）：|Δn·e| / |e|²，凸为正、凹为负。
  const convex = new Float32Array(count);
  const concave = new Float32Array(count);
  for (let f = 0; f < count; f += 3) {
    let gMax = 0;
    let gMin = 0;
    for (let m = 0; m < 3; m++) {
      const v = f + m;
      const w = f + ((m + 1) % 3);
      const ex = (positions[w * 3] as number) - (positions[v * 3] as number);
      const ey = (positions[w * 3 + 1] as number) - (positions[v * 3 + 1] as number);
      const ez = (positions[w * 3 + 2] as number) - (positions[v * 3 + 2] as number);
      const lenSq = ex * ex + ey * ey + ez * ez;
      if (lenSq < 1e-16) continue;
      const g = ((normalsAttr.getX(w) - normalsAttr.getX(v)) * ex
        + (normalsAttr.getY(w) - normalsAttr.getY(v)) * ey
        + (normalsAttr.getZ(w) - normalsAttr.getZ(v)) * ez) / lenSq;
      if (g > gMax) gMax = g;
      if (g < gMin) gMin = g;
    }
    convex[f] = convex[f + 1] = convex[f + 2] = gMax;
    concave[f] = concave[f + 1] = concave[f + 2] = gMin;
  }

  const wearScale = options.wear ?? 0;
  const bare = options.bare ?? 0;
  const zone = options.zone ?? 0;
  const aoBase = options.ao ?? 0;
  for (let v = 0; v < count; v++) {
    colors[v * 3] = color[0];
    colors[v * 3 + 1] = color[1];
    colors[v * 3 + 2] = color[2];
    const wear = Math.min(1, smoothstep(110, 520, convex[v] as number) * wearScale);
    const ao = Math.min(1, aoBase + 0.7 * smoothstep(110, 520, -(concave[v] as number)));
    surfaces[v * 4] = wear;
    surfaces[v * 4 + 1] = ao;
    surfaces[v * 4 + 2] = bare;
    surfaces[v * 4 + 3] = zone;
  }

  ensurePlanarUv(geometry, options.uvScale);
  geometry.setAttribute("color", new THREE.BufferAttribute(colors, 3));
  geometry.setAttribute("aSurf", new THREE.BufferAttribute(surfaces, 4));
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

// ─── 挤出 ───────────────────────────────────────────────────────

export interface ExtrudeOptions extends SolidOptions {
  readonly profile: readonly P2[];
  readonly holes?: readonly (readonly P2[])[];
  readonly depth: number;
  readonly bevel?: number;
  readonly bevelSegments?: number;
  readonly curveSegments?: number;
}

function profileExtent(profile: readonly P2[]): number {
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (const [x, y] of profile) {
    if (x < minX) minX = x;
    if (y < minY) minY = y;
    if (x > maxX) maxX = x;
    if (y > maxY) maxY = y;
  }
  return Math.min(maxX - minX, maxY - minY);
}

/** 点到线段距离平方。 */
function pointSegDist2(px: number, py: number, ax: number, ay: number, bx: number, by: number): number {
  const vx = bx - ax;
  const vy = by - ay;
  const len2 = vx * vx + vy * vy;
  const t = len2 > 1e-18 ? Math.max(0, Math.min(1, ((px - ax) * vx + (py - ay) * vy) / len2)) : 0;
  const dx = px - (ax + vx * t);
  const dy = py - (ay + vy * t);
  return dx * dx + dy * dy;
}

/** 两条闭合折线（外轮廓 / 孔洞）之间的最小距离：顶点到对方各边的距离取最小。 */
function contourClearance(a: readonly P2[], b: readonly P2[]): number {
  let best = Infinity;
  for (const [px, py] of a) {
    for (let i = 0; i < b.length; i += 1) {
      const [ax, ay] = b[i] as P2;
      const [bx, by] = b[(i + 1) % b.length] as P2;
      const d2 = pointSegDist2(px, py, ax, ay, bx, by);
      if (d2 < best) best = d2;
    }
  }
  for (const [px, py] of b) {
    for (let i = 0; i < a.length; i += 1) {
      const [ax, ay] = a[i] as P2;
      const [bx, by] = a[(i + 1) % a.length] as P2;
      const d2 = pointSegDist2(px, py, ax, ay, bx, by);
      if (d2 < best) best = d2;
    }
  }
  return Math.sqrt(best);
}

/** 轮廓族（外轮廓 + 各孔）之间的最小间隙；无孔或退化返回 Infinity。 */
function contoursMinClearance(profile: readonly P2[], holes: readonly (readonly P2[])[]): number {
  const loops = [profile, ...holes].filter((loop) => loop.length >= 3);
  let best = Infinity;
  for (let i = 0; i < loops.length; i += 1) {
    for (let j = i + 1; j < loops.length; j += 1) {
      const d = contourClearance(loops[i] as readonly P2[], loops[j] as readonly P2[]);
      if (d < best) best = d;
    }
  }
  return best;
}

/** 射线法判断点是否在闭合折线内部；边界点由后续间隙检查兜底。 */
function pointInContour(px: number, py: number, loop: readonly P2[]): boolean {
  let inside = false;
  for (let i = 0, j = loop.length - 1; i < loop.length; j = i, i += 1) {
    const [xi, yi] = loop[i] as P2;
    const [xj, yj] = loop[j] as P2;
    if ((yi > py) !== (yj > py)) {
      const x = xi + ((py - yi) * (xj - xi)) / (yj - yi);
      if (px < x) inside = !inside;
    }
  }
  return inside;
}

function cross2(ax: number, ay: number, bx: number, by: number, cx: number, cy: number): number {
  return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
}

/** 两闭合折线是否存在严格交叉（端点接触由间隙检查覆盖）。 */
function contoursCross(a: readonly P2[], b: readonly P2[]): boolean {
  for (let i = 0; i < a.length; i += 1) {
    const [ax, ay] = a[i] as P2;
    const [bx, by] = a[(i + 1) % a.length] as P2;
    for (let j = 0; j < b.length; j += 1) {
      const [cx, cy] = b[j] as P2;
      const [dx, dy] = b[(j + 1) % b.length] as P2;
      const d1 = cross2(ax, ay, bx, by, cx, cy);
      const d2 = cross2(ax, ay, bx, by, dx, dy);
      const d3 = cross2(cx, cy, dx, dy, ax, ay);
      const d4 = cross2(cx, cy, dx, dy, bx, by);
      if (d1 * d2 < 0 && d3 * d4 < 0) return true;
    }
  }
  return false;
}

/** 孔洞与外轮廓 / 已接纳孔之间的最小安全间隙（米）。 */
const HOLE_SAFE_GAP = 1e-4;

function holeFits(
  outer: readonly P2[],
  hole: readonly P2[],
  accepted: readonly (readonly P2[])[],
  gap: number,
): boolean {
  for (const [x, y] of hole) {
    if (!pointInContour(x, y, outer)) return false;
  }
  if (contoursCross(outer, hole)) return false;
  if (contourClearance(outer, hole) < gap) return false;
  for (const other of accepted) {
    if (contoursCross(other, hole)) return false;
    if (contourClearance(other, hole) < gap) return false;
  }
  return true;
}

/** 在外轮廓内找一个与外轮廓及已接纳孔都保持间隙的锚点；优先取包围盒网格中余量最大的点。 */
function interiorAnchor(outer: readonly P2[], accepted: readonly (readonly P2[])[]): P2 | undefined {
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (const [x, y] of outer) {
    if (x < minX) minX = x;
    if (x > maxX) maxX = x;
    if (y < minY) minY = y;
    if (y > maxY) maxY = y;
  }
  const gap = (p: P2): number => {
    if (!pointInContour(p[0], p[1], outer)) return -1;
    let d = contourClearance(outer, [p]);
    for (const other of accepted) d = Math.min(d, contourClearance(other, [p]));
    return d;
  };
  let best: P2 | undefined;
  let bestGap = HOLE_SAFE_GAP;
  const samples = 16;
  for (let i = 0; i <= samples; i += 1) {
    for (let j = 0; j <= samples; j += 1) {
      const p: P2 = [minX + ((maxX - minX) * i) / samples, minY + ((maxY - minY) * j) / samples];
      const d = gap(p);
      if (d > bestGap) {
        bestGap = d;
        best = p;
      }
    }
  }
  return best;
}

/**
 * 孔洞贴边 / 越界整备：声明的孔（cutout、壳壁内轮廓）落在斜切或倒角后的外轮廓附近时，
 * 可能局部越出外轮廓；ExtrudeGeometry 会漏生成孔壁形成开放边界。这里以轮廓内余量最大的
 * 锚点为中心等比收缩孔洞到恰好合法的最小尺寸；外轮廓内找不到锚点时才丢弃该孔。
 */
function fitHoleInside(
  outer: readonly P2[],
  hole: readonly P2[],
  accepted: readonly (readonly P2[])[],
): P2[] | undefined {
  if (holeFits(outer, hole, accepted, HOLE_SAFE_GAP)) return hole.slice();
  let cx = 0;
  let cy = 0;
  for (const [x, y] of hole) {
    cx += x;
    cy += y;
  }
  cx /= hole.length;
  cy /= hole.length;
  // 凹轮廓（折叠枪托骨架等）的孔心均值可能落在轮廓外：改用外轮廓内部锚点。
  let anchor: P2 | undefined = pointInContour(cx, cy, outer) ? [cx, cy] : undefined;
  if (!anchor || contourClearance(outer, [anchor]) < HOLE_SAFE_GAP) anchor = interiorAnchor(outer, accepted);
  if (!anchor) return undefined;
  const [ax, ay] = anchor;
  const scaled = (s: number): P2[] => hole.map(([x, y]) => [ax + (x - ax) * s, ay + (y - ay) * s] as P2);
  if (!holeFits(outer, scaled(0.05), accepted, HOLE_SAFE_GAP * 0.5)) return undefined;
  let lo = 0.05;
  let hi = 1;
  for (let i = 0; i < 22; i += 1) {
    const mid = (lo + hi) / 2;
    if (holeFits(outer, scaled(mid), accepted, HOLE_SAFE_GAP)) lo = mid;
    else hi = mid;
  }
  return scaled(lo);
}

/**
 * 剔除零面积三角并压紧顶点（非索引/索引几何都处理）。
 *
 * THREE.ExtrudeGeometry 的端盖由 earcut 三角化：阶梯剖面各级踏步外角落在同一条斜线上，
 * 三点在数学上共线、浮点噪声下叉积是 1e-17 量级，earcut 会把它当凸耳朵切出来——
 * 量化进 GLB 就是 geom-degenerate。这里在几何出厂前统一过滤面积 < areaEps 的三角；
 * 零面积三角不贡献任何表面，删掉不改变外观，也不会让邻边变成非流形（非流形只数 >2 面共边）。
 */
function dropDegenerateTriangles(geometry: THREE.BufferGeometry, areaEps = 1e-8): THREE.BufferGeometry {
  const pos = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!pos) return geometry;
  const index = geometry.getIndex();
  const triCount = Math.floor((index ? index.count : pos.count) / 3);
  const keep: number[] = [];
  for (let t = 0; t < triCount; t += 1) {
    const ia = index ? index.getX(t * 3) : t * 3;
    const ib = index ? index.getX(t * 3 + 1) : t * 3 + 1;
    const ic = index ? index.getX(t * 3 + 2) : t * 3 + 2;
    const ax = pos.getX(ia), ay = pos.getY(ia), az = pos.getZ(ia);
    const ux = pos.getX(ib) - ax, uy = pos.getY(ib) - ay, uz = pos.getZ(ib) - az;
    const vx = pos.getX(ic) - ax, vy = pos.getY(ic) - ay, vz = pos.getZ(ic) - az;
    const cx = uy * vz - uz * vy;
    const cy = uz * vx - ux * vz;
    const cz = ux * vy - uy * vx;
    if (0.5 * Math.hypot(cx, cy, cz) > areaEps) keep.push(t);
  }
  if (keep.length === triCount) return geometry;
  const out = new THREE.BufferGeometry();
  for (const [name, rawAttr] of Object.entries(geometry.attributes)) {
    const attr = rawAttr as THREE.BufferAttribute;
    const itemSize = attr.itemSize;
    const src = attr.array as Float32Array;
    const dst = new Float32Array(keep.length * 3 * itemSize);
    let o = 0;
    for (const t of keep) {
      for (let k = 0; k < 3; k += 1) {
        const vi = index ? index.getX(t * 3 + k) : t * 3 + k;
        for (let c = 0; c < itemSize; c += 1) dst[o++] = src[vi * itemSize + c]!;
      }
    }
    out.setAttribute(name, new THREE.BufferAttribute(dst, itemSize, attr.normalized));
  }
  for (const group of geometry.groups) {
    // 端盖/侧壁分组仅对多材质有用；本库挤出件单材质，整段保留为一组即可。
    out.addGroup(0, keep.length * 3, group.materialIndex ?? 0);
    break;
  }
  geometry.dispose();
  return out;
}

/** 带倒角与孔的轮廓挤出（参考 `SE`）。生成时从 z=0 起，跨度为 `depth`。 */
export function extrudeSolid(options: ExtrudeOptions): THREE.BufferGeometry {
  const profile = pruneCollinear(dedupeProfile(options.profile));
  const extent = profileExtent(profile);
  const holes: P2[][] = [];
  for (const hole of options.holes ?? []) {
    const points = pruneCollinear(dedupeProfile(hole));
    if (points.length >= 3) holes.push(points);
  }
  let bevel = Math.max(0, Math.min(options.bevel ?? 0, extent * 0.42, options.depth / 2 - MIN_DEPTH));
  // 孔洞先整备：越出外轮廓或贴边过近的孔按孔心等比收缩，保证每个孔都严格内含。
  const acceptedHoles: P2[][] = [];
  for (const hole of holes) {
    const fitted = fitHoleInside(profile, hole, acceptedHoles);
    if (fitted) acceptedHoles.push(fitted);
  }
  holes.length = 0;
  holes.push(...acceptedHoles);
  // 倒角层会沿轮廓法线外扩：孔与外轮廓（或孔与孔）的间隙若不足 3.5 倍倒角量，
  // ExtrudeGeometry 的孔壁与端盖轮廓错位，孔壁三角丢失形成开放边界。按实际间隙
  // 收敛倒角量；收敛后过小（不足声明值 1/4）则关闭倒角，避免只为微小倒角付出成倍面数。
  if (bevel > 0 && holes.length > 0) {
    const clearance = contoursMinClearance(profile, holes);
    const limit = clearance / 3.5;
    if (bevel > limit) bevel = limit >= bevel * 0.25 ? limit : 0;
  }
  const inner = Math.max(MIN_DEPTH, options.depth - bevel * 2);
  const shape = new THREE.Shape(profile.map(([x, y]) => new THREE.Vector2(x, y)));
  for (const hole of holes) {
    shape.holes.push(new THREE.Path(hole.map(([x, y]) => new THREE.Vector2(x, y))));
  }
  const geometry = dropDegenerateTriangles(
    new THREE.ExtrudeGeometry(shape, {
      depth: inner,
      bevelEnabled: bevel > 0,
      bevelThickness: bevel,
      bevelSize: bevel,
      bevelOffset: -bevel,
      bevelSegments: Math.max(1, options.bevelSegments ?? 2),
      steps: 1,
      curveSegments: options.curveSegments ?? 6,
    }),
  );
  // 不传 paint 就只要几何：库里的件很多不带顶点表面，这里不能强制上色。
  if (!options.paint) {
    creaseNormals(geometry, options.crease ?? 50);
    return geometry;
  }
  const painted = paintGeometry(geometry, { ...options.paint, crease: options.crease });
  geometry.dispose();
  return painted;
}

/** 沿 +Z 挤出一段实体，跨度为 z0..z1（含倒角）。 */
export function extrudeZ(
  profile: readonly P2[],
  z0: number,
  z1: number,
  options: Omit<ExtrudeOptions, "profile" | "depth">,
): THREE.BufferGeometry {
  const depth = Math.max(MIN_DEPTH, z1 - z0);
  const bevel = Math.max(0, Math.min(options.bevel ?? 0, depth / 2 - MIN_DEPTH));
  const geometry = extrudeSolid({ ...options, profile, depth });
  geometry.translate(0, 0, z0 + bevel);
  return geometry;
}

/**
 * 侧视轮廓板：轮廓画在 (z, y) 平面，沿宽度方向挤出并立起来居中。
 *
 * 机匣、护木侧壁、枪托、枪口制退器、扳机都用它——侧视轮廓可以直接画出
 * 抛壳口、导轨齿、M-LOK 槽、贴腮缺口，而不是事后用小盒子摆。
 */
export function extrudeSide(
  profile: readonly P2[],
  holes: readonly (readonly P2[])[],
  width: number,
  options: Omit<ExtrudeOptions, "profile" | "holes" | "depth">,
): THREE.BufferGeometry {
  const geometry = extrudeSolid({ ...options, profile, holes, depth: width });
  geometry.rotateY(-Math.PI / 2);
  geometry.translate(width / 2, 0, 0);
  return geometry;
}

// ─── 放样 ───────────────────────────────────────────────────────

/** 把 2D 轮廓放到 3D 截面：z 定位、绕 X 倾斜（rake）、缩放。 */
export function sectionAt(
  profile: readonly P2[],
  z: number,
  options: { rake?: number; sx?: number; sy?: number; cy?: number; dx?: number; dy?: number } = {},
): V3[] {
  const sx = options.sx ?? 1;
  const sy = options.sy ?? 1;
  const cy = options.cy ?? 0;
  const dx = options.dx ?? 0;
  const dy = options.dy ?? 0;
  const rake = options.rake ?? 0;
  return profile.map(([x, y]) => [x * sx + dx, (y - cy) * sy + cy + dy, z + rake * y] as V3);
}

function ringCenter(ring: readonly V3[]): V3 {
  let cx = 0;
  let cy = 0;
  let cz = 0;
  for (const p of ring) {
    cx += p[0];
    cy += p[1];
    cz += p[2];
  }
  const n = ring.length || 1;
  return [cx / n, cy / n, cz / n];
}

/**
 * 端面封盖：从环心扇形三角化，按"期望外法线"定绕向。
 *
 * 放样端面几乎都是凸轮廓（弹匣、护木、枪托截面），扇形足够；
 * 用期望法线判绕向可以避免把端面封反（反面在正面剔除下就是"漏底"）。
 */
function pushCap(out: number[], ring: readonly V3[], desired: V3): void {
  const center = ringCenter(ring);
  const fan = ring.filter((p, i) => {
    const q = ring[(i + ring.length - 1) % ring.length] as V3;
    return Math.hypot(p[0] - q[0], p[1] - q[1], p[2] - q[2]) > 1e-7;
  });
  if (fan.length < 3) return;
  for (let i = 0; i < fan.length; i++) {
    const a = fan[i] as V3;
    const b = fan[(i + 1) % fan.length] as V3;
    const ab: V3 = [a[0] - center[0], a[1] - center[1], a[2] - center[2]];
    const ac: V3 = [b[0] - center[0], b[1] - center[1], b[2] - center[2]];
    const nx = ab[1] * ac[2] - ab[2] * ac[1];
    const ny = ab[2] * ac[0] - ab[0] * ac[2];
    const nz = ab[0] * ac[1] - ab[1] * ac[0];
    if (nx * desired[0] + ny * desired[1] + nz * desired[2] >= 0) {
      out.push(...center, ...a, ...b);
    } else {
      out.push(...center, ...b, ...a);
    }
  }
}

/**
 * 多截面放样（参考 `Eu`）：截面点列数量必须一致，端面可封盖。
 *
 * 弹匣的弧形、护木的锥度、枪托的收分、握把的握感全靠它——
 * 用一串不同截面代替"并排几个盒子"。
 */
export function loftSolid(
  sections: readonly (readonly V3[])[],
  options: SolidOptions & { readonly caps?: readonly [boolean, boolean] },
): THREE.BufferGeometry {
  const first = sections[0];
  if (!first) throw new Error("loftSolid 需要至少一个截面");
  const ringSize = first.length;
  const positions: number[] = [];

  const centers = sections.map((ring) => ringCenter(ring));
  let orientation = 0;
  for (let s = 0; s < sections.length - 1; s++) {
    const ring = sections[s] as readonly V3[];
    const next = sections[s + 1] as readonly V3[];
    const center = centers[s] as V3;
    for (let i = 0; i < ringSize; i++) {
      const p = ring[i] as V3;
      const q = ring[(i + 1) % ringSize] as V3;
      const m = next[i] as V3;
      const e1: V3 = [q[0] - p[0], q[1] - p[1], q[2] - p[2]];
      const e2: V3 = [m[0] - p[0], m[1] - p[1], m[2] - p[2]];
      const cross: V3 = [
        e1[1] * e2[2] - e1[2] * e2[1],
        e1[2] * e2[0] - e1[0] * e2[2],
        e1[0] * e2[1] - e1[1] * e2[0],
      ];
      orientation += cross[0] * (p[0] - center[0]) + cross[1] * (p[1] - center[1]) + cross[2] * (p[2] - center[2]);
    }
  }

  for (let s = 0; s < sections.length - 1; s++) {
    const ring = sections[s] as readonly V3[];
    const next = sections[s + 1] as readonly V3[];
    for (let i = 0; i < ringSize; i++) {
      const j = (i + 1) % ringSize;
      const p = ring[i] as V3;
      const q = ring[j] as V3;
      const m = next[j] as V3;
      const n = next[i] as V3;
      if (orientation >= 0) positions.push(...p, ...q, ...m, ...p, ...m, ...n);
      else positions.push(...p, ...m, ...q, ...p, ...n, ...m);
    }
  }

  const caps = options.caps ?? [true, true];
  const firstCenter = centers[0] as V3;
  const secondCenter = centers[1] as V3 | undefined;
  const lastCenter = centers[centers.length - 1] as V3;
  const beforeLast = centers[centers.length - 2] as V3 | undefined;
  if (caps[0] && secondCenter) {
    pushCap(positions, sections[0] as readonly V3[], [
      firstCenter[0] - secondCenter[0],
      firstCenter[1] - secondCenter[1],
      firstCenter[2] - secondCenter[2],
    ]);
  }
  if (caps[1] && beforeLast) {
    pushCap(positions, sections[sections.length - 1] as readonly V3[], [
      lastCenter[0] - beforeLast[0],
      lastCenter[1] - beforeLast[1],
      lastCenter[2] - beforeLast[2],
    ]);
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  return paintGeometry(geometry, { ...options.paint, crease: options.crease });
}

// ─── 车削 ───────────────────────────────────────────────────────

/**
 * 剖面绕 Z 轴旋转（参考 `h0`）：剖面 x 为半径、y 为轴向（z = -y）。
 *
 * 相邻剖面段的法线按折痕角合并，圆头柱的端部才会是连续高光而不是硬边。
 */
export function revolveZ(
  profile: readonly P2[],
  segs: number,
  options: SolidOptions & { readonly ox?: number; readonly oy?: number },
): THREE.BufferGeometry {
  const segments: ({ nr: number; nf: number; len: number } | null)[] = [];
  for (let i = 0; i < profile.length - 1; i++) {
    const p = profile[i] as P2;
    const q = profile[i + 1] as P2;
    const dx = q[0] - p[0];
    const dy = q[1] - p[1];
    const len = Math.hypot(dx, dy);
    segments.push(len < 1e-8 ? null : { nr: dy / len, nf: -dx / len, len });
  }
  const cosLimit = Math.cos(((options.crease ?? 50) * Math.PI) / 180);
  const ox = options.ox ?? 0;
  const oy = options.oy ?? 0;
  const sideNormal = (index: number, other: number): [number, number] => {
    const current = segments[index] as { nr: number; nf: number; len: number };
    const near = other >= 0 && other < segments.length ? segments[other] : null;
    let x = current.nr * current.len;
    let y = current.nf * current.len;
    if (near && current.nr * near.nr + current.nf * near.nf >= cosLimit) {
      x += near.nr * near.len;
      y += near.nf * near.len;
    }
    const len = Math.hypot(x, y) || 1;
    return [x / len, y / len];
  };

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];

  // 解析柱面 UV：u 沿剖面轴向（剖面 y → 世界 z = -y）归一，v 沿周向（0..1 回绕）。
  // 车削件是规则回转体，直出解析 UV，不走平面投影兜底。
  let yMin = Infinity;
  let yMax = -Infinity;
  for (const [, y] of profile) {
    if (y < yMin) yMin = y;
    if (y > yMax) yMax = y;
  }
  const axialSpan = Math.max(1e-6, yMax - yMin);
  const axialU = (y: number): number => (y - yMin) / axialSpan;

  let base = 0;
  for (let i = 0; i < segments.length; i++) {
    if (!segments[i]) continue;
    let prev = i - 1;
    let next = i + 1;
    while (prev >= 0 && !segments[prev]) prev--;
    while (next < segments.length && !segments[next]) next++;
    const n0 = sideNormal(i, prev);
    const n1 = sideNormal(i, next);
    const p = profile[i] as P2;
    const q = profile[i + 1] as P2;
    const u0 = axialU(p[1]);
    const u1 = axialU(q[1]);
    for (let s = 0; s <= segs; s++) {
      const t = (s / segs) * Math.PI * 2;
      const cos = Math.cos(t);
      const sin = Math.sin(t);
      const v = s / segs;
      positions.push(ox + p[0] * cos, oy + p[0] * sin, -p[1], ox + q[0] * cos, oy + q[0] * sin, -q[1]);
      normals.push(n0[0] * cos, n0[0] * sin, -n0[1], n1[0] * cos, n1[0] * sin, -n1[1]);
      uvs.push(u0, v, u1, v);
    }
    for (let s = 0; s < segs; s++) {
      const a = base + s * 2;
      // 剖面沿 (r, y) 上行、世界 z = -y：外法线朝外时正确绕序为 (p_s, q_s, p_{s+1}) / (q_s, q_{s+1}, p_{s+1})。
      indices.push(a, a + 1, a + 2, a + 1, a + 3, a + 2);
    }
    base += (segs + 1) * 2;
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  return paintGeometry(geometry, { ...options.paint, crease: options.crease, keepNormals: true });
}

/** 两端收圆的柱（参考 `m0`）：枪管、镜筒、手指、护木内衬。 */
export function roundedCylinderZ(
  radius: number,
  length: number,
  segs: number,
  options: SolidOptions,
): THREE.BufferGeometry {
  const round = Math.min(radius * 0.25, length * 0.25);
  const half = length / 2;
  return revolveZ(
    [
      [0, -half],
      [radius - round, -half],
      [radius, -half + round],
      [radius, half - round],
      [radius - round, half],
      [0, half],
    ],
    segs,
    options,
  );
}

// ─── 合并与 AO ─────────────────────────────────────────────────

/** 合并成一件（只保留 position/normal/color/aSurf，参考 `Fs`）。 */
export interface MergeSolidsOptions {
  /**
   * 属性合并策略：
   * - `common`（默认）：固定输出 position / normal / color / aSurf，缺省补白（旧行为，丢弃 uv）；
   * - `union`：属性并集——position / normal 必有，其余属性（含 uv）任一子件携带就输出；
   *   子件缺失的标量属性按语义默认补齐（normal→(0,0,1)、color→(1,1,1)、aSurf→0、uv→(0,0)）。
   */
  readonly attributes?: "common" | "union";
}

/** 纹向轴码：0=x / 1=y / 2=z；TEXCOORD_1 = (axisCode, sign)。 */
export type GrainAxisSpec = "auto" | "x" | "y" | "z";
const GRAIN_AXIS_CODE: Record<"x" | "y" | "z", number> = { x: 0, y: 1, z: 2 };

/**
 * 纹向轴（P0-a）：把纹轴以顶点属性 `aGrain = (axisCode, sign)` 写到几何上。
 *
 * - `auto`：按零件几何 AABB 最长轴取（零件已含 rot / pos / ops / 涂装后的最终朝向）；
 *   平局按 y > x > z（近立方件优先竖纹）。
 * - 显式 `x/y/z`：直接取该轴。
 * - 写出的顶点属性随后由 SceneBake 的 `mergeSolids` 透传、`glb/write.ts` 写成 `TEXCOORD_1`；
 *   非 grain 材质不调用本函数，旧产物零字节变化。
 */
export function applyGrainAxis(geometry: THREE.BufferGeometry, axis: GrainAxisSpec = "auto"): void {
  const position = geometry.getAttribute("position");
  if (!position || position.count === 0) return;
  let code: number;
  if (axis === "auto") {
    geometry.computeBoundingBox();
    const box = geometry.boundingBox;
    const dx = box ? Math.abs(box.max.x - box.min.x) : 0;
    const dy = box ? Math.abs(box.max.y - box.min.y) : 0;
    const dz = box ? Math.abs(box.max.z - box.min.z) : 0;
    if (dy >= dx && dy >= dz) code = GRAIN_AXIS_CODE.y;
    else if (dx >= dz) code = GRAIN_AXIS_CODE.x;
    else code = GRAIN_AXIS_CODE.z;
  } else {
    code = GRAIN_AXIS_CODE[axis];
  }
  const grain = new Float32Array(position.count * 2);
  for (let i = 0; i < position.count; i++) {
    grain[i * 2] = code;
    grain[i * 2 + 1] = 1;
  }
  geometry.setAttribute("aGrain", new THREE.BufferAttribute(grain, 2));
}

export interface GeometryMaskOptions {
  /** 折痕归一化角（度）：超过它即边缘通道 = 1；同时作为曲率/凹槽通道的满量程。默认 50。 */
  readonly creaseDegrees?: number;
  /** 位置焊接容差（米）。默认 1e-4。 */
  readonly weldEpsilon?: number;
}

/**
 * 几何遮罩（P2-G，`_GMASK` 数据源）：给几何写顶点属性 `aGMask = (curv, edge, cavity, 0)`，三通道归一化到 0..1。
 *
 * - 按位置焊接建拓扑（与 normal 分缝无关），逐顶点比较同节点相邻三角的法线夹角与折向：
 *   - `y = edge`：最大折角（凸 ∪ 凹）归一化，折痕/硬边 → 1；
 *   - `x = curv`：最大「凸折角」归一化（棱角、凸起 → 高）；
 *   - `z = cavity`：最大「凹折角」归一化（阴角、凹槽 → 高）；
 * - 平面内部顶点三通道为 0；孤立/退化顶点为 0。
 * - 仅声明 `surface.mask` 的材质桶会调本函数；旧产物无该属性 → 输出字节不变。
 */
export function applyGeometryMask(geometry: THREE.BufferGeometry, options: GeometryMaskOptions = {}): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position || position.count === 0) return;
  const crease = Math.min(179, Math.max(5, options.creaseDegrees ?? 50));
  const quant = options.weldEpsilon && options.weldEpsilon > 0 ? options.weldEpsilon : 1e-4;
  const count = position.count;
  const indexAttr = geometry.getIndex();
  const triCount = indexAttr ? Math.floor(indexAttr.count / 3) : Math.floor(count / 3);
  if (triCount === 0) {
    geometry.setAttribute("aGMask", new THREE.BufferAttribute(new Float32Array(count * 4), 4));
    return;
  }
  const px = new Float64Array(count);
  const py = new Float64Array(count);
  const pz = new Float64Array(count);
  for (let i = 0; i < count; i++) {
    px[i] = position.getX(i);
    py[i] = position.getY(i);
    pz[i] = position.getZ(i);
  }
  const nodeOf = new Int32Array(count);
  const nodeMap = new Map<string, number>();
  let nodeCount = 0;
  for (let i = 0; i < count; i++) {
    const key = `${Math.round((px[i] as number) / quant)},${Math.round((py[i] as number) / quant)},${Math.round((pz[i] as number) / quant)}`;
    let node = nodeMap.get(key);
    if (node === undefined) {
      node = nodeCount++;
      nodeMap.set(key, node);
    }
    nodeOf[i] = node;
  }
  const triVert = new Int32Array(triCount * 3);
  const triN = new Float64Array(triCount * 3);
  const triCx = new Float64Array(triCount);
  const triCy = new Float64Array(triCount);
  const triCz = new Float64Array(triCount);
  const nodeTris: number[][] = Array.from({ length: nodeCount }, () => []);
  for (let t = 0; t < triCount; t++) {
    const a = indexAttr ? indexAttr.getX(t * 3) : t * 3;
    const b = indexAttr ? indexAttr.getX(t * 3 + 1) : t * 3 + 1;
    const c = indexAttr ? indexAttr.getX(t * 3 + 2) : t * 3 + 2;
    triVert[t * 3] = a;
    triVert[t * 3 + 1] = b;
    triVert[t * 3 + 2] = c;
    const ax = px[a] as number, ay = py[a] as number, az = pz[a] as number;
    const ux = (px[b] as number) - ax, uy = (py[b] as number) - ay, uz = (pz[b] as number) - az;
    const vx = (px[c] as number) - ax, vy = (py[c] as number) - ay, vz = (pz[c] as number) - az;
    let nx = uy * vz - uz * vy;
    let ny = uz * vx - ux * vz;
    let nz = ux * vy - uy * vx;
    const len = Math.hypot(nx, ny, nz);
    if (len > 1e-12) {
      nx /= len; ny /= len; nz /= len;
    } else {
      nx = 0; ny = 0; nz = 1;
    }
    triN[t * 3] = nx;
    triN[t * 3 + 1] = ny;
    triN[t * 3 + 2] = nz;
    triCx[t] = (ax + (px[b] as number) + (px[c] as number)) / 3;
    triCy[t] = (ay + (py[b] as number) + (py[c] as number)) / 3;
    triCz[t] = (az + (pz[b] as number) + (pz[c] as number)) / 3;
    const na = nodeOf[a] as number, nb = nodeOf[b] as number, nc = nodeOf[c] as number;
    (nodeTris[na] as number[]).push(t);
    if (nb !== na) (nodeTris[nb] as number[]).push(t);
    if (nc !== na && nc !== nb) (nodeTris[nc] as number[]).push(t);
  }
  const mask = new Float32Array(count * 4);
  const lowAngle = Math.min(10, crease * 0.25);
  const span = Math.max(1e-3, crease - lowAngle);
  const norm = (deg: number): number => Math.min(1, Math.max(0, (deg - lowAngle) / span));
  for (let t = 0; t < triCount; t++) {
    const nx = triN[t * 3] as number, ny = triN[t * 3 + 1] as number, nz = triN[t * 3 + 2] as number;
    for (let corner = 0; corner < 3; corner++) {
      const v = triVert[t * 3 + corner] as number;
      const list = nodeTris[nodeOf[v] as number] as number[];
      let maxConvex = 0;
      let maxConcave = 0;
      for (const other of list) {
        if (other === t) continue;
        const ox = triN[other * 3] as number, oy = triN[other * 3 + 1] as number, oz = triN[other * 3 + 2] as number;
        const dot = Math.min(1, Math.max(-1, nx * ox + ny * oy + nz * oz));
        const angle = (Math.acos(dot) * 180) / Math.PI;
        if (angle <= lowAngle) continue;
        const dx = (triCx[other] as number) - (px[v] as number);
        const dy = (triCy[other] as number) - (py[v] as number);
        const dz = (triCz[other] as number) - (pz[v] as number);
        // 相邻面重心在本面法线负侧 → 向内折（凸棱）；正侧 → 向外折（凹槽/阴角）。
        if (dx * nx + dy * ny + dz * nz <= 0) {
          if (angle > maxConvex) maxConvex = angle;
        } else if (angle > maxConcave) {
          maxConcave = angle;
        }
      }
      const curv = norm(maxConvex);
      const edge = norm(Math.max(maxConvex, maxConcave));
      const cavity = norm(maxConcave);
      const at = v * 4;
      // 同一顶点被多个三角角引用时取各通道最大值（硬边不因相邻面遮蔽）。
      if (curv > (mask[at] as number)) mask[at] = curv;
      if (edge > (mask[at + 1] as number)) mask[at + 1] = edge;
      if (cavity > (mask[at + 2] as number)) mask[at + 2] = cavity;
    }
  }
  geometry.setAttribute("aGMask", new THREE.BufferAttribute(mask, 4));
}

/** 外观随机（appearance-v1）：逐件相位 / 翻转 / 色调，由稳定身份哈希派生（同身份永远同值）。 */
export interface SurfaceVariantOptions {
  /** 稳定身份段（长度前缀序列化，避免拼接歧义）；调用方按固定词表传，不得用会话随机。 */
  readonly identity: readonly (string | number)[];
  /** 变体集层数（1..4，缺省 1；P3 前着色层只用层 0）。 */
  readonly variants?: number;
  /** 相位抖动倍率 0..1（缺省 1；0 = 只保留色调微扰）。 */
  readonly phaseJitter?: number;
  /** 是否允许逐件 U 翻转（缺省 false；真 = 法线贴图 x 由着色层自动取反）。 */
  readonly flip?: boolean;
}

/**
 * 给几何写顶点属性 `_SVAR = (phaseU, phaseV, variant + flip*0.5, tone)`。
 * 与 `applyGeometryMask` 同一约定：仅声明 `surface.variation` 的材质桶调用；
 * 每件（零件）整块同值，合并/简化由 `mergeSolids` / `simplifyMesh` 的 vec4 通道透传。
 */
export function applySurfaceVariant(geometry: THREE.BufferGeometry, options: SurfaceVariantOptions): void {
  const count = geometry.getAttribute("position")?.count ?? 0;
  if (count === 0) return;
  const sample = deriveAppearance(options.identity, { variants: options.variants ?? 1 });
  const phaseJitter = Math.min(1, Math.max(0, options.phaseJitter ?? 1));
  const flip = options.flip === true ? sample.flipU : false;
  const [phaseU, phaseV, variantCode, tone] = encodeSVariant({
    ...sample,
    flipU: flip,
  });
  const svar = new Float32Array(count * 4);
  for (let i = 0; i < count; i++) {
    svar[i * 4] = phaseU * phaseJitter;
    svar[i * 4 + 1] = phaseV * phaseJitter;
    svar[i * 4 + 2] = variantCode;
    svar[i * 4 + 3] = tone;
  }
  geometry.setAttribute("_SVAR", new THREE.BufferAttribute(svar, 4));
}

/** 合并多件实体：按三角形汤拼接。`attributes: "union"` 保留 uv 等并集属性。 */
export function mergeSolids(
  geometries: readonly THREE.BufferGeometry[],
  options: MergeSolidsOptions = {},
): THREE.BufferGeometry {
  const list = geometries.filter((g) => (g.getAttribute("position")?.count ?? 0) > 0);
  if (list.length === 0) return new THREE.BufferGeometry();
  if (list.length === 1) return list[0] as THREE.BufferGeometry;
  const union = options.attributes === "union";

  // 入参可能是索引几何（bakeBox / ExtrudeGeometry 都是）：这里按**三角形汤**拼，
  // 不先展开索引就会把顶点池当成三角形数组拼进去，拓扑直接错位。
  const soups: THREE.BufferGeometry[] = [];
  for (const geometry of list) {
    if (geometry.getIndex()) {
      const expanded = geometry.toNonIndexed();
      soups.push(expanded);
    } else {
      soups.push(geometry);
    }
  }

  const hasUv = union && soups.some((g) => g.getAttribute("uv") !== undefined);
  // 纹向轴：仅当任一子件带 aGrain 时才输出（旧产物无此属性 → 输出不变）；缺省补 (axis=y, sign=+1)。
  const hasGrain = soups.some((g) => g.getAttribute("aGrain") !== undefined);
  // 几何遮罩（P2-G）：同 grain —— 仅任一子件带 aGMask 才输出，旧产物零变化。
  const hasMask = soups.some((g) => g.getAttribute("aGMask") !== undefined);
  // 外观随机（appearance-v1）：仅任一子件带 _SVAR 才输出，旧产物零变化。
  const hasSVar = soups.some((g) => g.getAttribute("_SVAR") !== undefined);
  const position: number[] = [];
  const normal: number[] = [];
  const color: number[] = [];
  const surface: number[] = [];
  const uv: number[] = [];
  const grain: number[] = [];
  const mask: number[] = [];
  const svar: number[] = [];
  for (const geometry of soups) {
    const p = geometry.getAttribute("position") as THREE.BufferAttribute;
    const n = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
    const c = geometry.getAttribute("color") as THREE.BufferAttribute | undefined;
    const s = geometry.getAttribute("aSurf") as THREE.BufferAttribute | undefined;
    const t = hasUv ? (geometry.getAttribute("uv") as THREE.BufferAttribute | undefined) : undefined;
    const gr = hasGrain ? (geometry.getAttribute("aGrain") as THREE.BufferAttribute | undefined) : undefined;
    const mk = hasMask ? (geometry.getAttribute("aGMask") as THREE.BufferAttribute | undefined) : undefined;
    const sv = hasSVar ? (geometry.getAttribute("_SVAR") as THREE.BufferAttribute | undefined) : undefined;
    for (let i = 0; i < p.count; i++) {
      position.push(p.getX(i), p.getY(i), p.getZ(i));
      normal.push(n ? n.getX(i) : 0, n ? n.getY(i) : 0, n ? n.getZ(i) : 1);
      color.push(c ? c.getX(i) : 1, c ? c.getY(i) : 1, c ? c.getZ(i) : 1);
      surface.push(s ? s.getX(i) : 0, s ? s.getY(i) : 0, s ? s.getZ(i) : 0, s ? s.getW(i) : 0);
      if (hasUv) uv.push(t ? t.getX(i) : 0, t ? t.getY(i) : 0);
      if (hasGrain) grain.push(gr ? gr.getX(i) : 1, gr ? gr.getY(i) : 1);
      if (hasMask) mask.push(mk ? mk.getX(i) : 0, mk ? mk.getY(i) : 0, mk ? mk.getZ(i) : 0, mk ? mk.getW(i) : 0);
      // 缺省补 (0,0,0,0.5)：未写 _SVAR 的子件按无相位/无翻转/中值色调参与合并。
      if (hasSVar) svar.push(sv ? sv.getX(i) : 0, sv ? sv.getY(i) : 0, sv ? sv.getZ(i) : 0, sv ? sv.getW(i) : 0.5);
    }
  }
  const merged = new THREE.BufferGeometry();
  merged.setAttribute("position", new THREE.Float32BufferAttribute(position, 3));
  merged.setAttribute("normal", new THREE.Float32BufferAttribute(normal, 3));
  merged.setAttribute("color", new THREE.Float32BufferAttribute(color, 3));
  merged.setAttribute("aSurf", new THREE.Float32BufferAttribute(surface, 4));
  if (hasUv) merged.setAttribute("uv", new THREE.Float32BufferAttribute(uv, 2));
  if (hasGrain) merged.setAttribute("aGrain", new THREE.Float32BufferAttribute(grain, 2));
  if (hasMask) merged.setAttribute("aGMask", new THREE.Float32BufferAttribute(mask, 4));
  if (hasSVar) merged.setAttribute("_SVAR", new THREE.Float32BufferAttribute(svar, 4));
  merged.computeBoundingBox();
  merged.computeBoundingSphere();
  return merged;
}

export interface ContactAoOptions {
  /** 体素边长（米）：枪 0.0018、道具 0.01、结构 0.03。 */
  readonly voxel?: number;
  /** 采样半径（米）。 */
  readonly distance?: number;
  /** 最大压暗比例（0..1）。 */
  readonly strength?: number;
}

/**
 * 接触 AO（参考 `sy` 的简化版）：把整组零件体素化，再从每个顶点向
 * 上半球打 5 条短射线，命中就压暗顶点色。
 *
 * 这件东西决定"零件之间有没有缝"：导轨齿与机匣、弹匣与匣口、
 * 护木与机匣的接缝没有 AO 就会像同一块塑料。
 */
export function bakeContactAO(geometries: readonly THREE.BufferGeometry[], options: ContactAoOptions = {}): void {
  const list = geometries.filter((g) => (g.getAttribute("position")?.count ?? 0) > 0);
  if (list.length === 0) return;
  const voxel = options.voxel ?? 0.0018;
  const distance = options.distance ?? 0.05;
  const strength = options.strength ?? 0.45;

  let minX = Infinity;
  let minY = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  let maxZ = -Infinity;
  for (const geometry of list) {
    const p = geometry.getAttribute("position") as THREE.BufferAttribute;
    for (let i = 0; i < p.count; i++) {
      const x = p.getX(i);
      const y = p.getY(i);
      const z = p.getZ(i);
      if (x < minX) minX = x;
      if (y < minY) minY = y;
      if (z < minZ) minZ = z;
      if (x > maxX) maxX = x;
      if (y > maxY) maxY = y;
      if (z > maxZ) maxZ = z;
    }
  }
  const pad = 2;
  const nx = Math.ceil((maxX - minX) / voxel) + pad * 2;
  const ny = Math.ceil((maxY - minY) / voxel) + pad * 2;
  const nz = Math.ceil((maxZ - minZ) / voxel) + pad * 2;
  if (nx * ny * nz > 48_000_000) return; // 超大件跳过，交给离线烘焙
  const grid = new Uint8Array(nx * ny * nz);
  const ox = minX - pad * voxel;
  const oy = minY - pad * voxel;
  const oz = minZ - pad * voxel;
  const setCell = (x: number, y: number, z: number): void => {
    const ix = Math.floor((x - ox) / voxel);
    const iy = Math.floor((y - oy) / voxel);
    const iz = Math.floor((z - oz) / voxel);
    if (ix < 0 || iy < 0 || iz < 0 || ix >= nx || iy >= ny || iz >= nz) return;
    grid[(iz * ny + iy) * nx + ix] = 1;
  };

  for (const geometry of list) {
    const p = geometry.getAttribute("position") as THREE.BufferAttribute;
    // 索引几何必须先按 index 取三角顶点：直接按 p.count 步进 3 会把顶点池当三角形汤采样。
    const index = geometry.getIndex();
    const triCount = index ? Math.floor(index.count / 3) : Math.floor(p.count / 3);
    const vertexOf = (slot: number): number => (index ? index.getX(slot) : slot);
    for (let tri = 0; tri < triCount; tri++) {
      const ia = vertexOf(tri * 3);
      const ib = vertexOf(tri * 3 + 1);
      const ic = vertexOf(tri * 3 + 2);
      const ax = p.getX(ia);
      const ay = p.getY(ia);
      const az = p.getZ(ia);
      const bx = p.getX(ib);
      const by = p.getY(ib);
      const bz = p.getZ(ib);
      const cx = p.getX(ic);
      const cy = p.getY(ic);
      const cz = p.getZ(ic);
      const e = Math.max(
        Math.hypot(bx - ax, by - ay, bz - az),
        Math.hypot(cx - bx, cy - by, cz - bz),
        Math.hypot(ax - cx, ay - cy, az - cz),
      );
      const steps = Math.max(1, Math.ceil(e / (voxel * 0.7)));
      for (let i = 0; i <= steps; i++) {
        const u = i / steps;
        for (let j = 0; j <= steps - i; j++) {
          const v = j / steps;
          setCell(ax + (bx - ax) * u + (cx - ax) * v, ay + (by - ay) * u + (cy - ay) * v, az + (bz - az) * u + (cz - az) * v);
        }
      }
    }
  }

  const solid = (x: number, y: number, z: number): boolean => {
    const ix = Math.floor((x - ox) / voxel);
    const iy = Math.floor((y - oy) / voxel);
    const iz = Math.floor((z - oz) / voxel);
    if (ix < 0 || iy < 0 || iz < 0 || ix >= nx || iy >= ny || iz >= nz) return false;
    return grid[(iz * ny + iy) * nx + ix] === 1;
  };

  // 法线定向半球：以顶点法线为轴构造切平面正交基 (t, b)，5 条射线 = 法线 + 绕轴 4 个方位
  // 与法线成 ~38° 的锥面方向；底面朝下打、顶面朝上打，消除固定 +Y 半球的朝向偏置。
  const CONE = 0.78;
  const AXIS = 0.62;
  const step = voxel * 1.5;
  const steps = Math.max(2, Math.floor(distance / step));

  for (const geometry of list) {
    const p = geometry.getAttribute("position") as THREE.BufferAttribute;
    const n = geometry.getAttribute("normal") as THREE.BufferAttribute;
    // 没有顶点色就先垫一层白色：AO 只压暗，基色仍由材质给。
    // 这样"只有几何、没有表面"的旧件也能吃到 AO，不必先上色。
    let c = geometry.getAttribute("color") as THREE.BufferAttribute | undefined;
    if (!c) {
      const white = new Float32Array(p.count * 3).fill(1);
      c = new THREE.BufferAttribute(white, 3);
      geometry.setAttribute("color", c);
    }
    for (let v = 0; v < p.count; v++) {
      let nx = n.getX(v);
      let ny = n.getY(v);
      let nz = n.getZ(v);
      const nlen = Math.hypot(nx, ny, nz);
      if (nlen > 1e-8) {
        nx /= nlen;
        ny /= nlen;
        nz /= nlen;
      } else {
        nx = 0;
        ny = 1;
        nz = 0;
      }
      // 切平面基：ref 与法线不近平行。
      const rx = Math.abs(ny) > 0.9 ? 1 : 0;
      const ry = Math.abs(ny) > 0.9 ? 0 : 1;
      let tx = ry * nz - 0 * ny;
      let ty = 0 * nx - rx * nz;
      let tz = rx * ny - ry * nx;
      const tl = Math.hypot(tx, ty, tz) || 1;
      tx /= tl;
      ty /= tl;
      tz /= tl;
      const bx = ny * tz - nz * ty;
      const by = nz * tx - nx * tz;
      const bz = nx * ty - ny * tx;
      const px = p.getX(v) + nx * voxel * 0.6;
      const py = p.getY(v) + ny * voxel * 0.6;
      const pz = p.getZ(v) + nz * voxel * 0.6;
      let hits = 0;
      for (let k = 0; k < 5; k++) {
        let dx: number;
        let dy: number;
        let dz: number;
        if (k === 0) {
          dx = nx;
          dy = ny;
          dz = nz;
        } else {
          const sx = k === 1 ? 1 : k === 2 ? -1 : 0;
          const sy = k === 3 ? 1 : k === 4 ? -1 : 0;
          dx = nx * AXIS + (tx * sx + bx * sy) * CONE;
          dy = ny * AXIS + (ty * sx + by * sy) * CONE;
          dz = nz * AXIS + (tz * sx + bz * sy) * CONE;
        }
        for (let s = 1; s <= steps; s++) {
          if (solid(px + dx * step * s, py + dy * step * s, pz + dz * step * s)) {
            hits++;
            break;
          }
        }
      }
      const ao = 1 - strength * (hits / 5);
      c.setX(v, c.getX(v) * ao);
      c.setY(v, c.getY(v) * ao);
      c.setZ(v, c.getZ(v) * ao);
    }
    c.needsUpdate = true;
  }
}

/** 三角数（调试与门禁用）。 */
export function triangleCount(geometry: THREE.BufferGeometry): number {
  const index = geometry.getIndex();
  if (index) return Math.floor(index.count / 3);
  const position = geometry.getAttribute("position");
  return Math.floor((position?.count ?? 0) / 3);
}


