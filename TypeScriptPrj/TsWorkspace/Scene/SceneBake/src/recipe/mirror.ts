/**
 * 对称展开（mirror）：一件写一次，另一侧由框架镜像出来。
 *
 * 起因：人形/机甲/载具里成对件（左右臂、双耳、双马尾、双侧护肩）占配方节点数的三成，
 * 每对都是「抄一遍参数、把 x 取负、把 L 改成 R」。抄的那一份永远会漂：改了左边忘了右边，
 * 或者只改了骨名没改 x。这里把「对称」变成声明层的一个后缀，而不是复制粘贴。
 *
 * 语义（严格）：
 * - 只对 `loc.at` 型落点生效（多落点 placement 链的镜像需要重写父子链，暂不支持，直接报错而不是猜）。
 * - 镜像面固定为 `x = 0`：落点 pos.x 取负、rot 的 y/z 分量取负（M·Rx(θ)·M = Rx(θ)，
 *   M·Ry(θ)·M = Ry(−θ)，M·Rz(θ)·M = Rz(−θ)），几何在本地空间做 x 翻面 + 绕序反转。
 * - 因为「落点镜像 + 本地几何镜像」合起来才是真正的球面镜像，所以骨点表达式（`@bone.kneeL.*`）
 *   不需要改写 L/R：左膝 x 取负就是右膝（骨架本身就是左右对称的纯函数）。
 *
 * 必须在派生之后调用：落点坐标必须已经是数字，字符串分量说明派生没解完，直接报错。
 */

import type { SceneDecl, TransformDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";

/** 节点参数里声明镜像的键：`"mirror": "x"`。展开后写成 `mirror`（保留在参数里，几何层据此翻面）。 */
export const MIRROR_PARAM = "mirror";

const MIRROR_SUFFIX = ".m";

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

/** x 面镜像一个局部变换：pos.x 取负，rot.y / rot.z 取负。 */
export function mirrorTransform(transform: TransformDecl, where: string): TransformDecl {
  const pos = readVec(transform.pos ?? [0, 0, 0], `${where}.pos`);
  const rot = readVec(transform.rot ?? [0, 0, 0], `${where}.rot`);
  const next: TransformDecl = {
    pos: [-pos[0], pos[1], pos[2]],
    rot: [rot[0], -rot[1], -rot[2]],
  };
  if (transform.scale !== undefined) next.scale = transform.scale;
  return next;
}

/**
 * 把所有带 `mirror: "x"` 的节点展开成「原件 + 镜像件」。
 *
 * 原件的 `mirror` 参数保留（几何层据它决定是否翻面），镜像件的参数完全一致——
 * 因为翻面发生在几何成型之后，参数里的一切 x 偏移都会被一起镜像。
 */
export function expandMirrors(decl: SceneDecl): SceneDecl {
  const targets = decl.nodes.filter((node) => node.params?.[MIRROR_PARAM] === "x");
  if (targets.length === 0) return decl;

  const locs = { ...decl.locs };
  const matrix = { ...(decl.matrix ?? {}) };
  // 原件必须**去掉**标记：标记是「这一件要翻面」的意思，留着会让原件自己也翻过来，
  // 左右两件叠在同一侧（这正是世界坐标几何的件最容易露出来的错法）。
  const nodes = decl.nodes.map((node) => {
    if (node.params?.[MIRROR_PARAM] !== "x") return node;
    const { [MIRROR_PARAM]: _omit, ...rest } = node.params;
    return { ...node, params: rest };
  });

  for (const node of targets) {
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
    const mirrored = mirrorTransform(source, `mirror:${node.id}`);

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
      params: { ...node.params, [MIRROR_PARAM]: "x" },
    });
  }

  return { ...decl, nodes, locs, matrix };
}
