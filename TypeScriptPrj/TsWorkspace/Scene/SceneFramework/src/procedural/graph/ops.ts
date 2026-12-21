/**
 * 材质图算子表 —— 最小闭集（P1 白名单）。
 *
 * 分层：
 * - 结构/算术：constant / coord / math / mapRange / mix / colorRamp / vectorMath / separateXYZ / combineXYZ
 * - 复合叶子：signal（委托 genericMaterial.evaluateSignal 全部 17 个信号算子）、
 *   profile（委托 profile.sampleProfile + profilePitch，保证与通用管线逐位同源）
 * - group 引用不在此求值：由 decl-material 的图编译器在生成期就地展开为扁平图。
 *
 * 纪律：算子只做纯数值变换，不读时间/随机/DOM；同参数同位置逐位可复现。
 */

import { clamp, lerp } from "../../math/num.js";
import { clamp01, smooth01 } from "../noise.js";
import { sampleProfile, type MaterialProfile } from "../profile.js";
import { evaluateSignal, FALLBACK_PROFILE, profilePitch, type SignalDecl } from "../genericMaterial.js";
import type { GraphEvalCtx, GraphOpDef, GraphValue } from "./types.js";
import { GRAPH_ATTR_DEFAULTS } from "./types.js";

type Args = readonly (GraphValue | undefined)[];

function numArg(args: Args, index: number, fallback = 0): number {
  const v = args[index];
  return typeof v === "number" && Number.isFinite(v) ? v : fallback;
}

function vecArg(args: Args, index: number, length: number): number[] {
  const v = args[index];
  if (Array.isArray(v)) {
    const out = new Array<number>(length);
    for (let i = 0; i < length; i++) out[i] = typeof v[i] === "number" && Number.isFinite(v[i]) ? v[i] : 0;
    return out;
  }
  return new Array<number>(length).fill(numArg(args, index, 0));
}

function paramNum(params: Readonly<Record<string, unknown>>, key: string, fallback: number): number {
  const v = params[key];
  return typeof v === "number" && Number.isFinite(v) ? v : fallback;
}

function paramPair(params: Readonly<Record<string, unknown>>, key: string, fallback: readonly [number, number]): [number, number] {
  const v = params[key];
  if (Array.isArray(v) && v.length >= 2 && Number.isFinite(v[0]) && Number.isFinite(v[1])) return [v[0], v[1]];
  return [fallback[0], fallback[1]];
}

function toArray(v: GraphValue | undefined): number[] {
  if (Array.isArray(v)) return v.slice();
  return [typeof v === "number" ? v : 0];
}

/** 逐分量二元运算：标量走标量分支，数组按较长一方长度广播标量。 */
function zip(a: GraphValue | undefined, b: GraphValue | undefined, fn: (x: number, y: number) => number): GraphValue {
  if (typeof a !== "number" && Array.isArray(a)) {
    const len = Array.isArray(b) ? Math.max(a.length, b.length) : a.length;
    const out = new Array<number>(len);
    for (let i = 0; i < len; i++) out[i] = fn(a[i] ?? 0, Array.isArray(b) ? b[i] ?? 0 : typeof b === "number" ? b : 0);
    return out;
  }
  return fn(typeof a === "number" ? a : 0, typeof b === "number" ? b : 0);
}

/** 混色模式（Blender Mix 节点同义）：a 为底、b 为叠。 */
function blendComponent(a: number, b: number, mode: string): number {
  switch (mode) {
    case "multiply":
      return a * b;
    case "screen":
      return 1 - (1 - a) * (1 - b);
    case "overlay":
      return a < 0.5 ? 2 * a * b : 1 - 2 * (1 - a) * (1 - b);
    case "softLight":
      return (1 - 2 * b) * a * a + 2 * b * a;
    case "add":
      return a + b;
    case "subtract":
      return a - b;
    default:
      return b;
  }
}

function clamp01Or(value: number, fallback: number): number {
  return Number.isFinite(value) ? clamp01(value) : fallback;
}


  /** 三维值噪声哈希（整数格点 → 0..1），跨平台确定、无表。 */
function hash3(ix: number, iy: number, iz: number, seed: number): number {
  let h = Math.imul(ix | 0, 374761393) ^ Math.imul(iy | 0, 668265263) ^ Math.imul(iz | 0, 2147483647) ^ Math.imul(seed | 0, 1274126177);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h = h ^ (h >>> 16);
  return (h >>> 0) / 4294967295;
}

function fade3(t: number): number {
  return t * t * t * (t * (t * 6 - 15) + 10);
}

/** 3D 值噪声（三线性 + quintic 插值）：p 为周期坐标（格点数）。 */
function valueNoise3(x: number, y: number, z: number, seed: number): number {
  const ix = Math.floor(x), iy = Math.floor(y), iz = Math.floor(z);
  const fx = fade3(x - ix), fy = fade3(y - iy), fz = fade3(z - iz);
  const c000 = hash3(ix, iy, iz, seed), c100 = hash3(ix + 1, iy, iz, seed);
  const c010 = hash3(ix, iy + 1, iz, seed), c110 = hash3(ix + 1, iy + 1, iz, seed);
  const c001 = hash3(ix, iy, iz + 1, seed), c101 = hash3(ix + 1, iy, iz + 1, seed);
  const c011 = hash3(ix, iy + 1, iz + 1, seed), c111 = hash3(ix + 1, iy + 1, iz + 1, seed);
  const x00 = c000 + (c100 - c000) * fx, x10 = c010 + (c110 - c010) * fx;
  const x01 = c001 + (c101 - c001) * fx, x11 = c011 + (c111 - c011) * fx;
  const y0 = x00 + (x10 - x00) * fy, y1 = x01 + (x11 - x01) * fy;
  return y0 + (y1 - y0) * fz;
}

/** 3D fbm：octaves 固定 ≤3（运行时成本预算：单次 noise3d 最多 3 个八度）。 */
function fbm3(x: number, y: number, z: number, octaves: number, seed: number): number {
  let sum = 0, amp = 0.5, norm = 0, f = 1;
  for (let o = 0; o < octaves; o++) {
    sum += amp * valueNoise3(x * f, y * f, z * f, seed + o * 17);
    norm += amp;
    amp *= 0.5;
    f *= 2;
  }
  return norm > 0 ? sum / norm : 0.5;
}

const NOISE3D_MAX_OCTAVES = 3;

export const GRAPH_OPS: Readonly<Record<string, GraphOpDef>> = Object.freeze({
  /** 常量：params.value 为标量或数组；数组额外拆出 x/y/z。 */
  constant: {
    inputs: [],
    outputs: ["value", "x", "y", "z"],
    eval: (_args, params) => {
      const raw = params.value;
      if (Array.isArray(raw)) {
        const value = raw.map((n) => (typeof n === "number" && Number.isFinite(n) ? n : 0));
        return [value, value[0] ?? 0, value[1] ?? 0, value[2] ?? 0];
      }
      const value = typeof raw === "number" && Number.isFinite(raw) ? raw : 0;
      return [value, value, 0, 0];
    },
  },

  /**
   * 坐标：P1 UV + 映射（先绕 (0.5,0.5) 旋转，再缩放，再平移）；
   * P2：`space="object" | "world"` 时 `pos` 输出为该空间的米制三维坐标（P2-3 3D procedural / triplanar 入口）。
   * 缺省 `space="uv"` 下 `pos` = `[u*tileMeters, v*tileMeters, 0]`。
   * 缺几何上下文时显式降级：`onMissingGeometry("pos")` 回调 + 平面降级坐标（不静默）。
   */
  coord: {
    inputs: [],
    outputs: ["u", "v", "uv", "pos"],
    eval: (_args, params, ctx) => {
      const [sx, sy] = paramPair(params, "scale", [1, 1]);
      const [ox, oy] = paramPair(params, "offset", [0, 0]);
      const rot = paramNum(params, "rotationDeg", 0);
      let du = ctx.u - 0.5;
      let dv = ctx.v - 0.5;
      if (rot !== 0) {
        const rad = (rot * Math.PI) / 180;
        const c = Math.cos(rad);
        const s = Math.sin(rad);
        const ru = du * c - dv * s;
        const rv = du * s + dv * c;
        du = ru;
        dv = rv;
      }
      const u = 0.5 + du * sx + ox;
      const v = 0.5 + dv * sy + oy;
      const tileMeters = ctx.tiling?.tileMeters ?? 1;
      const space = typeof params.space === "string" ? params.space : "uv";
      let pos: [number, number, number];
      if (space === "object" || space === "world") {
        const p = ctx.sample?.pos;
        if (Array.isArray(p) && p.length >= 3 && Number.isFinite(p[0]) && Number.isFinite(p[1]) && Number.isFinite(p[2])) {
          pos = [p[0]! + ox, p[1]! + oy, p[2]!];
        } else {
          ctx.sample?.onMissingGeometry?.("pos");
          pos = [u * tileMeters, v * tileMeters, 0];
        }
      } else {
        pos = [u * tileMeters, v * tileMeters, 0];
      }
      return [u, v, [u, v], pos];
    },
  },

  /** 标量算术：a/b/c 三输入，fn 选运算；comparison 返回 1/0。 */
  math: {
    inputs: ["a", "b", "c"],
    outputs: ["value"],
    eval: (args, params) => {
      const fn = typeof params.fn === "string" ? params.fn : "add";
      const a = numArg(args, 0, 0);
      const b = numArg(args, 1, 0);
      const c = numArg(args, 2, 0);
      let out: number;
      switch (fn) {
        case "add":
          out = a + b;
          break;
        case "subtract":
          out = a - b;
          break;
        case "multiply":
          out = a * b;
          break;
        case "divide":
          out = b === 0 ? 0 : a / b;
          break;
        case "power":
          out = Math.pow(a, b);
          break;
        case "minimum":
          out = Math.min(a, b);
          break;
        case "maximum":
          out = Math.max(a, b);
          break;
        case "absolute":
          out = Math.abs(a);
          break;
        case "floor":
          out = Math.floor(a);
          break;
        case "ceil":
          out = Math.ceil(a);
          break;
        case "fraction":
          out = a - Math.floor(a);
          break;
        case "sqrt":
          out = a <= 0 ? 0 : Math.sqrt(a);
          break;
        case "clamp":
          out = clamp(a, paramNum(params, "min", 0), paramNum(params, "max", 1));
          break;
        case "smoothstep":
          out = smooth01(a, b, c);
          break;
        case "lessThan":
          out = a < b ? 1 : 0;
          break;
        case "lessEqual":
          out = a <= b ? 1 : 0;
          break;
        case "greaterThan":
          out = a > b ? 1 : 0;
          break;
        case "greaterEqual":
          out = a >= b ? 1 : 0;
          break;
        default:
          out = 0;
          break;
      }
      if (params.clamp === true) out = clamp01(out);
      return [out];
    },
  },

  /** 区间映射（对标 Blender Map Range）：线性或 smoothstep，缺省夹到 [to[0], to[1]]。 */
  mapRange: {
    inputs: ["value"],
    outputs: ["result"],
    eval: (args, params) => {
      const [a, b] = paramPair(params, "from", [0, 1]);
      const [c, d] = paramPair(params, "to", [0, 1]);
      const v = numArg(args, 0, 0);
      const interp = typeof params.interp === "string" ? params.interp : "linear";
      let t: number;
      if (interp === "smoothstep") {
        t = a === b ? (v >= b ? 1 : 0) : smooth01(a, b, v);
      } else {
        t = a === b ? 0 : (v - a) / (b - a);
        if (params.clamp !== false) t = clamp01(t);
      }
      return [c + (d - c) * t];
    },
  },

  /** 混色：factor 缺省 1；dataType=float 走标量，color/vec3 走逐分量。 */
  mix: {
    inputs: ["factor", "a", "b"],
    outputs: ["result"],
    eval: (args, params) => {
      const factor = clamp01(numArg(args, 0, 1));
      const dataType = typeof params.dataType === "string" ? params.dataType : "float";
      const blend = typeof params.blend === "string" ? params.blend : "mix";
      const a = args[1];
      const b = args[2];
      if (dataType === "float") {
        const av = typeof a === "number" ? a : 0;
        const bv = typeof b === "number" ? b : 0;
        if (blend === "mix") return [lerp(av, bv, factor)];
        return [lerp(av, blendComponent(av, bv, blend), factor)];
      }
      const len = Array.isArray(b) ? b.length : Array.isArray(a) ? a.length : 3;
      const av = vecArg(args, 1, len);
      const bv = vecArg(args, 2, len);
      const out = new Array<number>(len);
      for (let i = 0; i < len; i++) {
        out[i] = blend === "mix" ? lerp(av[i], bv[i], factor) : lerp(av[i], blendComponent(av[i], bv[i], blend), factor);
      }
      return [out];
    },
  },

  /** 渐变色带：params.stops=[[pos,[r,g,b]],...]；interp=linear|constant|smooth。 */
  colorRamp: {
    inputs: ["fac"],
    outputs: ["color"],
    eval: (args, params) => {
      const rawStops = Array.isArray(params.stops) ? params.stops : [];
      const stops: Array<{ pos: number; color: [number, number, number] }> = [];
      for (const item of rawStops) {
        if (!Array.isArray(item) || item.length < 2) continue;
        const pos = typeof item[0] === "number" && Number.isFinite(item[0]) ? item[0] : 0;
        const col = Array.isArray(item[1]) ? item[1] : [];
        stops.push({
          pos: clamp01(pos),
          color: [
            typeof col[0] === "number" ? col[0] : 0,
            typeof col[1] === "number" ? col[1] : 0,
            typeof col[2] === "number" ? col[2] : 0,
          ],
        });
      }
      if (stops.length === 0) return [[0, 0, 0]];
      stops.sort((s0, s1) => s0.pos - s1.pos);
      const fac = clamp01(numArg(args, 0, 0));
      const first = stops[0];
      const last = stops[stops.length - 1];
      if (fac <= first.pos) return [[...first.color]];
      if (fac >= last.pos) return [[...last.color]];
      const interp = typeof params.interp === "string" ? params.interp : "linear";
      for (let i = 0; i < stops.length - 1; i++) {
        const s0 = stops[i];
        const s1 = stops[i + 1];
        if (fac >= s0.pos && fac <= s1.pos) {
          if (interp === "constant") return [[...s0.color]];
          const span = s1.pos - s0.pos;
          let t = span <= 0 ? 0 : (fac - s0.pos) / span;
          if (interp === "smooth") t = smooth01(0, 1, t);
          return [[lerp(s0.color[0], s1.color[0], t), lerp(s0.color[1], s1.color[1], t), lerp(s0.color[2], s1.color[2], t)]];
        }
      }
      return [[...last.color]];
    },
  },

  /** 向量算术：add/subtract/multiply/dot/scale/length；标量 b 自动广播。 */
  vectorMath: {
    inputs: ["a", "b", "scale"],
    outputs: ["value"],
    eval: (args, params) => {
      const fn = typeof params.fn === "string" ? params.fn : "add";
      const rawA = args[0];
      const len = Array.isArray(rawA) ? rawA.length : Math.max(1, Array.isArray(args[1]) ? args[1].length : 3);
      const a = vecArg(args, 0, len);
      if (fn === "length") {
        return [Math.hypot(...a)];
      }
      if (fn === "scale") {
        const s = numArg(args, 2, numArg(args, 1, 1));
        return [a.map((x) => x * s)];
      }
      const rawB = args[1];
      const b = typeof rawB === "number" ? new Array<number>(len).fill(rawB) : vecArg(args, 1, len);
      if (fn === "dot") {
        let sum = 0;
        for (let i = 0; i < len; i++) sum += a[i] * b[i];
        return [sum];
      }
      const out = new Array<number>(len);
      for (let i = 0; i < len; i++) {
        if (fn === "subtract") out[i] = a[i] - b[i];
        else if (fn === "multiply") out[i] = a[i] * b[i];
        else out[i] = a[i] + b[i];
      }
      return [out];
    },
  },

  separateXYZ: {
    inputs: ["vector"],
    outputs: ["x", "y", "z"],
    eval: (args) => {
      const v = toArray(args[0]);
      return [v[0] ?? 0, v[1] ?? 0, v[2] ?? 0];
    },
  },

  combineXYZ: {
    inputs: ["x", "y", "z"],
    outputs: ["vector"],
    eval: (args) => [[numArg(args, 0, 0), numArg(args, 1, 0), numArg(args, 2, 0)]],
  },

  /**
   * 信号叶子：委托 genericMaterial.evaluateSignal（17 算子单真源）。
   * 坐标口径与通用管线一致：normalizeMeters=false 时按米制取样；weight 按
   * `raw*w + 0.5*(1-w)` 向中性高度收敛（同 evaluateLayerSignal）。
   */
  signal: {
    inputs: [],
    outputs: ["value"],
    eval: (_args, params, ctx) => {
      const nested = params.signal;
      const decl = (nested && typeof nested === "object" ? nested : params) as SignalDecl;
      if (!decl || typeof decl.op !== "string") return [0.5];
      const tileMeters = ctx.tiling?.tileMeters ?? 1;
      const scale = ctx.normalizeMeters ? 1 : tileMeters;
      const raw = evaluateSignal(decl, ctx.u * scale, ctx.v * scale, ctx.seed, ctx.tiling, ctx.normalizeMeters);
      const weightRaw = typeof decl.weight === "number" && Number.isFinite(decl.weight) ? decl.weight : 1;
      const weight = clamp01(weightRaw);
      return [raw * weight + 0.5 * (1 - weight)];
    },
  },

/** 剖面叶子：委托 sampleProfile + profilePitch，与通用管线打底逐位同源。 */
  profile: {
    inputs: [],
    outputs: ["r", "g", "b", "height", "rough", "metal", "ao", "baseColor"],
    eval: (_args, params, ctx) => {
      const declared = params.profile as MaterialProfile | undefined;
      const profile = profilePitch(declared ?? FALLBACK_PROFILE, ctx.tiling);
      const s = sampleProfile(profile, ctx.u, ctx.v);
      return [s.r, s.g, s.b, s.height, s.rough, s.metal, s.ao, [s.r, s.g, s.b]];
    },
  },

  /**
   * P2-1 几何属性通道：读顶点/实例属性（curvature / ao / vertexColor / islandRandom / instanceRandom，0..1）。
   * 无属性旧网格（ctx.sample.attrs 缺失该通道）→ 走 GRAPH_ATTR_DEFAULTS 的显式降级并回调 onMissingAttr（不静默）。
   */
  attr: {
    inputs: [],
    outputs: ["value"],
    eval: (_args, params, ctx) => {
      const channel = typeof params.channel === "string" ? params.channel : "";
      const attrs = ctx.sample?.attrs;
      const raw = attrs ? attrs[channel] : undefined;
      if (typeof raw === "number" && Number.isFinite(raw)) return [clamp01(raw)];
      ctx.sample?.onMissingAttr?.(channel);
      const fallback = GRAPH_ATTR_DEFAULTS[channel];
      return [typeof fallback === "number" ? fallback : 0.5];
    },
  },

  /**
   * P2-3 3D procedural：输入 vec3 位置（米制，来自 coord{space:object/world} 的 pos），输出 0..1 fbm。
   * params：scaleMeters（特征波长米，缺省 0.25）、octaves（1..3，缺省 2）、seed、projection（planar | triplanar）、
   * blendSharpness（triplanar 混合锐度，缺省 2）。triplanar 用 |normal| 权重混合 xy/xz/yz 三个平面投影，
   * 缺法线时回调 onMissingGeometry("normal") 并退化为朝 +Z 的平面投影（不静默）。
   */
  noise3d: {
    inputs: ["pos"],
    outputs: ["value"],
    eval: (args, params, ctx) => {
      const p = vecArg(args, 0, 3);
      const scaleMeters = paramNum(params, "scaleMeters", 0.25) > 0 ? paramNum(params, "scaleMeters", 0.25) : 0.25;
      const octaves = Math.max(1, Math.min(NOISE3D_MAX_OCTAVES, Math.round(paramNum(params, "octaves", 2))));
      const seed = Math.round(paramNum(params, "seed", ctx.seed));
      const inv = 1 / scaleMeters;
      const projection = typeof params.projection === "string" ? params.projection : "planar";
      if (projection !== "triplanar") {
        return [clamp01(fbm3(p[0]! * inv, p[1]! * inv, p[2]! * inv, octaves, seed))];
      }
      const sharp = Math.max(0.01, paramNum(params, "blendSharpness", 2));
      let n = ctx.sample?.normal;
      if (!Array.isArray(n) || n.length < 3 || !Number.isFinite(n[0]) || !Number.isFinite(n[1]) || !Number.isFinite(n[2])) {
        ctx.sample?.onMissingGeometry?.("normal");
        n = [0, 0, 1];
      }
      const w: [number, number, number] = [
        Math.pow(Math.abs(n[0]!), sharp),
        Math.pow(Math.abs(n[1]!), sharp),
        Math.pow(Math.abs(n[2]!), sharp),
      ];
      const wsum = w[0] + w[1] + w[2];
      if (!(wsum > 0)) return [0.5];
      const fx = clamp01(fbm3(p[1]! * inv, p[2]! * inv, 0.5, octaves, seed + 3)); // YZ 投影（法线朝 X）
      const fy = clamp01(fbm3(p[0]! * inv, p[2]! * inv, 0.5, octaves, seed + 7)); // XZ 投影（法线朝 Y）
      const fz = clamp01(fbm3(p[0]! * inv, p[1]! * inv, 0.5, octaves, seed + 11)); // XY 投影（法线朝 Z）
      return [clamp01((fx * w[0] + fy * w[1] + fz * w[2]) / wsum)];
    },
  },
});

/** 算子名清单（与 decl-material graph.mjs 的白名单做一致性对账）。 */
export const GRAPH_OP_NAMES: readonly string[] = Object.freeze(Object.keys(GRAPH_OPS));

export { clamp01Or };
/** 几何算子 `ops.displace.noise` 与材质图 `noise3d` 共用同一 fbm 内核（B1-5：不写第二份噪声）。 */
export { fbm3 as noise3dFbm };
