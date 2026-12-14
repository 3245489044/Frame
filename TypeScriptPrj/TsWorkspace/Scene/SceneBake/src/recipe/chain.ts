/**
 * 骨骼链（chain）：把「一段肢体 = 若干个手算节点」变成「一条骨链 + 每个关节的半径」。
 *
 * 起因：四肢的写法长期是一段一个节点，关节处靠人肉维持两条纪律——
 * ① 每段的两端都要**越过关节**（`t: [-0.1, …, 1.04]`），否则半径一细就露缝；
 * ② 关节上再放一个**比两侧都大**的球/壳盖住交叠台阶。
 * 这两条纪律在袖、护腕、肘垫、大腿、小腿、腕球上各写了一遍，改一处就要同步另一侧与相邻段。
 *
 * 这一层把纪律变成生成规则：
 *
 * ```jsonc
 * "params": { "chain": {
 *   "bones": ["shoulderL", "elbowL", "wristL"],
 *   "radii": [0.043, 0.034, 0.027],              // 每个骨点处的半径（长度 = 骨点个数）
 *   "runs": [
 *     { "from": 0, "to": 1, "material": "m_cloth", "overshoot": [0.045, 0.02] },
 *     { "from": 1, "to": 2, "material": "m_cloth", "overshoot": [0.03, -0.02] }
 *   ],
 *   "bridges": [{ "at": 1, "scale": 1.18, "material": "m_dark" }],
 *   "sides": 24, "refine": 3
 * } }
 * ```
 *
 * - `overshoot` 是**米**，正 = 越过关节向外延伸，负 = 提前收住；内脏式的越界由它一处控制。
 * - `bridges` 在关节骨点上生成一个球，半径 = `radii.at × scale`，默认 1.15（必须 > 相邻两段端半径）。
 * - 展开发生在派生之后（要骨点数字），早于骨段取样与镜像；产出的节点与手写版完全同构
 *   （显式 `spine` + `radii`，`loc` 在原点），所以几何工厂、缓存键、门禁都无感。
 * - 镜像传播：写了 `mirror: "x"` 的链，长出来的每一件都带同一个标记。
 */

import type { SceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { sampleProfileObject } from "../bake/formula/profile/index.js";
import { MIRROR_PARAM } from "./mirror.js";

export const CHAIN_PARAM = "chain";

type BoneTable = Readonly<Record<string, number | readonly number[]>>;

interface ChainRunDecl {
  /** 起点骨点下标（闭区间）。 */
  readonly from: number;
  /** 终点骨点下标（闭区间，且 > from）。 */
  readonly to: number;
  readonly material: string;
  /** [起点越界米数, 终点越界米数]，正 = 向外延伸。缺省 0。 */
  readonly overshoot?: number | readonly [number, number];
  /** 每段内部的额外站点数（含端点算 1；默认 3）。 */
  readonly samples?: number;
  readonly sides?: number;
  readonly refine?: number;
  /** 中段沿 +Z 的鼓度（米，抛物线），用于袖子/腿肚的轻微弧线。 */
  readonly bow?: number;
  /** 宽度轴（sweep.widthAxis），默认 auto。 */
  readonly widthAxis?: "auto" | "x" | "y" | "z";
  /**
   * 沿**整条 run**（弧长归一化 0→1）的双半径剖面，复用 `profile` 那套公式机制。
   *
   * 为什么必须按弧长而不是按骨段：肌肉的形状跨关节连续，按骨段各插各的，关节处必然出现
   * 折点；按整条 run 的参数插，膝眼、腓肠肌、脚踝的起伏才是一条曲线上的三个极值。
   * 给了 `profile` 时本段的 `radii`（骨点半径）不再参与插值。
   */
  readonly profile?: ChainRunProfile;
  /** 椭圆截面的幂次/前后差异（与 `sweep.section` 同构），作用于本段所有站。 */
  readonly section?: Readonly<Record<string, unknown>>;
}

interface ChainRunProfile {
  /** 控制点 `[t, r]`（圆）或 `[t, rx, rz]`（椭圆），t 是沿 run 的归一化参数 0→1。 */
  readonly points: readonly (readonly number[])[];
  /** 站数（2–48，默认 16）。它同时决定 spine 的采样密度。 */
  readonly samples?: number;
  /** `monotone`（保形，默认）/ `spline`（C2，能表达肌肉的局部极值）。 */
  readonly method?: "monotone" | "spline";
}

interface ChainBridgeDecl {
  /** 关节骨点下标。 */
  readonly at: number;
  /** 球半径 = radii[at] × scale。默认 1.15；给了 `radius` 时以 radius 为准。 */
  readonly scale?: number;
  /** 直接给半径（米）。 */
  readonly radius?: number;
  readonly material: string;
  /** 三轴拉伸（相对半径），默认 [1,1,1]。 */
  readonly stretch?: readonly [number, number, number];
  /** 相对骨点的偏移（米），默认 [0,0,0]。 */
  readonly offset?: readonly [number, number, number];
  readonly segments?: number;
  readonly rings?: number;
  /**
   * 用穹壳盖关节（膝甲/肩甲这类「有法兰边的硬壳」）。
   * 给了它就出 `domeShell`，否则出椭球。
   */
  readonly domeShell?: {
    readonly radius: number;
    readonly height: number;
    readonly thetaMax?: number;
    readonly flange?: number;
    readonly lip?: number;
    readonly samples?: number;
    readonly segments?: number;
    readonly refine?: number;
  };
}

interface ChainDecl {
  readonly bones: readonly string[];
  readonly radii: readonly number[];
  readonly runs: readonly ChainRunDecl[];
  readonly bridges?: readonly ChainBridgeDecl[];
  readonly sides?: number;
  readonly refine?: number;
}

function fail(code: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError(code, message, detail ?? {});
}

function readPoint(bones: BoneTable, key: string): readonly [number, number, number] {
  const value = bones[key];
  if (!Array.isArray(value) || value.length !== 3) {
    fail("chain/bone-missing", `chain 引用的骨点不存在或不是三维点：@bone.${key}`, { key });
  }
  return value as unknown as readonly [number, number, number];
}

function readChain(params: Readonly<Record<string, unknown>>): ChainDecl | null {
  const raw = params[CHAIN_PARAM];
  if (raw === undefined) return null;
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) fail("chain/invalid", "chain 必须是对象");
  const record = raw as Record<string, unknown>;

  const bones = record["bones"];
  if (!Array.isArray(bones) || bones.length < 2 || !bones.every((item) => typeof item === "string")) {
    fail("chain/invalid", "chain.bones 必须是 ≥2 个骨点名的数组");
  }
  const radii = record["radii"];
  if (!Array.isArray(radii) || radii.length !== bones.length || !radii.every((r) => typeof r === "number" && r > 0)) {
    fail("chain/invalid", "chain.radii 长度必须等于 bones 长度，且每个半径 > 0", {
      bones: bones.length,
      radii: Array.isArray(radii) ? radii.length : null,
    });
  }
  const runs = record["runs"];
  if (!Array.isArray(runs) || runs.length === 0) fail("chain/invalid", "chain.runs 不能为空");

  for (const [index, run] of (runs as ChainRunDecl[]).entries()) {
    if (!Number.isInteger(run.from) || !Number.isInteger(run.to)) fail("chain/invalid", `runs[${index}] 的 from/to 必须是整数`);
    if (run.from < 0 || run.to <= run.from || run.to >= bones.length) {
      fail("chain/invalid", `runs[${index}] 的区间越界（需 0 ≤ from < to ≤ ${bones.length - 1}）`, { run });
    }
    if (typeof run.material !== "string") fail("chain/invalid", `runs[${index}].material 必填`);
  }

  const bridges = Array.isArray(record["bridges"]) ? (record["bridges"] as ChainBridgeDecl[]) : [];
  for (const [index, bridge] of bridges.entries()) {
    if (!Number.isInteger(bridge.at) || bridge.at < 0 || bridge.at >= bones.length) {
      fail("chain/invalid", `bridges[${index}].at 越界（0..${bones.length - 1}）`, { bridge });
    }
    if (typeof bridge.material !== "string") fail("chain/invalid", `bridges[${index}].material 必填`);
  }

  return {
    bones: bones as string[],
    radii: radii as number[],
    runs: runs as ChainRunDecl[],
    bridges,
    sides: typeof record["sides"] === "number" ? (record["sides"] as number) : undefined,
    refine: typeof record["refine"] === "number" ? (record["refine"] as number) : undefined,
  };
}

function overshootPair(run: ChainRunDecl): [number, number] {
  const value = run.overshoot;
  if (value === undefined) return [0, 0];
  if (typeof value === "number") return [value, value];
  if (!Array.isArray(value) || value.length !== 2) fail("chain/invalid", "overshoot 必须是数字或 [起点, 终点]");
  return [Number(value[0] ?? 0), Number(value[1] ?? 0)];
}

function lerp(a: readonly [number, number, number], b: readonly [number, number, number], u: number): [number, number, number] {
  return [a[0] + (b[0] - a[0]) * u, a[1] + (b[1] - a[1]) * u, a[2] + (b[2] - a[2]) * u];
}

function span(a: readonly [number, number, number], b: readonly [number, number, number]): number {
  return Math.hypot(b[0] - a[0], b[1] - a[1], b[2] - a[2]);
}

/**
 * 带剖面的 run：先把「骨点 + 越界」折成一条中心线，再按**弧长均匀**布站，
 * 半径从剖面公式取（可 C2）。这样膝眼和腓肠肌是同一根曲线上的三个极值，
 * 而不是两段各自线性收放的锥管在关节处对折。
 */
function buildRunProfiled(
  run: ChainRunDecl,
  points: readonly (readonly [number, number, number])[],
  key: string,
): { spine: [number, number, number][]; radii: [number, number][] } {
  const profile = run.profile!;
  const count = Math.min(48, Math.max(2, Math.round(profile.samples ?? 16)));
  const sampled = sampleProfileObject({ [key]: { ...profile, samples: count } }, key);
  if (!sampled) fail("chain/invalid", `${key} 读不出剖面`);
  if (sampled.params.length !== count) {
    fail("chain/mismatch", `${key} 采样站数 ${sampled.params.length} 与请求的 ${count} 不一致`, { count });
  }
  const radiusX = sampled.values[0]!;
  const radiusZ = sampled.values[1] ?? radiusX;

  const [overStart, overEnd] = overshootPair(run);
  const head = points[run.from]!;
  const next = points[run.from + 1]!;
  const headLength = span(head, next) || 1;
  const vertices: [number, number, number][] = [lerp(head, next, overStart === 0 ? 0 : -overStart / headLength)];
  for (let index = run.from + 1; index <= run.to - 1; index += 1) {
    vertices.push([...points[index]!] as [number, number, number]);
  }
  const tailA = points[run.to - 1]!;
  const tailB = points[run.to]!;
  const tailLength = span(tailA, tailB) || 1;
  vertices.push(lerp(tailA, tailB, overEnd === 0 ? 1 : 1 + overEnd / tailLength));

  const cumulative = [0];
  for (let index = 1; index < vertices.length; index += 1) {
    cumulative.push(cumulative[index - 1]! + span(vertices[index - 1]!, vertices[index]!));
  }
  const total = cumulative.at(-1)!;
  if (!(total > 0)) fail("chain/degenerate", `${key}：这条 run 的长度为 0`, { key });

  const bow = run.bow ?? 0;
  const spine: [number, number, number][] = [];
  const radii: [number, number][] = [];
  for (let station = 0; station < count; station += 1) {
    const u = station / (count - 1);
    const target = u * total;
    let segment = 0;
    while (segment < vertices.length - 2 && target > cumulative[segment + 1]!) segment += 1;
    const length = cumulative[segment + 1]! - cumulative[segment]!;
    const local = length === 0 ? 0 : (target - cumulative[segment]!) / length;
    const point = lerp(vertices[segment]!, vertices[segment + 1]!, local);
    if (bow !== 0) point[2] += bow * 4 * u * (1 - u);
    spine.push(point);
    radii.push([radiusX[station]!, radiusZ[station]!]);
  }

  return { spine, radii };
}

/** 一条 run 展成一段 sweep 的 spine + radii。 */
function buildRun(
  chain: ChainDecl,
  run: ChainRunDecl,
  points: readonly (readonly [number, number, number])[],
  index: number,
): { spine: [number, number, number][]; radii: [number, number][] } {
  if (run.profile) return buildRunProfiled(run, points, `chain.runs[${index}].profile`);
  const samples = Math.max(1, Math.round(run.samples ?? 3));
  const [overStart, overEnd] = overshootPair(run);
  const spine: [number, number, number][] = [];
  const radii: [number, number][] = [];
  const bow = run.bow ?? 0;

  for (let segment = run.from; segment < run.to; segment += 1) {
    const a = points[segment]!;
    const b = points[segment + 1]!;
    const length = Math.hypot(b[0] - a[0], b[1] - a[1], b[2] - a[2]);
    const r0 = chain.radii[segment]!;
    const r1 = chain.radii[segment + 1]!;
    const last = segment === run.to - 1;

    for (let step = 0; step < samples; step += 1) {
      const u = step / samples;
      if (step === 0 && segment > run.from) continue; // 关节站由上段末尾提供，避免重复点
      let t = u;
      if (segment === run.from && step === 0 && overStart !== 0 && length > 0) {
        t = -overStart / length; // 越界：沿骨段延长线外插
      }
      const point = lerp(a, b, t);
      const swell = bow === 0 ? 0 : bow * 4 * Math.max(0, Math.min(1, t)) * (1 - Math.max(0, Math.min(1, t)));
      point[2] += swell;
      spine.push(point);
      const radius = r0 + (r1 - r0) * Math.max(0, Math.min(1, t));
      radii.push([radius, radius]);
    }

    if (last) {
      const tEnd = overEnd === 0 || length === 0 ? 1 : 1 + overEnd / length;
      const point = lerp(a, b, tEnd);
      const swell = bow === 0 ? 0 : bow * 4 * Math.max(0, Math.min(1, tEnd)) * (1 - Math.max(0, Math.min(1, tEnd)));
      point[2] += swell;
      spine.push(point);
      radii.push([r1, r1]);
    }
  }

  return { spine, radii };
}

/**
 * 展开 decl 里所有带 `chain` 的节点。必须在派生之后（要骨点数字），早于骨段取样与镜像。
 */
export function expandChains(decl: SceneDecl, bones: BoneTable): SceneDecl {
  const targets = decl.nodes.filter((node) => node.params?.[CHAIN_PARAM] !== undefined);
  if (targets.length === 0) return decl;

  const locs = { ...decl.locs };
  const matrix = { ...(decl.matrix ?? {}) };
  const nodes = decl.nodes.filter((node) => node.params?.[CHAIN_PARAM] === undefined);

  for (const node of targets) {
    const params = node.params ?? {};
    const chain = readChain(params)!;
    const points = chain.bones.map((bone) => readPoint(bones, bone));
    const shared = {
      ...(chain.sides !== undefined ? { sides: chain.sides } : {}),
      ...(chain.refine !== undefined ? { refine: chain.refine } : {}),
      ...(params[MIRROR_PARAM] !== undefined ? { [MIRROR_PARAM]: params[MIRROR_PARAM] } : {}),
    };

    // 链节点的落点必须是原点：几何直接在世界坐标里成型（与 spineBone 同口径）。
    const base = decl.locs[node.loc];
    if (base && typeof base.at === "string") {
      const transform = matrix[base.at];
      const pos = transform?.pos;
      const isOrigin =
        Array.isArray(pos) && pos.length === 3 && pos.every((value) => Number(value) === 0);
      if (!isOrigin) {
        fail(
          "chain/loc-not-origin",
          `chain 节点 ${node.id} 的落点不是原点：几何写在骨点坐标里，再叠落点会双倍位移`,
          { id: node.id, loc: node.loc },
        );
      }
    }

    for (const [index, run] of chain.runs.entries()) {
      const { spine, radii } = buildRun(chain, run, points, index);
      const id = `${node.id}R${index}`;
      locs[`l_${id}`] = { at: { pos: [0, 0, 0] } };
      nodes.push({
        ...node,
        id,
        loc: `l_${id}`,
        kind: "sweep",
        params: {
          ...shared,
          ...(run.widthAxis && run.widthAxis !== "auto" ? { widthAxis: run.widthAxis } : {}),
          ...(run.section !== undefined ? { section: run.section } : {}),
          material: run.material,
          spine,
          radii,
          ...(run.sides !== undefined ? { sides: run.sides } : {}),
          ...(run.refine !== undefined ? { refine: run.refine } : {}),
        },
      });
    }

    for (const [index, bridge] of (chain.bridges ?? []).entries()) {
      const radius = bridge.radius ?? chain.radii[bridge.at]! * (bridge.scale ?? 1.15);
      const stretch = bridge.stretch ?? [1, 1, 1];
      const offset = bridge.offset ?? [0, 0, 0];
      const id = `${node.id}J${index}`;
      const point = points[bridge.at]!;
      locs[`l_${id}`] = {
        at: { pos: [point[0] + offset[0], point[1] + offset[1], point[2] + offset[2]] },
      };
      const mirrorParam = params[MIRROR_PARAM] !== undefined ? { [MIRROR_PARAM]: params[MIRROR_PARAM] } : {};
      const dome = bridge.domeShell;
      nodes.push({
        ...node,
        id,
        loc: `l_${id}`,
        kind: dome ? "domeShell" : "ellipsoid",
        params: dome
          ? {
              ...mirrorParam,
              radius: dome.radius,
              height: dome.height,
              ...(dome.thetaMax !== undefined ? { thetaMax: dome.thetaMax } : {}),
              ...(dome.flange !== undefined ? { flange: dome.flange } : {}),
              ...(dome.lip !== undefined ? { lip: dome.lip } : {}),
              samples: dome.samples ?? 16,
              segments: dome.segments ?? 36,
              refine: dome.refine ?? 2,
              material: bridge.material,
            }
          : {
              ...mirrorParam,
              size: [radius * 2 * stretch[0], radius * 2 * stretch[1], radius * 2 * stretch[2]],
              segments: bridge.segments ?? 22,
              rings: bridge.rings ?? 16,
              material: bridge.material,
            },
      });
    }
    // 链节点的矩阵条目可能仍被别的 loc 引用，保留不动；链节点自身不再产出对象。
  }

  return { ...decl, nodes, locs, matrix };
}
