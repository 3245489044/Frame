/**
 * 实体内核 · 修改器算子（`mirrorSolid` / `arraySolid` / `taperSolid`）。
 *
 * 修改器栈（`MODIFIER_STACK`，产品侧 `finish/modifierStack.ts` 消费）的**几何内核**：
 * 生成（mirror / array）→ 变形（taper）三个算子的唯一实现，纯函数、零 THREE、不改入参，
 * 输出仍为水密 `SolidMesh`（焊接顶点 + 逆时针外法线 + 角点 uv + 逐顶点 sharpTags）。
 *
 * - `mirrorSolid`：关于 x=0 / z=0 平面反射并翻转绕向（(a,b,c) → (a,c,b)，逐角点 uv 同步交换 b/c），
 *   保外法线朝外、体积为正；默认保留原件并合并（`keepOriginal: false` 时只返回镜像件）；
 * - `arraySolid`：沿 `step` 复制 `count − 1` 份后合并（`count = 1` 为恒等，返回入参原引用）；
 * - `taperSolid`：沿 Y 自 AABB 底到顶线性缩放 X / Z（关于 XZ 包围盒中心对称，保水密与绕向）。
 *
 * uv 语义：mirror 交换角点顺序时同步交换对应 uv 角点；array / taper 只平移 / 缩放顶点，
 * 角点 uv 沿用入参（米制重投影由 FinishPass 的 `uvMetric` 阶段负责）。
 */

import { mergeSolidMeshes, solidBounds, transformSolidMesh } from "./mesh.js";
import type { SolidMesh, Vec3 } from "./types.js";

const EPS = 1e-12;

/** 镜像选项。 */
export interface MirrorSolidOptions {
  /** 镜像轴：`"x"` = 关于 x=0 平面（左右镜像）；`"z"` = 关于 z=0 平面（前后镜像）。 */
  readonly axis: "x" | "z";
  /** 是否保留原件并合并（默认 true）；`false` 时只返回镜像件。 */
  readonly keepOriginal?: boolean;
}

/** 阵列选项。 */
export interface ArraySolidOptions {
  /** 份数（含原件），1..64 的整数。 */
  readonly count: number;
  /** 相邻两份的平移步长（米，非零向量）。 */
  readonly step: Vec3;
}

/** 收分 / 放样选项。 */
export interface TaperSolidOptions {
  /** 顶部 X 向缩放（(0, 2]，1 = 不变）。 */
  readonly topScaleX: number;
  /** 顶部 Z 向缩放（缺省 = `topScaleX`）。 */
  readonly topScaleZ?: number;
}

/**
 * 镜像实体：关于 x=0 / z=0 平面反射，翻转绕向保外法线朝外，逐角点 uv 同步交换；
 * 默认「原件 + 镜像件」合并（`mergeSolidMeshes`），`keepOriginal: false` 只出镜像件。
 */
export function mirrorSolid(mesh: SolidMesh, options: MirrorSolidOptions): SolidMesh {
  const axis = options?.axis;
  if (axis !== "x" && axis !== "z") {
    throw new Error(`mirrorSolid: axis 应为 "x" 或 "z"，实际 ${String(axis)}`);
  }
  const positions = mesh.positions.slice();
  for (let i = 0; i + 2 < positions.length; i += 3) {
    if (axis === "x") positions[i] = -(positions[i] as number);
    else positions[i + 2] = -(positions[i + 2] as number);
  }
  const indices = mesh.indices.slice();
  const uvs = mesh.uvs.slice();
  for (let k = 0; k + 2 < indices.length; k += 3) {
    // 反射改变手性：三角形 (a,b,c) → (a,c,b) 恢复外法线朝外
    const b = indices[k + 1] as number;
    const c = indices[k + 2] as number;
    indices[k + 1] = c;
    indices[k + 2] = b;
    // 逐角点 uv 同步交换 b / c
    const ub = (k + 1) * 2;
    const uc = (k + 2) * 2;
    const u0 = uvs[ub] as number;
    const u1 = uvs[ub + 1] as number;
    uvs[ub] = uvs[uc] as number;
    uvs[ub + 1] = uvs[uc + 1] as number;
    uvs[uc] = u0;
    uvs[uc + 1] = u1;
  }
  const mirrored: SolidMesh = {
    positions,
    indices,
    uvs,
    sharpTags: mesh.sharpTags.slice(),
    materialSlot: mesh.materialSlot,
  };
  if (options.keepOriginal === false) return mirrored;
  return mergeSolidMeshes([mesh, mirrored], mesh.materialSlot);
}

/** 阵列实体：沿 `step` 复制 `count − 1` 份后合并；`count = 1` 为恒等（返回入参）。 */
export function arraySolid(mesh: SolidMesh, options: ArraySolidOptions): SolidMesh {
  const count = options?.count;
  if (!Number.isInteger(count) || (count as number) < 1 || (count as number) > 64) {
    throw new Error(`arraySolid: count 应为 1..64 的整数，实际 ${String(count)}`);
  }
  const step = options?.step;
  if (!Array.isArray(step) || step.length !== 3 || step.some((v) => !Number.isFinite(v))) {
    throw new Error("arraySolid: step 应为 3 元有限数向量");
  }
  if (Math.hypot(step[0] as number, step[1] as number, step[2] as number) <= EPS) {
    throw new Error("arraySolid: step 不得为零向量");
  }
  const n = count as number;
  if (n === 1) return mesh;
  const parts: SolidMesh[] = [mesh];
  for (let k = 1; k < n; k++) {
    parts.push(
      transformSolidMesh(mesh, {
        translate: [(step[0] as number) * k, (step[1] as number) * k, (step[2] as number) * k],
      }),
    );
  }
  return mergeSolidMeshes(parts, mesh.materialSlot);
}

/** 收分 / 放样实体：沿 Y 自 AABB 底到顶线性缩放 X / Z（关于 XZ 包围盒中心对称）。 */
export function taperSolid(mesh: SolidMesh, options: TaperSolidOptions): SolidMesh {
  const sx = options?.topScaleX;
  const sz = options?.topScaleZ ?? sx;
  const ok = (v: unknown): v is number => Number.isFinite(v) && (v as number) > 0 && (v as number) <= 2;
  if (!ok(sx) || !ok(sz)) {
    throw new Error(`taperSolid: topScale 应为 (0, 2] 内的有限数，实际 x=${String(sx)} z=${String(sz)}`);
  }
  const b = solidBounds(mesh);
  const y0 = b.min[1];
  const y1 = b.max[1];
  const h = y1 - y0;
  const cx = (b.min[0] + b.max[0]) / 2;
  const cz = (b.min[2] + b.max[2]) / 2;
  const positions = mesh.positions.slice();
  for (let i = 0; i + 2 < positions.length; i += 3) {
    const t = h > EPS ? Math.min(1, Math.max(0, ((positions[i + 1] as number) - y0) / h)) : 0;
    const fx = 1 + (sx - 1) * t;
    const fz = 1 + (sz - 1) * t;
    positions[i] = cx + ((positions[i] as number) - cx) * fx;
    positions[i + 2] = cz + ((positions[i + 2] as number) - cz) * fz;
  }
  return {
    positions,
    indices: mesh.indices.slice(),
    uvs: mesh.uvs.slice(),
    sharpTags: mesh.sharpTags.slice(),
    materialSlot: mesh.materialSlot,
  };
}