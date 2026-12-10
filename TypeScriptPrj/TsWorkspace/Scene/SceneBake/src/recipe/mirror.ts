/**
 * 对称展开（mirror）：一件写一次，另一侧由框架镜像出来。
 *
 * 起因：人形/机甲/载具里成对件（左右臂、双耳、双马尾、双侧护肩）占配方节点数的三成，
 * 每对都是「抄一遍参数、把 x 取负、把 L 改成 R」。抄的那一份永远会漂：改了左边忘了右边，
 * 或者只改了骨名没改 x。这里把「对称」变成声明层的一个后缀，而不是复制粘贴。
 *
 * 语义（严格）：
 * - 只对 `loc.at` 型落点生效（多落点 placement 链的镜像需要重写父子链，暂不支持，直接报错而不是猜）。
 * - 镜像面可以写 `"x"` / `"y"` / `"z"`（等价 `at: 0`），也可以写 `{"axis":"x","at":-0.052}`：
 *   **对称轴不一定是坐标轴**。胸章这种「整组偏在躯干一侧、组内再左右对称」的件只有给 `at` 才能镜像；
 *   写死 x=0 会把它整个翻到另一侧。
 * - 变换侧：`pos[axis]` 关于平面取反（`2·at − x`）、另外两个轴的欧拉角取反
 *   （S·Rx·S = Rx，S·Ry·S = Ry(−θ)，S·Rz·S = Rz(−θ)）；
 *   几何侧：本地空间沿同一轴翻面 + 绕序反转 + UV 一手性翻转。
 *   几何只做「过本地原点」的纯反射，位移全部由落点承担——这样 `at ≠ 0` 与旋转可以同时成立。
 * - 因为「落点镜像 + 本地几何镜像」合起来才是真正的空间镜像，所以骨点表达式（`@bone.kneeL.*`）
 *   不需要改写 L/R：左膝 x 取负就是右膝（骨架本身就是左右对称的纯函数）。
 *
 * 必须在派生之后调用：落点坐标必须已经是数字，字符串分量说明派生没解完，直接报错。
 */

import type { SceneDecl, TransformDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";

/** 节点参数里声明镜像的键：`"mirror": "x"` 或 `"mirror": {axis, at}`。 */
export const MIRROR_PARAM = "mirror";

const MIRROR_SUFFIX = ".m";

export type MirrorAxis = "x" | "y" | "z";

export interface MirrorSpec {
  readonly axis: MirrorAxis;
  /** 镜像面在该轴上的位置（父坐标系里，米）。默认 0。 */
  readonly at: number;
}

const AXIS_INDEX: Record<MirrorAxis, 0 | 1 | 2> = { x: 0, y: 1, z: 2 };

/** 读镜像声明；没写返回 null，写错直接报错（不做猜测）。 */
export function readMirrorSpec(value: unknown, where = "mirror"): MirrorSpec | null {
  if (value === undefined || value === null || value === false) return null;
  if (value === "x" || value === "y" || value === "z") return { axis: value, at: 0 };
  if (typeof value === "object" && !Array.isArray(value)) {
    const record = value as Record<string, unknown>;
    const axis = record["axis"] ?? "x";
    if (axis !== "x" && axis !== "y" && axis !== "z") {
      throw new SceneBakeError("mirror/invalid", `${where}.axis 只能是 x / y / z: ${String(axis)}`, { where });
    }
    const at = record["at"] === undefined ? 0 : Number(record["at"]);
    if (!Number.isFinite(at)) {
      throw new SceneBakeError("mirror/invalid", `${where}.at 必须是有限数字: ${String(record["at"])}`, { where });
    }
    return { axis, at };
  }
  throw new SceneBakeError("mirror/invalid", `${where} 只能是 "x"/"y"/"z" 或 {axis, at}: ${String(value)}`, { where });
}

function readVec(value: unknown, where: string): [number, number, number] {
  if (!Array.isArray(value) || value.length !== 3) {
    throw new SceneBakeError("mirror/transform-invalid", `${where} 必须是三维向量: ${JSON.stringify(value)}`, {
      where,
    });
  }
  const out = value.map((item, index) => {
    if (typeof item !== "number" || !Number.isFinite(item)) {
      throw new SceneBakeError(
        "mirror/unresolved",
        `${where}[${index}] 不是有限数（${String(item)}）：镜像必须在派生之后展开`,
        { where, index },
      );
    }
    return item;
  });
  return [out[0]!, out[1]!, out[2]!];
}

/** 把一个局部变换关于 `{axis, at}` 面镜像：该轴位移取反，另两轴欧拉角取反。 */
export function mirrorTransform(
  transform: TransformDecl,
  where: string,
  spec: MirrorSpec = { axis: "x", at: 0 },
): TransformDecl {
  const pos = readVec(transform.pos ?? [0, 0, 0], `${where}.pos`);
  const rot = readVec(transform.rot ?? [0, 0, 0], `${where}.rot`);
  const axis = AXIS_INDEX[spec.axis];
  const nextPos: [number, number, number] = [...pos];
  nextPos[axis] = 2 * spec.at - pos[axis];
  const nextRot: [number, number, number] = [...rot];
  for (let index = 0; index < 3; index++) {
    if (index !== axis) nextRot[index] = -rot[index]!;
  }
  const next: TransformDecl = { pos: nextPos, rot: nextRot };
  if (transform.scale !== undefined) next.scale = transform.scale;
  return next;
}

/**
 * 把所有带 `mirror` 声明的节点展开成「原件 + 镜像件」。
 *
 * 原件的 `mirror` 参数会被剥掉（标记的意思是「这一件要翻面」，留着原件自己也翻），
 * 镜像件的参数与原件一致、只多出同一个标记——翻面发生在几何成型之后，
 * 参数里的一切该轴偏移（脊线、lateral、bow、arc 起始角…）都会被一起镜像。
 */
export function expandMirrors(decl: SceneDecl): SceneDecl {
  const targets = decl.nodes.filter((node) => readMirrorSpec(node.params?.[MIRROR_PARAM]) !== null);
  if (targets.length === 0) return decl;

  const locs = { ...decl.locs };
  const matrix = { ...(decl.matrix ?? {}) };
  const nodes = decl.nodes.map((node) => {
    if (readMirrorSpec(node.params?.[MIRROR_PARAM]) === null) return node;
    const { [MIRROR_PARAM]: _omit, ...rest } = node.params!;
    return { ...node, params: rest };
  });

  for (const node of targets) {
    const spec = readMirrorSpec(node.params?.[MIRROR_PARAM])!;
    const id = `${node.id}${MIRROR_SUFFIX}`;
    if (decl.nodes.some((other) => other.id === id)) {
      throw new SceneBakeError("mirror/id-collision", `镜像件 id 已存在: ${id}`, { id: node.id });
    }
    const loc = decl.locs[node.loc];
    if (!loc) {
      throw new SceneBakeError("mirror/loc-missing", `节点 ${node.id} 引用了不存在的 loc: ${node.loc}`, {
        id: node.id,
        loc: node.loc,
      });
    }
    if (!loc.at) {
      throw new SceneBakeError(
        "mirror/placement-unsupported",
        `节点 ${node.id} 的 loc 使用 placements（1:N 落点），镜像不支持：请拆成 at 型落点`,
        { id: node.id, loc: node.loc },
      );
    }

    const source: TransformDecl = typeof loc.at === "string" ? (matrix[loc.at] as TransformDecl | undefined) ?? {} : loc.at;
    const sourceName = typeof loc.at === "string" ? loc.at : null;
    const locName = `${node.loc}${MIRROR_SUFFIX}`;
    const mirrored = mirrorTransform(source, `mirror:${node.id}`, spec);

    if (sourceName) {
      const matrixName = `${sourceName}${MIRROR_SUFFIX}`;
      matrix[matrixName] = mirrored;
      locs[locName] = { ...loc, at: matrixName } as (typeof locs)[string];
    } else {
      locs[locName] = { ...loc, at: mirrored } as (typeof locs)[string];
    }

    nodes.push({
      ...node,
      id,
      loc: locName,
      params: { ...node.params, [MIRROR_PARAM]: node.params![MIRROR_PARAM] },
    });
  }

  return { ...decl, nodes, locs, matrix };
}
