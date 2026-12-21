/**
 * 通用组件框架：把"轮胎、盖板、脚轮"这类实体写成可参数化、可安装的基础模型。
 *
 * 三个概念：
 *   ComponentSpec  组件本体：参数表 + 局部零件树 + 安装面（socket）
 *   MountDecl      一次挂载：装到宿主的哪个面、面内哪个 (u,v)、绕法向转多少
 *   AssemblySpec   一族 = 宿主几何（body）+ 面框架（faces）+ 挂载清单（mounts）
 *
 * 坐标规矩（组件作者必须遵守）：
 *   - socket 的原点 = 安装面中心；`axis` 给出该面的 u/v/n 三轴，n 指向"离开宿主"的方向。
 *   - 组件零件写在组件空间里，原点与 socket 原点重合时最省事；有偏移就写偏移。
 *   - 左右件靠"换宿主面 + yaw"实现，**禁止负缩放**：负行列式会翻三角绕序，法线变内向。
 */
import { FrameworkError } from "../errors.js";
import { quatFromEuler, quatMultiply, type Quat } from "../math/quat.js";
import type { ParamDecl, ParamValues, PartSpec, Vec3 } from "./archetypeRuntime.js";

/** 明细档：0 只结构件，1 加常见附件，2 加螺栓/铭牌/细纹。 */
export type DetailLevel = 0 | 1 | 2;

/** 六个规范面（法向 n 指向离开宿主的方位）。 */
export type HostFace = "top" | "bottom" | "sideX+" | "sideX-" | "sideZ+" | "sideZ-";

/** 安装面框架：原点 + 面内两轴 + 法向；三轴构成右手系（det=+1）。 */
export interface FaceFrame {
  readonly origin: Vec3;
  readonly u: Vec3;
  readonly v: Vec3;
  readonly n: Vec3;
}

/** 组件上的安装面：在哪个规范面上、面内偏移多少。 */
export interface SocketDecl {
  readonly name: string;
  readonly axis: HostFace;
  readonly at?: readonly [number, number];
}

/** 组件本体。 */
export interface ComponentSpec {
  readonly id: string;
  readonly version: number;
  readonly params: readonly ParamDecl[];
  readonly sockets: readonly SocketDecl[];
  readonly build: (params: ParamValues, detail: DetailLevel, sink: RowSink) => void;
}

/** 一次挂载。 */
export interface MountDecl {
  readonly component: string;
  /** 组件上的安装面名；缺省取第一个 socket。 */
  readonly socket?: string;
  /** 宿主的面名（AssemblySpec.faces 里登记的键）。 */
  readonly host: string;
  /** 宿主面内 (u,v) 坐标，单位米。 */
  readonly at?: readonly [number, number];
  /** 绕安装面法向的转角（弧度）；左右件用 Math.PI，不要用负缩放。 */
  readonly yaw?: number;
  /** 覆盖组件参数。 */
  readonly params?: ParamValues;
  /** 覆盖明细档。 */
  readonly detail?: DetailLevel;
}

/** 一族：宿主 + 安装面 + 挂载。 */
export interface AssemblySpec {
  readonly id: string;
  readonly params: readonly ParamDecl[];
  /** 宿主几何；通过 sink 发零件。 */
  readonly body: (params: ParamValues, sink: RowSink) => void;
  /** 宿主的安装面框架（键名即 MountDecl.host）。 */
  readonly faces: (params: ParamValues) => Record<string, FaceFrame>;
  readonly mounts: readonly MountDecl[] | ((params: ParamValues) => readonly MountDecl[]);
}

/** 零件出口：组件和宿主都往这里发零件。 */
export interface RowSink {
  add(spec: PartSpec): void;
}

/** 组件框架错误。 */
export class ComponentError extends FrameworkError {}

/** 挂载解算结果：局部点 p 映射到 origin + u*p.x + v*p.y + n*p.z。 */
export interface MountTransform {
  readonly origin: Vec3;
  readonly u: Vec3;
  readonly v: Vec3;
  readonly n: Vec3;
}

/** 六个规范面的基向量（u × v = n，全部右手系）。 */
export const FACE_BASIS: Readonly<Record<HostFace, { u: Vec3; v: Vec3; n: Vec3 }>> = {
  top: { u: [1, 0, 0], v: [0, 0, -1], n: [0, 1, 0] },
  bottom: { u: [1, 0, 0], v: [0, 0, 1], n: [0, -1, 0] },
  "sideX+": { u: [0, 0, -1], v: [0, 1, 0], n: [1, 0, 0] },
  "sideX-": { u: [0, 0, 1], v: [0, 1, 0], n: [-1, 0, 0] },
  "sideZ+": { u: [1, 0, 0], v: [0, 1, 0], n: [0, 0, 1] },
  "sideZ-": { u: [-1, 0, 0], v: [0, 1, 0], n: [0, 0, -1] },
};

const add = (a: Vec3, b: Vec3): Vec3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a: Vec3, b: Vec3): Vec3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const mul = (a: Vec3, s: number): Vec3 => [a[0] * s, a[1] * s, a[2] * s];
const dot = (a: Vec3, b: Vec3): number => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a: Vec3, b: Vec3): Vec3 => [
  a[1] * b[2] - a[2] * b[1],
  a[2] * b[0] - a[0] * b[2],
  a[0] * b[1] - a[1] * b[0],
];

/** 组件注册表（进程内，手写组件在 components/index.ts 里登记）。 */
const REGISTRY = new Map<string, ComponentSpec>();

export function registerComponent(spec: ComponentSpec): ComponentSpec {
  REGISTRY.set(spec.id, spec);
  return spec;
}

export function getComponent(id: string): ComponentSpec {
  const spec = REGISTRY.get(id);
  if (!spec) throw new ComponentError("component/unknown", `未登记的组件: ${id}`, { id });
  return spec;
}

export function hasComponent(id: string): boolean {
  return REGISTRY.has(id);
}

export function listComponents(): string[] {
  return [...REGISTRY.keys()].sort();
}

/** 面框架：由规范面 + 原点得到（origin 是面中心）。 */
export function faceFrame(axis: HostFace, origin: Vec3): FaceFrame {
  const basis = FACE_BASIS[axis];
  return { origin, u: basis.u, v: basis.v, n: basis.n };
}

/** 在面内绕 n 转 yaw：u' = u·cos + v·sin，v' = v·cos − u·sin。 */
function yawBasis(u: Vec3, v: Vec3, yaw: number): { u: Vec3; v: Vec3 } {
  const c = Math.cos(yaw);
  const s = Math.sin(yaw);
  return {
    u: [u[0] * c + v[0] * s, u[1] * c + v[1] * s, u[2] * c + v[2] * s],
    v: [v[0] * c - u[0] * s, v[1] * c - u[1] * s, v[2] * c - u[2] * s],
  };
}

/**
 * 解算一次挂载：把组件安装面贴到宿主面，返回 (origin,u,v,n)。
 *
 * 语义：组件 socket 的 u/v/n 分别对齐宿主的 u/v/n（再叠加 yaw）；socket 原点落到
 * 宿主面的 origin + u*atU + v*atV。
 */
export function resolveMount(face: FaceFrame, socket: SocketDecl, mount: Pick<MountDecl, "at" | "yaw"> = {}): MountTransform {
  const socketBasis = FACE_BASIS[socket.axis];
  const yawed = yawBasis(socketBasis.u, socketBasis.v, mount.yaw ?? 0);

  // R = B_host * B_socket^T：列 j = B_host * (B_socket^T e_j)。
  const col = (a: Vec3): Vec3 => add(add(mul(face.u, a[0]), mul(face.v, a[1])), mul(face.n, a[2]));
  const u = col([yawed.u[0], yawed.v[0], socketBasis.n[0]]);
  const v = col([yawed.u[1], yawed.v[1], socketBasis.n[1]]);
  const n = col([yawed.u[2], yawed.v[2], socketBasis.n[2]]);

  const det = dot(u, cross(v, n));
  if (det < 0.999 || det > 1.001) {
    throw new ComponentError("component/mirror-forbidden", `安装基行列式应为 +1，实际 ${det}（不要用负缩放镜像）`, {
      det,
      socket: socket.name,
    });
  }

  const socketAt = socket.at ?? [0, 0];
  const at = mount.at ?? [0, 0];
  const hostOrigin = add(add(face.origin, mul(face.u, at[0])), mul(face.v, at[1]));
  const localSocket = add(mul(socketBasis.u, socketAt[0]), mul(socketBasis.v, socketAt[1]));
  return {
    origin: sub(hostOrigin, add(add(mul(u, localSocket[0]), mul(v, localSocket[1])), mul(n, localSocket[2]))),
    u,
    v,
    n,
  };
}

/** 3×3 → 四元数（Shepperd 分支）。 */
function quatFromBasis(u: Vec3, v: Vec3, n: Vec3): Quat {
  const m00 = u[0], m01 = v[0], m02 = n[0];
  const m10 = u[1], m11 = v[1], m12 = n[1];
  const m20 = u[2], m21 = v[2], m22 = n[2];
  const trace = m00 + m11 + m22;
  if (trace > 0) {
    const s = Math.sqrt(trace + 1) * 2;
    return { w: s / 4, x: (m21 - m12) / s, y: (m02 - m20) / s, z: (m10 - m01) / s };
  }
  if (m00 > m11 && m00 > m22) {
    const s = Math.sqrt(1 + m00 - m11 - m22) * 2;
    return { w: (m21 - m12) / s, x: s / 4, y: (m01 + m10) / s, z: (m02 + m20) / s };
  }
  if (m11 > m22) {
    const s = Math.sqrt(1 + m11 - m00 - m22) * 2;
    return { w: (m02 - m20) / s, x: (m01 + m10) / s, y: s / 4, z: (m12 + m21) / s };
  }
  const s = Math.sqrt(1 + m22 - m00 - m11) * 2;
  return { w: (m10 - m01) / s, x: (m02 + m20) / s, y: (m12 + m21) / s, z: s / 4 };
}

/** 四元数 → 欧拉角（XYZ，与 quatFromEuler 同序）。 */
function eulerFromQuat(q: Quat): Vec3 {
  const x = q.x, y = q.y, z = q.z, w = q.w;
  const m00 = 1 - 2 * (y * y + z * z);
  const m01 = 2 * (x * y - w * z);
  const m02 = 2 * (x * z + w * y);
  const m12 = 2 * (y * z - w * x);
  const m22 = 1 - 2 * (x * x + z * z);
  return [Math.atan2(-m12, m22), Math.asin(Math.max(-1, Math.min(1, m02))), Math.atan2(-m01, m00)];
}

/** 把组件零件映射到宿主空间：位置按 u/v/n 展开，姿态用四元数合成。 */
export function transformPart(part: PartSpec, t: MountTransform): PartSpec {
  const pos = add(add(add(t.origin, mul(t.u, part.pos[0])), mul(t.v, part.pos[1])), mul(t.n, part.pos[2]));
  const identity =
    Math.abs(t.u[0] - 1) < 1e-12 && Math.abs(t.u[1]) < 1e-12 && Math.abs(t.u[2]) < 1e-12 &&
    Math.abs(t.v[1] - 1) < 1e-12 && Math.abs(t.v[0]) < 1e-12 && Math.abs(t.v[2]) < 1e-12 &&
    Math.abs(t.n[2] - 1) < 1e-12 && Math.abs(t.n[0]) < 1e-12 && Math.abs(t.n[1]) < 1e-12;
  const out: PartSpec = { ...part, pos };
  if (part.rot || !identity) {
    const mountQuat = quatFromBasis(t.u, t.v, t.n);
    const localQuat = quatFromEuler(part.rot);
    out.rot = eulerFromQuat(quatMultiply(mountQuat, localQuat));
  }
  return out;
}

/** 参数默认合并 + 范围校验（组件与族共用）。 */
export function resolveParams(decls: readonly ParamDecl[], values: ParamValues, owner: string): ParamValues {
  const byName = new Map(decls.map((d) => [d.name, d]));
  for (const key of Object.keys(values)) {
    if (!byName.has(key)) throw new ComponentError("component/unknown-param", `${owner} 未声明参数 ${key}`, { key });
  }
  const out: ParamValues = {};
  for (const d of decls) {
    const value = values[d.name] ?? d.default;
    if (d.type === "number") {
      if (typeof value !== "number" || !Number.isFinite(value)) {
        throw new ComponentError("component/param-type", `${owner}.${d.name} 需为数字`, { name: d.name, value });
      }
      if (d.min !== undefined && value < d.min) throw new ComponentError("component/param-out-of-range", `${owner}.${d.name}=${value} < ${d.min}`, { name: d.name, value, min: d.min });
      if (d.max !== undefined && value > d.max) throw new ComponentError("component/param-out-of-range", `${owner}.${d.name}=${value} > ${d.max}`, { name: d.name, value, max: d.max });
    } else if (d.type === "enum") {
      if (!d.values?.includes(String(value))) throw new ComponentError("component/param-out-of-range", `${owner}.${d.name}=${String(value)} 不在词表`, { name: d.name, value });
    }
    out[d.name] = value;
  }
  return out;
}

/** 明细档归一化：越界抛错，不静默钳制。 */
export function resolveDetail(value: unknown, fallback: DetailLevel = 1): DetailLevel {
  if (value === undefined) return fallback;
  if (typeof value !== "number" || value < 0 || value > 2 || Math.round(value) !== value) {
    throw new ComponentError("component/detail-invalid", `明细档必须是 0/1/2，实际 ${String(value)}`, { value });
  }
  return value as DetailLevel;
}

/**
 * 组装一族：宿主零件 + 各挂载展开的组件零件。
 * 纯函数：同参数同档位逐位一致。
 */
export function buildAssembly(
  spec: AssemblySpec,
  values: ParamValues = {},
  options: { detail?: DetailLevel } = {},
): PartSpec[] {
  const params = resolveParams(spec.params, values, spec.id);
  const detail = resolveDetail(options.detail, 1);
  const parts: PartSpec[] = [];
  const sink: RowSink = { add: (p) => parts.push(p) };
  spec.body(params, sink);

  const faces = spec.faces(params);
  const mounts = typeof spec.mounts === "function" ? spec.mounts(params) : spec.mounts;
  for (const mount of mounts) {
    const component = getComponent(mount.component);
    const socket = mount.socket ? component.sockets.find((s) => s.name === mount.socket) : component.sockets[0];
    if (!socket) {
      throw new ComponentError("component/socket-missing", `${component.id} 没有安装面 ${mount.socket ?? "(默认)"}`, {
        component: component.id,
        socket: mount.socket,
      });
    }
    const face = faces[mount.host];
    if (!face) {
      throw new ComponentError("component/face-missing", `${spec.id} 没有登记宿主面 ${mount.host}`, { host: mount.host });
    }
    const componentParams = resolveParams(component.params, mount.params ?? {}, `${spec.id}/${component.id}`);
    const t = resolveMount(face, socket, mount);
    const local: PartSpec[] = [];
    component.build(componentParams, resolveDetail(mount.detail, detail), { add: (p) => local.push(p) });
    for (const part of local) parts.push(transformPart(part, t));
  }
  return parts;
}

/** 零件三角估算（与 archetypeRuntime.triOf 同口径，兼容 t/k 两种写法）。 */
function partTris(p: PartSpec): number {
  const kind = (p as { k?: string; t?: string }).k ?? (p as { t?: string }).t;
  const seg = (p.seg as number | undefined) ?? 14;
  if (kind === "c") {
    const bs = (p.bs as number | undefined) ?? 4;
    return bs >= 8 ? 1228 : bs >= 6 ? 732 : bs >= 4 ? 364 : 12;
  }
  if (kind === "w") return ((p.bevel as number | undefined) ?? 0.008) > 0 ? 96 : 12;
  if (kind === "p" || kind === "t") return seg * 4 + 8;
  if (kind === "l") {
    const n = ((p.profile as unknown[] | undefined) ?? []).length;
    const refine = (p.refine as number | undefined) ?? 1;
    return (n - 1) * seg * 2 * (refine + 1) + seg * 2;
  }
  const rings = (p.rings as number | undefined) ?? 8;
  return seg * rings * 2;
}

export interface WheelComposeResult {
  parts: PartSpec[];
  replaced: number;
  skipped: { wheels: number; baseTris: number; added: number } | null;
}

/**
 * 组合：把退化轮（rubber 圆柱，轴向 +Z）换成 tireWheel / wheelSmall 实例。
 *
 * 判据是"构建器写法"而不是几何猜测：同一套 cyl 帮助函数产出的轮都是
 * rubber + 绕 X 转 90° 的圆柱，半径决定用轮胎还是小轮。
 * 预算守卫：替换后三角超过 capTriangles*ratio 的件整件不换（保留原行），
 * 保证不会把烘焙预算撑爆；调用方可以据此记录"未组合"清单。
 */
export function composeWheelParts(
  parts: PartSpec[],
  options: { detail?: DetailLevel; capTriangles?: number; ratio?: number } = {},
): WheelComposeResult {
  const detail = options.detail ?? 0;
  const cap = options.capTriangles ?? 20000;
  const ratio = options.ratio ?? 0.8;
  if (listComponents().length === 0) return { parts, replaced: 0, skipped: null };

  const single = (p: PartSpec): PartSpec[] | null => {
    const kind = (p as { k?: string; t?: string }).k ?? (p as { t?: string }).t;
    if (kind !== "p" || p.mat !== "rubber" || !p.rot) return null;
    const [rx, ry, rz] = p.rot;
    if (Math.abs(rx - Math.PI / 2) > 1e-3 || Math.abs(ry) > 1e-9 || Math.abs(rz) > 1e-9) return null;
    if (p.fil) return null;
    const r = (p.r as number | undefined) ?? 0;
    const w = (p.h as number | undefined) ?? 0;
    if (r <= 0 || w <= 0) return null;

    const big = r >= 0.16;
    const id = big ? "tireWheel" : "wheelSmall";
    const component = getComponent(id);
    const socket = component.sockets[0];
    // tireWheel 胎体自带 +0.02 外偏（cz=w/2+0.02），挂载原点内收同样的量，占位与圆柱一致
    const zOffset = big ? 0.02 : 0;
    const sign = p.pos[2] >= 0 ? 1 : -1;
    const face = faceFrame(sign > 0 ? "sideZ+" : "sideZ-", [p.pos[0], p.pos[1], p.pos[2] - sign * (w / 2 + zOffset)]);
    const params = resolveParams(component.params, { r, w }, `compose/${id}`);
    const t = resolveMount(face, socket, { at: [0, 0], yaw: 0 });
    const local: PartSpec[] = [];
    component.build(params, detail, { add: (q) => local.push(q) });
    const mapped = local.map((q) => transformPart(q, t));
    // 通用算子栈继承（B2-3）：轮行带 ops（族政策注入的行级算子栈）时，替换件要一并继承，
    // 否则被组件替换出来的轮子会成为"无政策"孤岛（族门禁 recipe matches policy 逐行验 ops）；
    // 组件自己显式声明了 ops 的以组件为准。
    if (p.ops === undefined) return mapped;
    return mapped.map((q) => (q.ops === undefined ? { ...q, ops: JSON.parse(JSON.stringify(p.ops)) as PartSpec["ops"] } : q));
  };

  const baseTris = parts.reduce((s, p) => s + partTris(p), 0);
  const targets = parts.map(single);
  const replaced = targets.filter((t) => t !== null).length;
  if (replaced === 0) return { parts, replaced: 0, skipped: null };
  const added = targets.reduce((s, t) => s + (t ? t.reduce((a, p) => a + partTris(p), 0) : 0), 0);
  if (baseTris + added > cap * ratio) return { parts, replaced: 0, skipped: { wheels: replaced, baseTris, added } };

  const out: PartSpec[] = [];
  for (let i = 0; i < parts.length; i += 1) {
    const t = targets[i];
    if (t) out.push(...t);
    else out.push(parts[i]);
  }
  return { parts: out, replaced, skipped: null };
}
