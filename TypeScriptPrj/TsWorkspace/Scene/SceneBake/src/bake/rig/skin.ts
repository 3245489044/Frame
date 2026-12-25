/**
 * 绑定执行端：把 BakedAsset 的节点几何烘到资产空间，并按骨段距离写蒙皮权重。
 *
 * 这一步是「装配之后、写 GLB 之前」的纯变换：
 * - 每个带网格的节点复制一份 mesh，顶点乘节点世界矩阵（蒙皮节点的 node 变换在
 *   glTF 里会被忽略，所以必须把绑定姿态烘进顶点）；
 * - 权重 = 顶点到每根骨段的距离包络（falloff 指数）+ 左右侧抑制 + 网格邻接平滑；
 * - 金属/发光等 `rigidMaterials` 网格只取最近一根骨，避免硬表面被拉软；
 * - 节点矩阵归一到单位阵、副本网格 key 改为 `@rig:<nodeIndex>`，保证不会与未绑定的
 *   共享网格互相污染。
 *
 * 不依赖任何角色 id / 节点命名：换一套 skeleton 或建模风格，同一份算法照跑。
 */

import { SceneBakeError } from "../../errors.js";
import type { ResolvedRig } from "../../recipe/rig.js";
import type { BakedAsset, BakedMesh, BakedNode, BakedRig, BakedRigJoint, BakedStats, Vec3 } from "../assemble/types.js";

type Point = readonly [number, number, number];

const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1] as const;

function add(a: Point, b: Point): Point {
  return [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
}

function sub(a: Point, b: Point): Point {
  return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
}

function dot(a: Point, b: Point): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

function cross(a: Point, b: Point): Point {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}

function normalize(a: Point): Point {
  const len = Math.hypot(a[0], a[1], a[2]);
  return len > 1e-12 ? [a[0] / len, a[1] / len, a[2] / len] : [0, 1, 0];
}

/** 点到骨段的最近距离平方（退化骨段按点处理）。 */
function segmentDistanceSq(p: Point, head: Point, tail: Point): number {
  const ab = sub(tail, head);
  const ap = sub(p, head);
  const len2 = dot(ab, ab);
  const t = len2 > 1e-12 ? Math.min(1, Math.max(0, dot(ap, ab) / len2)) : 0;
  const closest: Point = [head[0] + ab[0] * t, head[1] + ab[1] * t, head[2] + ab[2] * t];
  const d = sub(p, closest);
  return dot(d, d);
}

interface Transform {
  readonly matrix: readonly number[];
  readonly normal0: Point;
  readonly normal1: Point;
  readonly normal2: Point;
  readonly flipNormals: boolean;
}

function makeTransform(matrix: readonly number[]): Transform {
  const c0: Point = [matrix[0]!, matrix[1]!, matrix[2]!];
  const c1: Point = [matrix[4]!, matrix[5]!, matrix[6]!];
  const c2: Point = [matrix[8]!, matrix[9]!, matrix[10]!];
  // 余子式矩阵 = det * inverse-transpose；叉积列天然就是这个方向。
  const n0 = cross(c1, c2);
  const n1 = cross(c2, c0);
  const n2 = cross(c0, c1);
  const det = dot(c0, n0);
  return {
    matrix,
    normal0: n0,
    normal1: n1,
    normal2: n2,
    flipNormals: det < 0,
  };
}

function transformPosition(t: Transform, x: number, y: number, z: number): Point {
  const m = t.matrix;
  return [
    m[0]! * x + m[4]! * y + m[8]! * z + m[12]!,
    m[1]! * x + m[5]! * y + m[9]! * z + m[13]!,
    m[2]! * x + m[6]! * y + m[10]! * z + m[14]!,
  ];
}

function transformNormal(t: Transform, x: number, y: number, z: number, outOffset: number, output: Float32Array): void {
  const sign = t.flipNormals ? -1 : 1;
  const nx = (t.normal0[0] * x + t.normal1[0] * y + t.normal2[0] * z) * sign;
  const ny = (t.normal0[1] * x + t.normal1[1] * y + t.normal2[1] * z) * sign;
  const nz = (t.normal0[2] * x + t.normal1[2] * y + t.normal2[2] * z) * sign;
  const len = Math.hypot(nx, ny, nz);
  if (len > 1e-12) {
    output[outOffset] = nx / len;
    output[outOffset + 1] = ny / len;
    output[outOffset + 2] = nz / len;
  } else {
    output[outOffset] = 0;
    output[outOffset + 1] = 1;
    output[outOffset + 2] = 0;
  }
}

function isRigidMesh(mesh: BakedMesh, rigid: ReadonlySet<string>): boolean {
  if (rigid.size === 0) return false;
  if (rigid.has(mesh.materialId)) return true;
  const slots = mesh.slots;
  return !!slots && slots.length > 0 && slots.every((slot) => rigid.has(slot.materialId));
}

/** 网格邻接 CSR（按三角边建，重复边不影响归一化）。 */
function buildNeighbors(vertexCount: number, indices: Uint32Array): { offsets: Uint32Array; neighbors: Int32Array } {
  const degree = new Uint32Array(vertexCount);
  for (let at = 0; at + 2 < indices.length; at += 3) {
    const a = indices[at]!;
    const b = indices[at + 1]!;
    const c = indices[at + 2]!;
    if (a < vertexCount) degree[a] = (degree[a] as number) + 1;
    if (b < vertexCount) degree[b] = (degree[b] as number) + 1;
    if (c < vertexCount) degree[c] = (degree[c] as number) + 1;
    if (a < vertexCount) degree[a] = (degree[a] as number) + 1;
    if (b < vertexCount) degree[b] = (degree[b] as number) + 1;
    if (c < vertexCount) degree[c] = (degree[c] as number) + 1;
  }
  const offsets = new Uint32Array(vertexCount + 1);
  for (let i = 0; i < vertexCount; i++) offsets[i + 1] = (offsets[i] as number) + (degree[i] as number);
  const cursor = Uint32Array.from(offsets.subarray(0, vertexCount));
  const neighbors = new Int32Array(offsets[vertexCount] as number);
  const edge = (u: number, v: number): void => {
    if (u >= vertexCount || v >= vertexCount) return;
    neighbors[cursor[u] as number] = v;
    cursor[u] = (cursor[u] as number) + 1;
  };
  for (let at = 0; at + 2 < indices.length; at += 3) {
    const a = indices[at]!;
    const b = indices[at + 1]!;
    const c = indices[at + 2]!;
    edge(a, b);
    edge(b, a);
    edge(b, c);
    edge(c, b);
    edge(c, a);
    edge(a, c);
  }
  return { offsets, neighbors };
}

interface JointSegment {
  readonly name: string;
  readonly side: -1 | 0 | 1;
  /** 整段骨段都位于身体一侧（四肢长骨）：对侧半空间直接拒绝，不许跨侧分权重。 */
  readonly lateral: boolean;
  readonly head: Point;
  readonly tail: Point;
  readonly role: "body" | "jaw" | "eye";
}

interface FaceSkinContext {
  /** 眼部关节索引（按角色侧 −1=左 / +1=右）。 */
  readonly eyeBySide: { readonly [-1]: number; readonly [1]: number } | null;
  readonly jawIndex: number;
  readonly jawMask: { readonly yTop: number; readonly yFade: number; readonly zBack: number; readonly zFront: number } | null;
  readonly eyeRigidMaterials: ReadonlySet<string>;
  readonly eyeMesh: boolean;
  readonly jawMesh: boolean;
}

function smoothstep(edge0: number, edge1: number, x: number): number {
  const t = Math.max(0, Math.min(1, (x - edge0) / (edge1 - edge0)));
  return t * t * (3 - 2 * t);
}

function meshMaterialIds(mesh: BakedMesh): string[] {
  const ids = new Set<string>();
  if (mesh.materialId) ids.add(mesh.materialId);
  for (const slot of mesh.slots ?? []) ids.add(slot.materialId);
  return [...ids];
}

function computeSkin(
  mesh: BakedMesh,
  positions: Float32Array,
  segments: readonly JointSegment[],
  rig: ResolvedRig,
  rigid: boolean,
  neighborCache: Map<string, { offsets: Uint32Array; neighbors: Int32Array }>,
  cacheKey: string,
  face?: FaceSkinContext,
): { joints: Uint8Array; weights: Float32Array } {
  const vertexCount = positions.length / 3;
  const jointCount = segments.length;
  if (jointCount > 255) {
    throw new SceneBakeError("rig/too-many-joints", `skin 关节数 ${jointCount} 超过单字节 JOINTS_0 上限 255`, { jointCount });
  }
  const outJoints = new Uint8Array(vertexCount * 4);
  const outWeights = new Float32Array(vertexCount * 4);
  if (jointCount === 0 || vertexCount === 0) return { joints: outJoints, weights: outWeights };

  // 眼部网格按材质槽分流：眼白/虹膜/瞳孔/高光随 eyeL/eyeR 刚体转动；
  // 眼线/睫毛等留在头部，由身体权重驱动（否则注视转动时眼线会被一起拖歪）。
  let eyeRigidMask: Uint8Array | null = null;
  if (face?.eyeMesh && face.eyeBySide) {
    const eyes = face.eyeBySide;
    const makeRigid = (): { joints: Uint8Array; weights: Float32Array } => {
      for (let v = 0; v < vertexCount; v++) {
        const side = positions[v * 3]! >= 0 ? 1 : -1;
        const joint = side < 0 ? eyes[-1] : eyes[1];
        if (joint >= 0) {
          outJoints[v * 4] = joint;
          outWeights[v * 4] = 1;
        } else {
          outJoints[v * 4] = 0;
          outWeights[v * 4] = 1;
        }
      }
      return { joints: outJoints, weights: outWeights };
    };
    const slots = mesh.slots ?? [];
    if (slots.length === 0) {
      // 单材质节点（隐式桶在装配层已拆成独立子节点）：按材质整体判定。
      // eyeRigidMaterials 为空 = 声明者要求全部刚体，保持旧行为。
      if (face.eyeRigidMaterials.size === 0 || face.eyeRigidMaterials.has(mesh.materialId)) {
        return makeRigid();
      }
      // 眼线/睫毛等非刚体眼部材质：留在头部，走身体权重（不 return）。
    } else {
      const mask = new Uint8Array(vertexCount);
      for (const slot of slots) {
        if (!face.eyeRigidMaterials.has(slot.materialId)) continue;
        for (const vi of slot.triangles) {
          if (vi < vertexCount) mask[vi] = 1;
        }
      }
      let rigidCount = 0;
      for (let v = 0; v < vertexCount; v++) rigidCount += mask[v] as number;
      if (rigidCount === vertexCount) return makeRigid();
      if (rigidCount > 0) eyeRigidMask = mask;
    }
  }

  if (rigid) {
    for (let v = 0; v < vertexCount; v++) {
      const p: Point = [positions[v * 3]!, positions[v * 3 + 1]!, positions[v * 3 + 2]!];
      let best = -1;
      let bestD = Number.POSITIVE_INFINITY;
      for (let j = 0; j < jointCount; j++) {
        const seg = segments[j]!;
        // 脸部特殊关节不参与刚体距离竞争，否则下颌/眼球骨会抢走靠近头部的金属/饰件。
        if (seg.role !== "body") continue;
        const d = segmentDistanceSq(p, seg.head, seg.tail);
        if (d < bestD) {
          bestD = d;
          best = j;
        }
      }
      outJoints[v * 4] = best >= 0 ? best : 0;
      outWeights[v * 4] = 1;
    }
    return { joints: outJoints, weights: outWeights };
  }

  const joints = jointCount;
  let dense = new Float32Array(vertexCount * joints);
  const half = rig.falloff / 2;
  const jawActive = face !== undefined && face.jawMask !== null && face.jawIndex >= 0 && face.jawMesh;
  for (let v = 0; v < vertexCount; v++) {
    const p: Point = [positions[v * 3]!, positions[v * 3 + 1]!, positions[v * 3 + 2]!];
    let sum = 0;
    for (let j = 0; j < joints; j++) {
      const seg = segments[j]!;
      // 脸部特殊关节不参与身体距离包络：eye 只接手眼材质网格（见上），jaw 由下方掩码写入。
      if (seg.role !== "body") {
        dense[v * joints + j] = 0;
        continue;
      }
      if (seg.lateral && p[0] * seg.side < 0) {
        dense[v * joints + j] = 0;
        continue;
      }
      let d2 = segmentDistanceSq(p, seg.head, seg.tail);
      if (seg.side !== 0) {
        const signed = p[0] * seg.side;
        if (signed < 0) {
          // 对侧半空间软屏障：内收肢体（大腿内侧/靴筒内侧）常贴近中线，
          // 若只在 guard 之外惩罚，guard 内的对侧骨段会分到可观权重，抬一条腿时把另一条腿拖走。
          const cross = -signed;
          d2 += cross * cross * 9;
          const over = cross - rig.sideGuard;
          if (over > 0) d2 += over * over * 16;
        }
      }
      // 距离很小的最近骨段权重远大于次近骨段；关节附近两段等距时自然 50/50 过渡。
      const w = Math.pow(Math.max(d2, 1e-10), -half);
      dense[v * joints + j] = w;
      sum += w;
    }
    if (sum > 0) {
      for (let j = 0; j < joints; j++) dense[v * joints + j] = (dense[v * joints + j] as number) / sum;
    } else {
      dense[v * joints] = 1;
    }
    if (jawActive && face.jawMask) {
      // 下颌掩码：口裂以下（yTop 起向下）且脸前部（zBack→zFront）权重从 1 渐隐到 0；
      // 主体权重保留 (1−w)，因此头骨旋转照常带动下颌（jaw 的父级是 head）。
      const m = face.jawMask;
      const jawW = (1 - smoothstep(m.yTop, m.yTop + m.yFade, p[1])) * smoothstep(m.zBack, m.zFront, p[2]);
      if (jawW > 0) {
        for (let j = 0; j < joints; j++) dense[v * joints + j] = (dense[v * joints + j] as number) * (1 - jawW);
        dense[v * joints + face.jawIndex] = jawW;
      }
    }
  }

  if (rig.smoothIterations > 0 && vertexCount > 1) {
    let neighbors = neighborCache.get(cacheKey);
    if (!neighbors) {
      neighbors = buildNeighbors(vertexCount, mesh.indices);
      neighborCache.set(cacheKey, neighbors);
    }
    const { offsets, neighbors: adjacency } = neighbors;
    for (let pass = 0; pass < rig.smoothIterations; pass++) {
      const next = new Float32Array(vertexCount * joints);
      for (let v = 0; v < vertexCount; v++) {
        const start = offsets[v] as number;
        const end = offsets[v + 1] as number;
        const degree = end - start;
        const base = v * joints;
        if (degree <= 0) {
          for (let j = 0; j < joints; j++) next[base + j] = dense[base + j] as number;
          continue;
        }
        const factor = 0.5 / degree;
        for (let j = 0; j < joints; j++) next[base + j] = (dense[base + j] as number) * 0.5;
        for (let n = start; n < end; n++) {
          const nb = (adjacency[n] as number) * joints;
          for (let j = 0; j < joints; j++) next[base + j] = (next[base + j] as number) + (dense[nb + j] as number) * factor;
        }
      }
      dense = next;
    }
  }

  const maxInfluences = Math.max(1, Math.min(4, rig.maxInfluences));
  const topIdx = new Int32Array(maxInfluences);
  const topW = new Float32Array(maxInfluences);
  for (let v = 0; v < vertexCount; v++) {
    const base = v * joints;
    for (let k = 0; k < maxInfluences; k++) {
      topIdx[k] = -1;
      topW[k] = 0;
    }
    for (let j = 0; j < joints; j++) {
      const w = dense[base + j] as number;
      if (!(w > 0)) continue;
      // 插入排序：保持权重降序，平权时关节序号小的优先（确定性）。
      let pos = maxInfluences;
      for (let k = 0; k < maxInfluences; k++) {
        if (w > (topW[k] as number)) {
          pos = k;
          break;
        }
      }
      if (pos >= maxInfluences) continue;
      for (let k = maxInfluences - 1; k > pos; k--) {
        topW[k] = topW[k - 1] as number;
        topIdx[k] = topIdx[k - 1] as number;
      }
      topW[pos] = w;
      topIdx[pos] = j;
    }
    let sum = 0;
    for (let k = 0; k < maxInfluences; k++) sum += topW[k] as number;
    const outBase = v * 4;
    if (!(sum > 0)) {
      outJoints[outBase] = topIdx[0]! >= 0 ? topIdx[0]! : 0;
      outWeights[outBase] = 1;
      continue;
    }
    for (let k = 0; k < maxInfluences; k++) {
      outJoints[outBase + k] = topIdx[k]! >= 0 ? topIdx[k]! : 0;
      outWeights[outBase + k] = (topW[k] as number) / sum;
    }
  }

  // 眼部网格内部分流（续）：随眼球转动的分区（眼白/虹膜/瞳孔/高光）覆盖为同侧眼骨刚体；
  // 眼线/睫毛分区保留身体权重 —— 注视时虹膜在眼线之下转动，眼线不跟着跑。
  if (eyeRigidMask && face?.eyeBySide) {
    const eyes = face.eyeBySide;
    for (let v = 0; v < vertexCount; v++) {
      if (!(eyeRigidMask[v]! > 0)) continue;
      const side = positions[v * 3]! >= 0 ? 1 : -1;
      const joint = side < 0 ? eyes[-1] : eyes[1];
      const outBase = v * 4;
      outJoints[outBase] = joint >= 0 ? joint : 0;
      outWeights[outBase] = 1;
      for (let k = 1; k < 4; k++) {
        outJoints[outBase + k] = 0;
        outWeights[outBase + k] = 0;
      }
    }
  }

  return { joints: outJoints, weights: outWeights };
}

export function applyRig(asset: BakedAsset, rig: ResolvedRig): BakedAsset {
  if (asset.rig) return asset; // 幂等：已绑定的资产不重复烘
  const offset = asset.normalizationOffset ?? ([0, 0, 0] as const);
  const segments: JointSegment[] = rig.joints.map((joint) => {
    const side: -1 | 0 | 1 = joint.name.endsWith("L") ? -1 : joint.name.endsWith("R") ? 1 : 0;
    const head = add(joint.head, offset);
    const tail = add(joint.tail, offset);
    // 只有整段都在一侧的骨段才做硬性左右隔离；锁骨等从躯干中线出发的骨段仍走软屏障。
    const lateral = side !== 0 && head[0] * side > 0.02 && tail[0] * side > 0.02;
    return { name: joint.name, side, lateral, head, tail, role: joint.role ?? "body" };
  });
  const rigidMaterials = new Set(rig.rigidMaterials);
  const faceDecl = rig.face;
  const eyeMaterials = new Set(faceDecl?.eyeMaterials ?? []);
  const eyeNodes = faceDecl?.eyeNodes ?? [];
  const jawMaterials = new Set(faceDecl?.jawMaterials ?? []);
  const jawNodes = faceDecl?.jawNodes ?? [];
  // 缺省 eyeRigidMaterials = eyeMaterials 全集（全部随眼球转动）。
  const eyeRigidSet = new Set(
    faceDecl ? (faceDecl.eyeRigidMaterials.length > 0 ? faceDecl.eyeRigidMaterials : faceDecl.eyeMaterials) : [],
  );
  const eyeLIndex = rig.joints.findIndex((joint) => joint.role === "eye" && joint.name === "eyeL");
  const eyeRIndex = rig.joints.findIndex((joint) => joint.role === "eye" && joint.name === "eyeR");
  const jawIndex = rig.joints.findIndex((joint) => joint.role === "jaw");
  const eyeBySide = eyeLIndex >= 0 && eyeRIndex >= 0 ? ({ [-1]: eyeLIndex, [1]: eyeRIndex } as const) : null;
  const jawMaskWithOffset = faceDecl?.jawMask
    ? {
        yTop: faceDecl.jawMask.yTop + offset[1],
        yFade: faceDecl.jawMask.yFade,
        zBack: faceDecl.jawMask.zBack + offset[2],
        zFront: faceDecl.jawMask.zFront + offset[2],
      }
    : null;
  const faceSkinBase = faceDecl && (eyeBySide || (jawIndex >= 0 && jawMaskWithOffset))
    ? { eyeBySide, jawIndex, jawMask: jawMaskWithOffset }
    : null;

  const meshes: BakedMesh[] = [];
  const nodes: BakedNode[] = [];
  const neighborCache = new Map<string, { offsets: Uint32Array; neighbors: Int32Array }>();

  for (let nodeIndex = 0; nodeIndex < asset.nodes.length; nodeIndex++) {
    const node = asset.nodes[nodeIndex]!;
    const mesh = asset.meshes[node.meshIndex];
    if (!mesh) {
      nodes.push({ ...node, matrix: [...IDENTITY] });
      continue;
    }
    const transform = makeTransform(node.matrix);
    const vertexCount = mesh.positions.length / 3;
    const positions = new Float32Array(mesh.positions.length);
    const normals = new Float32Array(mesh.normals.length);
    for (let v = 0; v < vertexCount; v++) {
      const at = v * 3;
      const p = transformPosition(transform, mesh.positions[at]!, mesh.positions[at + 1]!, mesh.positions[at + 2]!);
      positions[at] = p[0];
      positions[at + 1] = p[1];
      positions[at + 2] = p[2];
      transformNormal(transform, mesh.normals[at]!, mesh.normals[at + 1]!, mesh.normals[at + 2]!, at, normals);
    }
    const rigid = isRigidMesh(mesh, rigidMaterials);
    let faceSkin: FaceSkinContext | undefined;
    if (faceSkinBase) {
      const materialIds = meshMaterialIds(mesh);
      const allIn = (set: ReadonlySet<string>): boolean => set.size > 0 && materialIds.length > 0 && materialIds.every((id) => set.has(id));
      const nodeMatch = (names: readonly string[]): boolean => names.length > 0
        && names.some((name) => name.endsWith("*")
          ? node.id.startsWith(name.slice(0, -1))
          : (node.id === name || node.id.startsWith(`${name}::`) || node.id.startsWith(`${name}.`)));
      const eyeMesh = faceSkinBase.eyeBySide !== null
        && nodeMatch(eyeNodes)
        && (eyeMaterials.size === 0 || allIn(eyeMaterials));
      const jawMesh = faceSkinBase.jawMask !== null && faceSkinBase.jawIndex >= 0 && (jawNodes.length === 0 || nodeMatch(jawNodes)) && allIn(jawMaterials);
      faceSkin = { ...faceSkinBase, eyeRigidMaterials: eyeRigidSet, eyeMesh, jawMesh };
    }
    const skin = computeSkin(
      mesh,
      positions,
      segments,
      rig,
      rigid,
      neighborCache,
      `${node.meshIndex}:${rigid ? "r" : "s"}:${faceSkin?.eyeMesh ? "e" : faceSkin?.jawMesh ? "j" : "-"}`,
      faceSkin,
    );
    const riggedMorph = mesh.morphTargets
      ? mesh.morphTargets.map((target) => {
          // morph delta 是方向量：只受节点矩阵的线性部分影响（不减平移）。
          const origin = transformPosition(transform, 0, 0, 0);
          const deltas = new Float32Array(target.deltas.length);
          for (let at = 0; at < deltas.length; at += 3) {
            const q = transformPosition(transform, target.deltas[at]!, target.deltas[at + 1]!, target.deltas[at + 2]!);
            deltas[at] = q[0] - origin[0];
            deltas[at + 1] = q[1] - origin[1];
            deltas[at + 2] = q[2] - origin[2];
          }
          return { name: target.name, deltas };
        })
      : undefined;
    const baked: BakedMesh = {
      ...mesh,
      key: `${mesh.key}@rig:${nodeIndex}`,
      positions,
      normals,
      skinJoints: skin.joints,
      skinWeights: skin.weights,
      ...(riggedMorph ? { morphTargets: riggedMorph } : {}),
    };
    meshes.push(baked);
    nodes.push({ ...node, matrix: [...IDENTITY], meshIndex: meshes.length - 1 });
  }

  const bakedJoints: BakedRigJoint[] = rig.joints.map((joint) => ({
    name: joint.name,
    parent: joint.parent,
    position: add(joint.head, offset),
  }));
  const bakedRig: BakedRig = { joints: bakedJoints };

  let uniqueTriangleCount = 0;
  let vertexCount = 0;
  const trianglesByMesh: number[] = [];
  for (const mesh of meshes) {
    const tris = mesh.indices.length / 3;
    trianglesByMesh.push(tris);
    uniqueTriangleCount += tris;
    vertexCount += mesh.positions.length / 3;
  }
  let drawnTriangles = 0;
  for (const node of nodes) drawnTriangles += trianglesByMesh[node.meshIndex] ?? 0;

  const stats: BakedStats = {
    ...asset.stats,
    triangleCount: drawnTriangles,
    uniqueTriangleCount,
    vertexCount,
    meshCount: meshes.length,
    nodeCount: nodes.length,
    skinCount: 1,
    jointCount: bakedJoints.length,
  };

  return { ...asset, meshes, nodes, rig: bakedRig, stats };
}