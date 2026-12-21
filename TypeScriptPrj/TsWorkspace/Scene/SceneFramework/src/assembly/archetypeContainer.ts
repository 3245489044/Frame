/**
 * 集装箱族：五个构建器（壳体、冷藏、开顶复用同一套壳体逻辑）。
 *
 * 这是「一族一函数」的样板：改尺寸/配色只动参数，零件行序与历史配方逐行对应，
 * 因此 buildPropRecipe 出来的紧凑配方与原库件逐字节相同。
 */
import { type PartSpec, type ParamDecl, type ParamValues, type PropGroup, type Vec3 } from "./archetypeRuntime.js";

const RZ: Vec3 = [0, 0, Math.PI / 2];

interface ShellParams {
  span: number;
  height: number;
  width: number;
  palette: string;
}

const SHELL_PARAMS: ParamDecl[] = [
  { name: "span", type: "number", min: 2.4, max: 17, default: 6.06, unit: "m", zh: "长" },
  { name: "width", type: "number", min: 1.6, max: 2.9, default: 2.44, unit: "m", zh: "宽" },
  { name: "height", type: "number", min: 1.6, max: 3.4, default: 2.59, unit: "m", zh: "高" },
  { name: "palette", type: "enum", values: ["steel", "blue", "green", "red", "orange", "yellow", "white"], default: "steel", zh: "配色" },
];

/** 圆角盒段数不再写死 2：走框架的 defaultBevelSegments（按最小边分级），显式给过的 bs 不覆盖 */
const withBoxDefault = (parts: PartSpec[]): PartSpec[] =>
  parts.map((p) => (p.k === "c" && p.bs === undefined ? { bs: 2, ...p } : p));

function shellParts(p: ParamValues, roof: boolean): PartSpec[] {  const { span: L, height: H, width: W, palette: c } = p as unknown as ShellParams;
  const t = 0.055;
  const cx = L / 2 - 0.085;
  const cz = W / 2 - 0.085;
  const parts: PartSpec[] = [];

  parts.push({ k: "c", pos: [0, 0.055, 0], size: [L, 0.11, W], mat: "dark", bevel: 0.008 });
  if (roof) parts.push({ k: "c", pos: [0, H - 0.035, 0], size: [L, 0.07, W], mat: c, bevel: 0.006 });
  parts.push({ k: "w", pos: [0, H / 2, W / 2 - t / 2], size: [L - 0.14, H - 0.14, t], mat: c, bevel: 0.004 });
  parts.push({ k: "w", pos: [0, H / 2, -(W / 2 - t / 2)], size: [L - 0.14, H - 0.14, t], mat: c, bevel: 0.004 });
  parts.push({ k: "w", pos: [-L / 2 + t / 2, H / 2, 0], size: [t, H - 0.14, W - 0.14], mat: c, bevel: 0.004 });
  parts.push({ k: "w", pos: [L / 2 - t / 2, (H - 0.3) / 2 + 0.1, W / 4], size: [t, H - 0.42, W / 2 - 0.08], mat: c, bevel: 0.003 });
  parts.push({ k: "w", pos: [L / 2 - t / 2, (H - 0.3) / 2 + 0.1, -W / 4], size: [t, H - 0.42, W / 2 - 0.08], mat: c, bevel: 0.003 });

  for (const x of [-cx, cx]) {
    for (const z of [-cz, cz]) {
      parts.push({ k: "c", pos: [x, H / 2, z], size: [0.17, H, 0.17], mat: "dark", bevel: 0.004 });
      for (const y of [0.1, H - 0.09]) parts.push({ k: "c", pos: [x, y, z], size: [0.3, 0.17, 0.26], mat: "dark", bevel: 0.004 });
    }
  }
  for (const z of [-1, 1]) {
    for (const y of [0.18, H - 0.18]) parts.push({ k: "c", pos: [0, y, z * (W / 2 - 0.01)], size: [L - 0.1, 0.09, 0.07], mat: "dark", bevel: 0.003 });
  }

  const n = Math.min(18, Math.max(4, Math.round((L - 0.6) / 0.32)));
  const ribSpan = L - 0.7;
  const step = ribSpan / n;
  for (const z of [-1, 1]) {
    for (let i = 0; i < n; i += 1) {
      parts.push({ k: "c", pos: [-ribSpan / 2 + (i + 0.5) * step, H / 2, z * (W / 2 + 0.005)], size: [0.055, H - 0.42, 0.03], mat: c, bevel: 0 });
    }
  }
  for (let i = 0; i < 4; i += 1) {
    parts.push({ k: "c", pos: [L / 2 + 0.03, H / 2, -0.78 + i * 0.52], size: [0.05, H * 0.78, 0.05], mat: "galv", bevel: 0 });
  }
  return withBoxDefault(parts);
}

function reeferParts(p: ParamValues): PartSpec[] {
  const { span: L, height: H } = p as unknown as ShellParams;
  const parts = shellParts(p, true);
  parts.push({ k: "c", pos: [L / 2 + 0.2, H / 2 - 0.15, 0], size: [0.32, 1.05, 1.5], mat: "galv", bevel: 0.01 });
  for (const z of [-0.36, 0.36]) {
    parts.push({ k: "p", pos: [L / 2 + 0.38, H / 2 - 0.15, z], r: 0.32, h: 0.06, mat: "dark", seg: 16, rot: RZ });
  }
  parts.push({ k: "c", pos: [L / 2 + 0.06, H / 2, 0.95], size: [0.05, H - 0.5, 0.05], mat: "steel", bevel: 0 });
  return withBoxDefault(parts);
}

function openTopParts(p: ParamValues): PartSpec[] {
  const { span: L, height: H, width: W } = p as unknown as ShellParams;
  const parts = shellParts(p, false);
  const hx = L / 2 - 0.12;
  const hz = W / 2 - 0.06;
  parts.push({
    k: "h",
    pos: [0, H + 0.02, 0],
    mat: "tarp",
    thick: 0.08,
    curves: [
      { id: "c0", points: [[-hx, 0, -hz], [0, 0, -hz], [hx, 0, -hz]] },
      { id: "c1", points: [[-hx, 0, hz], [0, 0, hz], [hx, 0, hz]] },
      { id: "d0", points: [[-hx, 0, -hz], [-hx, 0, 0], [-hx, 0, hz]] },
      { id: "d1", points: [[hx, 0, -hz], [hx, 0, 0], [hx, 0, hz]] },
    ],
    patches: [{ id: "sheet", c0: "c0", c1: "c1", d0: "d0", d1: "d1" }],
    bands: [],
  });
  const n = Math.max(3, Math.round((L - 0.8) / 1.2));
  for (let i = 0; i < n; i += 1) {
    parts.push({ k: "c", pos: [-L / 2 + 0.4 + i * ((L - 0.8) / (n - 1)), H + 0.08, 0], size: [0.09, 0.1, W], mat: "dark", bevel: 0.003 });
  }
  return withBoxDefault(parts);
}

function flatrackParts(p: ParamValues): PartSpec[] {
  const { span: L, height: H, width: W, palette: c } = p as unknown as ShellParams;
  const parts: PartSpec[] = [];
  parts.push({ k: "c", pos: [0, 0.08, 0], size: [L, 0.16, W], mat: c, bevel: 0.01 });
  for (const sx of [-1, 1]) {
    const x = sx * (L / 2 - 0.12);
    for (const z of [-1, 1]) parts.push({ k: "c", pos: [x, H / 2, z * (W / 2 - 0.1)], size: [0.16, H, 0.16], mat: c, bevel: 0.004 });
    parts.push({ k: "c", pos: [x, H - 0.08, 0], size: [0.16, 0.16, W - 0.1], mat: c, bevel: 0.004 });
    for (const z of [-1, 1]) parts.push({ k: "c", pos: [x, 0.1, z * (W / 2 - 0.1)], size: [0.3, 0.17, 0.26], mat: "dark", bevel: 0.004 });
  }
  for (const z of [-1, 1]) {
    for (const y of [0.22, H - 0.3]) parts.push({ k: "c", pos: [0, y, z * (W / 2 - 0.03)], size: [L - 0.3, 0.08, 0.06], mat: "dark", bevel: 0.003 });
  }
  return withBoxDefault(parts);
}

/** 圆润壳体轮廓（B3-W2）：与 tools/data/specs/lib.mjs 的 profDished / profRing 同式同序（三角系数取 6 位小数）。 */
const tankSin = (deg: number): number => Number(Math.sin((deg * Math.PI) / 180).toFixed(6));
const tankCos = (deg: number): number => Number(Math.cos((deg * Math.PI) / 180).toFixed(6));

/** 压力容器闭合母线：半椭圆封头（dish·r）+ 直筒 + 顶封头，两端收在轴心 r = 0。 */
function tankDishedProfile(r: number, len: number, dish = 0.4, steps = 5): [number, number][] {
  const hy = dish * r;
  const yTop = len - hy;
  const pts: [number, number][] = [];
  for (let k = 0; k <= steps; k += 1) {
    const a = (90 * k) / steps;
    if (k === 0) pts.push([0, 0]);
    else if (k === steps) pts.push([r, hy]);
    else pts.push([tankSin(a) * r, hy - tankCos(a) * hy]);
  }
  pts.push([r, yTop]);
  for (let k = steps - 1; k >= 0; k -= 1) {
    const a = (90 * k) / steps;
    if (k === 0) pts.push([0, len]);
    else pts.push([tankSin(a) * r, yTop + tankCos(a) * hy]);
  }
  return pts;
}

/** 加强箍闭合环带：首末点重合（lathe 按闭合环生成），外鼓 bulge×rOut、上下边倒圆 chamfer×(y1−y0)。 */
function tankRingProfile(rIn: number, rOut: number, y0: number, y1: number, bulge = 0.035, chamfer = 0.35): [number, number][] {
  const c = chamfer * (y1 - y0);
  const oR = (1 + bulge) * rOut;
  return [[rIn, y0], [rOut, y0], [oR, y0 + c], [oR, y1 - c], [rOut, y1], [rIn, y1], [rIn, y0]];
}

function tankParts(p: ParamValues): PartSpec[] {
  const { span: L, radius: r } = p as unknown as { span: number; radius: number };
  const y0 = r * 0.95;
  const walk = y0 + r + 0.06;
  const legH = y0 + 0.1;
  // B3-W2 圆润壳体：与 tools/data/specs/container.mjs · containerTankSpec 同构（一行一行对得上，参数反推丢失即报门禁）。
  //   罐体 = 一整只 profDished 闭合旋转壳（半椭圆封头 + 直筒），两道加强箍 = profRing 闭合环箍，支腿 = x 行方管（截面 × 路径）。
  const ops = { normals: {} };
  const parts: PartSpec[] = [];
  parts.push({ k: "l", pos: [L / 2, y0, 0], profile: tankDishedProfile(r, L), mat: "white", seg: 28, refine: 2, rot: RZ, ops });
  for (const x of [-L / 6, L / 6]) {
    parts.push({ k: "l", pos: [x, y0, 0], profile: tankRingProfile(r * 0.985, r * 1.03, -0.04, 0.04), mat: "dark", seg: 28, refine: 2, rot: RZ, ops });
  }
  for (const z of [-r * 0.72, r * 0.72]) {
    parts.push({ k: "c", pos: [0, 0.1, z], size: [L, 0.2, 0.14], mat: "dark", bevel: 0.006, ops });
    for (const x of [-L / 4, L / 4]) {
      parts.push({
        k: "x",
        pos: [x, 0, z],
        outline: [[-0.08, -0.08], [0.08, -0.08], [0.08, 0.08], [-0.08, 0.08]],
        depth: 0.1,
        bevel: 0,
        path: [[0, 0, 0], [0, legH, 0]],
        mat: "dark",
        ops,
      });
    }
  }
  parts.push({ k: "c", pos: [0, walk, 0], size: [L - 1.2, 0.06, 0.5], mat: "galv", bevel: 0.004, ops });
  for (const x of [-1, 1]) parts.push({ k: "c", pos: [x * (L / 2 - 1.4), walk - 0.45, 0], size: [0.05, 0.9, 0.5], mat: "galv", bevel: 0, ops });
  parts.push({ k: "p", pos: [0, walk + 0.3, 0], r: 0.16, h: 0.5, mat: "galv", seg: 12, ops });
  return parts;
}

export const CONTAINER_GROUPS: Record<string, PropGroup> = {
  container_dry: {
    params: SHELL_PARAMS,
    coverage: 0.1,
    build: (p) => shellParts(p, true),
  },
  container_reefer: {
    params: [
      { name: "span", type: "number", min: 4, max: 17, default: 6.06, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 1.6, max: 2.9, default: 2.44, unit: "m", zh: "宽" },
      { name: "height", type: "number", min: 1.8, max: 3.4, default: 2.59, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["white", "green", "blue", "red", "steel"], default: "white", zh: "配色" },
    ],
    coverage: 0.1,
    build: reeferParts,
  },
  container_open: {
    params: [
      { name: "span", type: "number", min: 4, max: 17, default: 6.06, unit: "m", zh: "长" },
      { name: "width", type: "number", min: 1.6, max: 2.9, default: 2.44, unit: "m", zh: "宽" },
      { name: "height", type: "number", min: 1.8, max: 3.4, default: 2.59, unit: "m", zh: "高" },
      { name: "palette", type: "enum", values: ["steel", "blue", "green", "yellow", "white"], default: "steel", zh: "配色" },
    ],
    coverage: 0.1,
    build: openTopParts,
  },
  container_flat: {
    params: SHELL_PARAMS,
    coverage: 0.05,
    build: flatrackParts,
  },
  container_tank: {
    params: [
      { name: "span", type: "number", min: 4, max: 17, default: 6.06, unit: "m", zh: "长" },
      { name: "radius", type: "number", min: 0.6, max: 1.3, default: 1.05, unit: "m", zh: "罐半径" },
    ],
    coverage: 0.09,
    build: tankParts,
  },
};
