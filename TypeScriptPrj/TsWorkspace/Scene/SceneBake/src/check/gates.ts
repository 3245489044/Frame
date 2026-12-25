/**
 * 门禁：预算 / 自包含 / 计划一致性 / 碰撞互穿 / 锚点可达 / 预览覆盖 / 基线漂移。
 *
 * 原则：
 * - 读的是**产品文件**（ParsedGlb）与**计划**，不是构建期内存状态；
 * - error 阻断交付（verdict=fail），warning 只记账；
 * - 每条 issue 都带稳定 code，便于 Agent 与 CI 按 code 分流。
 */

import type { ScenePlan } from "scene-framework";
import { analyzeGeometry, QUALITY_GATE, resolveSurface, validateGenericMaterial, type SurfaceChannelsDecl, type SurfaceResolveDecl } from "scene-framework";
import { readRingSampling } from "../bake/params/readers/index.js";
import type { GltfMaterial, ParsedGlb } from "../glb/parse.js";
import type { ResolvedBudget } from "../recipe/budget.js";
import type { SilhouetteTargets } from "../recipe/skeleton.js";
import type { PreviewSnapshot } from "./diff.js";
import { comparePreviews } from "./diff.js";
import { bandDeltas, buildModel, groundCut, toProfile } from "./silhouette.js";
import { projectCoverage } from "./silhouetteRaster.js";

export type GateSeverity = "error" | "warning";

export interface GateIssue {
  readonly code: string;
  readonly severity: GateSeverity;
  readonly message: string;
  readonly detail?: unknown;
}

export interface PreviewSummary {
  readonly view: string;
  readonly coverage: number;
  readonly bbox: readonly [number, number, number, number];
  /** 平均深度；null = 该出图路径不回读深度（离屏 PBR 走这条），不是 0。 */
  readonly meanDepth: number | null;
  readonly hash: string;
}

export interface GateInput {
  readonly budget: ResolvedBudget;
  readonly plan: ScenePlan;
  readonly parsed: ParsedGlb;
  readonly fileBytes: number;
  /** 配方 scope；prop 才判归一化 / footprint / 碰撞包含。 */
  readonly scope?: string;
  readonly preview?: { readonly snapshot: PreviewSnapshot; readonly summary: readonly PreviewSummary[] };
  readonly golden?: PreviewSnapshot;
  /** 上游诊断（plan 阶段）已经判定的错误，原样升级为门禁 error。 */
  readonly upstreamErrors?: readonly GateIssue[];
  /**
   * 剪影目标（配方 `skeleton.silhouette`）：给出则按函数模型逐段比对宽度。
   * 不给就跳过——门禁不猜目标，「没有参考」与「参考达标」是两件事。
   */
  readonly silhouette?: SilhouetteTargets;
}

export interface GateReport {
  readonly verdict: "pass" | "warn" | "fail";
  readonly issues: readonly GateIssue[];
  readonly data: Record<string, unknown>;
}

function aabbSize(min: readonly number[], max: readonly number[]): [number, number, number] {
  return [max[0] - min[0], max[1] - min[1], max[2] - min[2]];
}

function overlapVolume(
  aMin: readonly number[],
  aMax: readonly number[],
  bMin: readonly number[],
  bMax: readonly number[],
): number {
  const dx = Math.min(aMax[0], bMax[0]) - Math.max(aMin[0], bMin[0]);
  const dy = Math.min(aMax[1], bMax[1]) - Math.max(aMin[1], bMin[1]);
  const dz = Math.min(aMax[2], bMax[2]) - Math.max(aMin[2], bMin[2]);
  if (dx <= 0 || dy <= 0 || dz <= 0) return 0;
  return dx * dy * dz;
}

/** 从材质 extras 提取回写的表面声明；旧文件无 surface 段时返回 null。 */
function surfaceOf(material: GltfMaterial): Record<string, unknown> | null {
  const surface = material.extras?.["surface"];
  return surface && typeof surface === "object" ? (surface as Record<string, unknown>) : null;
}

/** 贴图声明契约：回写到 GLB extras 的 surface 描述符必须结构合法且可重新解析。 */
function checkSurfaceContract(parsed: ParsedGlb): {
  declared: number;
  invalid: readonly { material: string; codes: readonly string[]; resolve?: string }[];
  channels: readonly { material: string; channels: Required<SurfaceChannelsDecl> }[];
} {
  const invalid: { material: string; codes: readonly string[]; resolve?: string }[] = [];
  const channels: { material: string; channels: Required<SurfaceChannelsDecl> }[] = [];
  let declared = 0;

  for (const material of parsed.doc.materials ?? []) {
    const surface = surfaceOf(material);
    if (!surface) continue;
    declared++;
    const name = material.name ?? "material";
    const mode = (surface["mode"] as string) ?? "preset";

    if (mode === "generic") {
      const diagnostics = validateGenericMaterial(
        surface["generic"] as Parameters<typeof validateGenericMaterial>[0],
      );
      if (diagnostics.length > 0) {
        invalid.push({ material: name, codes: diagnostics });
        continue;
      }
    }

    const resolveResult = resolveSurface({
      mode: mode as SurfaceResolveDecl["mode"],
      preset: surface["preset"] as SurfaceResolveDecl["preset"],
      params: surface["params"] as SurfaceResolveDecl["params"],
      layers: surface["layers"] as SurfaceResolveDecl["layers"],
      generic: surface["generic"] as SurfaceResolveDecl["generic"],
    });
    if (!resolveResult.ok) {
      invalid.push({ material: name, codes: [], resolve: resolveResult.code ?? "surface/resolve-failed" });
      continue;
    }

    const rawChannels = surface["channels"] as Partial<SurfaceChannelsDecl> | undefined;
    channels.push({
      material: name,
      channels: {
        albedo: rawChannels?.albedo ?? true,
        normal: rawChannels?.normal ?? true,
        orm: rawChannels?.orm ?? true,
        depth: rawChannels?.depth ?? false,
      },
    });
  }

  return { declared, invalid, channels };
}

function pointInside(min: readonly number[], max: readonly number[], p: readonly number[]): boolean {
  return p[0] > min[0] && p[0] < max[0] && p[1] > min[1] && p[1] < max[1] && p[2] > min[2] && p[2] < max[2];
}

/** 解析产品的世界包围盒：逐 node 的顶点乘世界矩阵。 */
function worldBoundsOf(parsed: ParsedGlb): { min: [number, number, number]; max: [number, number, number] } {
  const min: [number, number, number] = [Infinity, Infinity, Infinity];
  const max: [number, number, number] = [-Infinity, -Infinity, -Infinity];
  for (const node of parsed.nodes) {
    if (node.meshIndex === undefined) continue;
    const mesh = parsed.meshes[node.meshIndex];
    if (!mesh) continue;
    const m = node.matrix;
    const { positions } = mesh;
    for (let i = 0; i < positions.length; i += 3) {
      const x = positions[i]!;
      const y = positions[i + 1]!;
      const z = positions[i + 2]!;
      const wx = m[0]! * x + m[4]! * y + m[8]! * z + m[12]!;
      const wy = m[1]! * x + m[5]! * y + m[9]! * z + m[13]!;
      const wz = m[2]! * x + m[6]! * y + m[10]! * z + m[14]!;
      if (wx < min[0]) min[0] = wx;
      if (wy < min[1]) min[1] = wy;
      if (wz < min[2]) min[2] = wz;
      if (wx > max[0]) max[0] = wx;
      if (wy > max[1]) max[1] = wy;
      if (wz > max[2]) max[2] = wz;
    }
  }
  return { min, max };
}

/** UV 零面积三角占比：贴图为空白时下游无法区分“没 UV”和“UV 全塌了”。 */
function uvDegenerateRatio(parsed: ParsedGlb): { missing: number; degenerate: number; total: number } {
  let missing = 0;
  let degenerate = 0;
  let total = 0;
  for (const mesh of parsed.meshes) {
    if (!mesh.uvs) {
      missing++;
      continue;
    }
    const { uvs, indices } = mesh;
    for (let i = 0; i < indices.length; i += 3) {
      const a = indices[i]! * 2;
      const b = indices[i + 1]! * 2;
      const c = indices[i + 2]! * 2;
      const area =
        Math.abs(
          (uvs[b]! - uvs[a]!) * (uvs[c + 1]! - uvs[a + 1]!) -
            (uvs[c]! - uvs[a]!) * (uvs[b + 1]! - uvs[a + 1]!),
        ) / 2;
      total++;
      if (area < 1e-8) degenerate++;
    }
  }
  return { missing, degenerate, total };
}

/** 绕序与顶点法线反向的三角占全部三角的比例（在网格自身空间里算，不需求逆矩阵）。 */
function windingMismatchRatio(parsed: ParsedGlb): { ratio: number; worst: string; worstRatio: number } {
  let total = 0;
  let bad = 0;
  let worst = "";
  let worstRatio = 0;
  // 网格本身没有名字，名字挂在引用它的节点上。
  const nameOfMesh = new Map<number, string>();
  for (const node of parsed.nodes) {
    if (node.meshIndex === undefined || nameOfMesh.has(node.meshIndex)) continue;
    nameOfMesh.set(node.meshIndex, node.name);
  }
  for (let meshIndex = 0; meshIndex < parsed.meshes.length; meshIndex++) {
    const mesh = parsed.meshes[meshIndex]!;
    const name = nameOfMesh.get(meshIndex) ?? `mesh#${meshIndex}`;
    const { positions, normals, indices } = mesh;
    if (!normals || normals.length !== positions.length) continue;
    let meshBad = 0;
    let meshTotal = 0;
    for (let i = 0; i < indices.length; i += 3) {
      const a = indices[i]!;
      const b = indices[i + 1]!;
      const c = indices[i + 2]!;
      const ax = positions[a * 3]!;
      const ay = positions[a * 3 + 1]!;
      const az = positions[a * 3 + 2]!;
      const ux = positions[b * 3]! - ax;
      const uy = positions[b * 3 + 1]! - ay;
      const uz = positions[b * 3 + 2]! - az;
      const vx = positions[c * 3]! - ax;
      const vy = positions[c * 3 + 1]! - ay;
      const vz = positions[c * 3 + 2]! - az;
      const fx = uy * vz - uz * vy;
      const fy = uz * vx - ux * vz;
      const fz = ux * vy - uy * vx;
      if (Math.hypot(fx, fy, fz) < 1e-12) continue;
      const nx = normals[a * 3]! + normals[b * 3]! + normals[c * 3]!;
      const ny = normals[a * 3 + 1]! + normals[b * 3 + 1]! + normals[c * 3 + 1]!;
      const nz = normals[a * 3 + 2]! + normals[b * 3 + 2]! + normals[c * 3 + 2]!;
      const dot = fx * nx + fy * ny + fz * nz;
      const scale = Math.hypot(fx, fy, fz) * Math.hypot(nx, ny, nz);
      if (!(scale > 1e-12)) continue;
      meshTotal++;
      // 归一化后判方向：纯数值噪声（极细长三角）不算错。
      if (dot / scale < -0.5) meshBad++;
    }
    total += meshTotal;
    bad += meshBad;
    const ratio = meshTotal > 0 ? meshBad / meshTotal : 0;
    if (ratio > worstRatio) {
      worstRatio = ratio;
      worst = name;
    }
  }
  return { ratio: total > 0 ? bad / total : 0, worst, worstRatio };
}

export function runGates(input: GateInput): GateReport {
  const { budget, plan, parsed, fileBytes, preview, golden } = input;
  const issues: GateIssue[] = [...(input.upstreamErrors ?? [])];

  // ① 自包含（Q2）
  if (parsed.hasExternalUri) {
    issues.push({
      code: "check/external-uri",
      severity: "error",
      message: "GLB 引用了外部 uri（buffer/image），违反「一个模型一个自包含文件」",
    });
  }

  // ② 计划一致性：文件里的对象节点数必须等于计划对象数。
  // 分桶发射（solidSet）会把一个对象拆成 N 个材质桶 → 节点数多于对象数，
  // 因此按「对象身份」去重计数，而不是按节点条数。
  // 身份键 = 计划对象 `key`（GLB 节点 name 即该 key，格式 `nodeId::declId/model#placementId`）：
  // 它在 (node × placement) 维度唯一，能区分同一零件的多个落点；kind|id|loc 只描述零件种类，
  // 多实例复用会被压成同一身份，与 plan.objects 无法一一对应。
  const objectNodes = parsed.nodes.filter((node) => {
    const kind = node.extras["kind"];
    // 关节 / 骨架根不是计划对象：它们是 rig 的影子节点，不计入对象身份对账。
    return kind !== "anchor" && kind !== "root" && kind !== "joint" && kind !== "rigRoot";
  });

  // 计划侧身份键自检：计划对象 key 必须在 (node × placement) 维度唯一，重复即装配身份退化。
  const planKeys = plan.objects.map((object) => object.key);
  const planKeySet = new Set(planKeys);
  if (planKeySet.size !== planKeys.length) {
    const duplicates = [...new Set(planKeys.filter((key, index) => planKeys.indexOf(key) !== index))];
    issues.push({
      code: "check/plan-key-duplicate",
      severity: "error",
      message: `计划对象身份键重复 ${planKeys.length - planKeySet.size} 个（同件多节点 / 多落点身份被压重）`,
      detail: { planned: planKeys.length, unique: planKeySet.size, duplicates },
    });
  }

  // 材质分桶会把同一计划对象拆成多节点：首桶沿用对象 key，额外桶追加 `#<bucketId>`
  // （assemble.ts:447），额外桶在 extras.part 登记材质桶 id。身份归一对账时，
  // 只把带 extras.part 的分桶节点剥掉 `#` 后缀认回原对象；落点实例节点的 `#序号`
  // 是 plan 侧合法对象身份，原样保留，不能一并归一。
  const normalizeIdentity = (node: (typeof objectNodes)[number]): string =>
    node.extras["part"] != null ? (node.name.split("#")[0] as string) : node.name;
  const objectIdentities = new Set(objectNodes.map((node) => normalizeIdentity(node)));
  const missingInFile = planKeys.filter((key) => !objectIdentities.has(key));
  const extraInFile = [...objectIdentities].filter((key) => !planKeySet.has(key));
  if (objectIdentities.size !== plan.objects.length) {
    issues.push({
      code: "check/node-count-mismatch",
      severity: "error",
      message: `GLB 对象数 ${objectIdentities.size} 与计划对象数 ${plan.objects.length} 不一致`,
      detail: {
        fileNodes: objectIdentities.size,
        fileNodeEntries: objectNodes.length,
        planned: plan.objects.length,
        missingInFile: missingInFile.length,
        extraInFile: extraInFile.length,
      },
    });
  }

  // ③ 预算：三角数按「实际绘制量」判（实例化资产里唯一网格数与绘制量不同）。
  if (parsed.drawnTriangleCount > budget.maxTriangles) {
    issues.push({
      code: "check/budget-triangles",
      severity: "error",
      message: `绘制三角数 ${parsed.drawnTriangleCount} 超过预算 ${budget.maxTriangles}`,
      detail: {
        actual: parsed.drawnTriangleCount,
        unique: parsed.triangleCount,
        budget: budget.maxTriangles,
      },
    });
  }
  if (parsed.meshes.length > budget.maxMeshes) {
    issues.push({
      code: "check/budget-meshes",
      severity: "error",
      message: `网格数 ${parsed.meshes.length} 超过预算 ${budget.maxMeshes}`,
      detail: { actual: parsed.meshes.length, budget: budget.maxMeshes },
    });
  }
  if (fileBytes > budget.maxFileBytes) {
    issues.push({
      code: "check/budget-file-size",
      severity: "error",
      message: `文件体积 ${fileBytes} 字节超过预算 ${budget.maxFileBytes}`,
      detail: { actual: fileBytes, budget: budget.maxFileBytes },
    });
  }

  const textureMax = (parsed.doc.materials ?? []).reduce((max, material) => {
    const extras = (material as { extras?: { textureSize?: number } }).extras;
    const size = extras?.textureSize ?? 0;
    return size > max ? size : max;
  }, 0);
  if (textureMax > budget.maxTextureSize) {
    issues.push({
      code: "check/budget-texture-size",
      severity: "error",
      message: `贴图边长 ${textureMax} 超过预算 ${budget.maxTextureSize}`,
      detail: { actual: textureMax, budget: budget.maxTextureSize },
    });
  }

  // ③b 朝向自洽：glTF 规定正面绕序为逆时针、顶点法线朝外，两者必须同向。
  // 不同向时预览器（|N·L| + 无剔除）完全看不出来，但引擎里开了背面剔除就会整件消失、
  // 法线朝里还会把 PBR 光照整个反掉。这条曾经真实发生过（椭球类件几乎 100% 反向）。
  {
    const mismatch = windingMismatchRatio(parsed);
    if (mismatch.worstRatio > 0.25) {
      issues.push({
        code: "check/winding-normal",
        severity: "error",
        message: `绕序与顶点法线反向的三角占比 ${(mismatch.worstRatio * 100).toFixed(1)}%（${mismatch.worst}），引擎开启背面剔除会露内壁`,
        detail: { overall: mismatch.ratio, worst: mismatch.worst, worstRatio: mismatch.worstRatio },
      });
    } else if (mismatch.worstRatio > 0.05) {
      issues.push({
        code: "check/winding-normal",
        severity: "warning",
        message: `网格 ${mismatch.worst} 有 ${(mismatch.worstRatio * 100).toFixed(1)}% 三角的绕序与法线反向`,
        detail: { overall: mismatch.ratio, worst: mismatch.worst, worstRatio: mismatch.worstRatio },
      });
    }
  }

  // ④ 资产契约（prop）：归一化 / footprint 与几何一致 / 碰撞包含几何 / UV 可用。
  if (input.scope === "prop") {
    if (!parsed.footprint) {
      issues.push({
        code: "check/asset-footprint-missing",
        severity: "error",
        message: "prop 产品缺少 scenes[0].extras.footprint（运行时无法直接落点与判碰撞）",
      });
    } else {
      const { footprint } = parsed;
      if (Math.abs(footprint.min[1]) > 0.002) {
        issues.push({
          code: "check/asset-normalized",
          severity: "error",
          message: `资产未落在 y=0 地面：footprint.min.y=${footprint.min[1]}`,
          detail: { minY: footprint.min[1] },
        });
      }
      const centerX = (footprint.min[0] + footprint.max[0]) / 2;
      const centerZ = (footprint.min[2] + footprint.max[2]) / 2;
      if (Math.abs(centerX) > 0.01 || Math.abs(centerZ) > 0.01) {
        issues.push({
          code: "check/asset-normalized",
          severity: "error",
          message: `资产 XZ 未居中：center=(${centerX}, ${centerZ})`,
          detail: { centerX, centerZ },
        });
      }

      const world = worldBoundsOf(parsed);
      const drift = Math.max(
        ...world.min.map((value, index) => Math.abs(value - footprint.min[index]!)),
        ...world.max.map((value, index) => Math.abs(value - footprint.max[index]!)),
      );
      if (!(drift <= 0.02)) {
        issues.push({
          code: "check/asset-footprint-drift",
          severity: "error",
          message: `footprint 与几何世界包围盒不一致（最大偏差 ${drift.toFixed(4)}m）`,
          detail: { drift, footprint: footprint.min.concat(footprint.max), world: world.min.concat(world.max) },
        });
      }
    }

    if (parsed.colliders.length === 0) {
      issues.push({
        code: "check/asset-collider-missing",
        severity: "error",
        message: "prop 产品没有任何碰撞体（footprint 应至少推导出一个）",
      });
    } else {
      const union = parsed.colliders.reduce<{ min: [number, number, number]; max: [number, number, number] }>(
        (acc, collider) => ({
          min: [
            Math.min(acc.min[0], collider.min[0]!),
            Math.min(acc.min[1], collider.min[1]!),
            Math.min(acc.min[2], collider.min[2]!),
          ],
          max: [
            Math.max(acc.max[0], collider.max[0]!),
            Math.max(acc.max[1], collider.max[1]!),
            Math.max(acc.max[2], collider.max[2]!),
          ],
        }),
        { min: [Infinity, Infinity, Infinity] as [number, number, number], max: [-Infinity, -Infinity, -Infinity] as [number, number, number] },
      );
      const world = worldBoundsOf(parsed);
      const gap = Math.max(
        ...world.min.map((value, index) => value - union.min[index]!),
        ...world.max.map((value, index) => union.max[index]! - value),
      );
      if (!(gap <= 0.02)) {
        issues.push({
          code: "check/collider-contains-geometry",
          severity: "error",
          message: `碰撞体未覆盖整模几何（最大缺口 ${gap.toFixed(3)}m）`,
          detail: { gap, collider: union.min.concat(union.max), world: world.min.concat(world.max) },
        });
      }
    }

    const uv = uvDegenerateRatio(parsed);
    if (uv.missing > 0) {
      issues.push({
        code: "check/uv-missing",
        severity: "error",
        message: `${uv.missing} 个网格缺少 TEXCOORD_0`,
        detail: { missing: uv.missing },
      });
    } else if (uv.total > 0 && uv.degenerate / uv.total > 0.05) {
      // 挤出件（瓦楞/型材）的端盖与侧壁在平面投影下必然有零面积三角；程序化模式下
      // 不产贴图，UV 只供下游按预设重绘图案，端盖退化不改变观感。按 solidSet 降级。
      const fused = plan.objects.some((object) => object.kind === "solidSet");
      issues.push({
        code: "check/uv-degenerate",
        severity: fused ? "warning" : "error",
        message: `${uv.degenerate}/${uv.total} 个三角形 UV 面积为零`,
        detail: { degenerate: uv.degenerate, total: uv.total, fusedComposite: fused },
      });
    }
  }

  // ⑤ 几何质量：退化三角 / 非流形边 / 重复三角 / 孤立顶点 / UV 拉伸。
  // 逐网格分析后汇总；error 级（退化、非流形）阻断交付，warning 级（重复、孤立、拉伸）记账。
  let degenerateTriangles = 0;
  let nonManifoldEdges = 0;
  let duplicateTriangles = 0;
  let isolatedVertices = 0;
  let uvStretchedTriangles = 0;
  let uvStretchSamples = 0;
  let uvStretchSum = 0;
  let hardEdges = 0;
  let hardEdgeUnsplit = 0;
  let hardEdgeChecked = 0;

  for (const mesh of parsed.meshes) {
    const report = analyzeGeometry({
      positions: mesh.positions,
      normals: mesh.normals,
      uvs: mesh.uvs,
      indices: mesh.indices,
    });
    degenerateTriangles += report.degenerateTriangles;
    nonManifoldEdges += report.nonManifoldEdges;
    duplicateTriangles += report.duplicateTriangles;
    isolatedVertices += report.isolatedVertices;
    uvStretchedTriangles += report.uvStretchedTriangles;
    hardEdges += report.hardEdges;
    if (report.hardEdgeUnsplit !== null) {
      hardEdgeChecked += 1;
      hardEdgeUnsplit += report.hardEdgeUnsplit;
    }
    if (report.uvStretchAverage !== null) {
      uvStretchSamples += report.triangleCount;
      uvStretchSum += (report.uvStretchAverage ?? 1) * report.triangleCount;
    }
  }

  if (degenerateTriangles > 0) {
    issues.push({
      code: "check/geom-degenerate",
      severity: "error",
      message: `存在 ${degenerateTriangles} 个退化三角（零面积 / 三点共线）`,
      detail: { degenerateTriangles },
    });
  }
  if (nonManifoldEdges > 0) {
    // `solidSet` 把多个实体按材质桶合并成一体绘制：贴合面/共边处必然出现
    // >2 三角共享的边，这是「合并」的固有结果而不是几何坏了。旧件把每个盒
    // 各留一个网格，因此同一门禁对旧件是逐网格判定。合并口径下降级为警告。
    const fused = plan.objects.some((object) => object.kind === "solidSet");
    issues.push({
      code: "check/geom-non-manifold",
      severity: fused ? "warning" : "error",
      message: `存在 ${nonManifoldEdges} 条非流形边（被 >2 个三角形共享）`,
      detail: { nonManifoldEdges, fusedComposite: fused },
    });
  }
  if (duplicateTriangles > 0) {
    issues.push({
      code: "check/geom-duplicate",
      severity: "warning",
      message: `存在 ${duplicateTriangles} 组重复三角形`,
      detail: { duplicateTriangles },
    });
  }
  if (isolatedVertices > 0) {
    issues.push({
      code: "check/geom-isolated-vertex",
      severity: "warning",
      message: `存在 ${isolatedVertices} 个未被引用的孤立顶点`,
      detail: { isolatedVertices },
    });
  }
  if (uvStretchedTriangles > 0 && parsed.images > 0) {
    // 无内嵌贴图的产品只是“携带 UV 供下游换材质”，此刻没有 sampler 采样它；
    // 把它记成 warning 会让所有程序化资产永远停在 warn，反而失去门禁信号。
    issues.push({
      code: "check/geom-uv-stretch",
      severity: "warning",
      message: `${uvStretchedTriangles} 个三角形 UV 拉伸超出可接受比例`,
      detail: { uvStretchedTriangles, averageStretch: uvStretchSamples > 0 ? uvStretchSum / uvStretchSamples : null },
    });
  }
  if (hardEdgeUnsplit > 0) {
    // B0-3：硬边两侧法线未拆分（光滑着色跨过硬边）。`ops.normals` / `ops.subdiv` 会按硬边切光滑组；
    // 记 warning 进报告与 catalog 统计，件级门禁 `geo.hardedge_sanity` 在 gate_batch 里按 `hardEdgeUnsplit === 0` 判。
    issues.push({
      code: "check/hardedge-unsplit",
      severity: "warning",
      message: `${hardEdgeUnsplit} 条硬边（二面角 ≥ ${QUALITY_GATE.hardEdgeDegrees}°）两侧法线未拆分（光滑着色跨过硬边）`,
      detail: { hardEdgeUnsplit, hardEdges },
    });
  }

  // ⑥ 环向采样充足性：取点表只能重排顶点，**表示不了**比顶点更密的特征。
  // 判据只看参数域（段数 / 褶数），不需要读网格：每褶周期少于 4 个顶点时，峰与谷不可能同时
  // 落在顶点上，波形被削平并产生拍频（同一组参数在粗段数上读成「有的褶深、有的褶浅」）。
  // 注意这条与「疏密是否均匀」是两件事——均匀由 `ringSpacing:"chord"` 直接解，不看段数。
  const MIN_SAMPLES_PER_PERIOD = 4;
  let ringUndersampled = 0;
  const ringSamples: unknown[] = [];
  for (const object of plan.objects) {
    const ring = readRingSampling(object.kind, object.params);
    if (ring === undefined || ring.periodCount < 1) continue;
    const perPeriod = ring.segments / ring.periodCount;
    if (perPeriod >= MIN_SAMPLES_PER_PERIOD) continue;
    ringUndersampled++;
    if (ringSamples.length < 8) {
      ringSamples.push({
        key: object.key,
        kind: object.kind,
        segments: ring.segments,
        periodCount: ring.periodCount,
        perPeriod: Number(perPeriod.toFixed(2)),
        suggestedSegments: Math.min(ring.maxSegments, ring.periodCount * MIN_SAMPLES_PER_PERIOD),
      });
    }
  }
  if (ringUndersampled > 0) {
    issues.push({
      code: "check/ring-undersampled",
      severity: "warning",
      message: `${ringUndersampled} 件的环向特征每周期顶点数不足 ${MIN_SAMPLES_PER_PERIOD}（褶的峰谷落不到顶点上，波形会被削平/拍频）`,
      detail: { undersampled: ringUndersampled, samples: ringSamples },
    });
  }

  // ⑦ 碰撞体：退化与互穿
  const colliders = plan.colliders;
  let degenerate = 0;
  for (const collider of colliders) {
    const size = aabbSize(
      [collider.min.x, collider.min.y, collider.min.z],
      [collider.max.x, collider.max.y, collider.max.z],
    );
    if (size[0] < 0 || size[1] < 0 || size[2] < 0) degenerate++;
  }
  if (degenerate > 0) {
    issues.push({
      code: "check/collider-degenerate",
      severity: "error",
      message: `${degenerate} 个碰撞体 AABB 退化（max < min）`,
      detail: { degenerate },
    });
  }

  let overlaps = 0;
  const overlapSamples: unknown[] = [];
  for (let i = 0; i < colliders.length; i++) {
    for (let j = i + 1; j < colliders.length; j++) {
      const a = colliders[i];
      const b = colliders[j];
      const aMin = [a.min.x, a.min.y, a.min.z];
      const aMax = [a.max.x, a.max.y, a.max.z];
      const bMin = [b.min.x, b.min.y, b.min.z];
      const bMax = [b.max.x, b.max.y, b.max.z];
      const overlap = overlapVolume(aMin, aMax, bMin, bMax);
      if (overlap <= 0) continue;
      const aSize = aabbSize(aMin, aMax).reduce((x, y) => x * Math.max(y, 1e-6), 1);
      const bSize = aabbSize(bMin, bMax).reduce((x, y) => x * Math.max(y, 1e-6), 1);
      const ratio = overlap / Math.min(aSize, bSize);
      if (ratio > 0.05) {
        overlaps++;
        if (overlapSamples.length < 8) {
          overlapSamples.push({ a: a.nodeId, b: b.nodeId, ratio: Number(ratio.toFixed(3)) });
        }
      }
    }
  }
  if (overlaps > 0) {
    issues.push({
      code: "check/collider-overlap",
      severity: "warning",
      message: `${overlaps} 对碰撞体互穿超过 5% 体积`,
      detail: { overlaps, samples: overlapSamples },
    });
  }

  // ⑥ 锚点可达（直线采样，先按 warning）
  //
  // 语义收窄到「相邻同 id 锚点之间」：这才是可判的对偶关系（同一排/同一列的相邻件）。
  // 任意两点连线的判据没有意义——一排箱子首尾相连时，中间的箱子必然挡住跨越它的直线，
  // 那是布局常态而不是缺陷。两个必要保留同样成立：
  //   ① 锚点长在自身碰撞体里，端点所属的碰撞体不参与判定；
  //   ② 采样取开区间中段，避开端点自身的内部。
  const anchors = plan.anchors;
  let blocked = 0;
  const blockedPairs: string[] = [];
  for (let index = 1; index < anchors.length; index++) {
    const previous = anchors[index - 1];
    const target = anchors[index];
    if (previous.id !== target.id) continue;

    const originPoint = [previous.position.x, previous.position.y, previous.position.z];
    const targetPoint = [target.position.x, target.position.y, target.position.z];
    let hit = false;
    for (let step = 2; step <= 30 && !hit; step++) {
      const t = step / 32;
      const p = [
        originPoint[0] + (targetPoint[0] - originPoint[0]) * t,
        originPoint[1] + (targetPoint[1] - originPoint[1]) * t,
        originPoint[2] + (targetPoint[2] - originPoint[2]) * t,
      ];
      for (const collider of colliders) {
        const min = [collider.min.x, collider.min.y, collider.min.z];
        const max = [collider.max.x, collider.max.y, collider.max.z];
        if (pointInside(min, max, originPoint) || pointInside(min, max, targetPoint)) continue;
        if (pointInside(min, max, p)) {
          hit = true;
          break;
        }
      }
    }
    if (hit) {
      blocked++;
      if (blockedPairs.length < 6) blockedPairs.push(`${previous.key} → ${target.key}`);
    }
  }
  if (blocked > 0) {
    issues.push({
      code: "check/anchor-blocked",
      severity: "warning",
      message: `${blocked} 组相邻锚点之间被碰撞体遮挡（直线采样）`,
      detail: { blocked, pairs: blockedPairs },
    });
  }

  // ⑦ 预览覆盖
  if (preview) {
    for (const item of preview.summary) {
      if (item.coverage <= 0) {
        issues.push({
          code: "check/preview-empty",
          severity: "error",
          message: `视图 ${item.view} 全空（取景失败或没有几何）`,
          detail: { view: item.view },
        });
        continue;
      }
      // 覆盖率在这里是「画面被占满的程度」，不是「面积占比」：
      // 细长件（梯子、桅杆、龙门吊支腿）面积占比天然只有几个百分点，用面积判定会把合法形状判成缺陷。
      // 取景是否贴合物件由归一化包围盒的最大跨度衡量（相机构图正常时该值≈1/画面边距）。
      const fill = Math.max(item.bbox[2], item.bbox[3]);
      if (fill > 0 && fill < budget.preview.minCoverage) {
        issues.push({
          code: "check/preview-coverage",
          severity: "warning",
          message: `视图 ${item.view} 物件只占画面 ${(fill * 100).toFixed(1)}%（低于 ${(budget.preview.minCoverage * 100).toFixed(1)}%），取景没贴合物件`,
          detail: { view: item.view, fill, coverage: item.coverage, bbox: item.bbox },
        });
        continue;
      }
      if (item.coverage > budget.preview.maxCoverage) {
        issues.push({
          code: "check/preview-coverage",
          severity: "warning",
          message: `视图 ${item.view} 覆盖率 ${item.coverage.toFixed(3)} 超出上限 ${budget.preview.maxCoverage}（画面过满，可能裁切）`,
          detail: { view: item.view, fill, coverage: item.coverage },
        });
      }
    }
  }

  // ⑧ 基线漂移
  if (preview && golden) {
    issues.push(...comparePreviews(preview.snapshot, golden, budget));
  }

  // ⑨ 剪影（函数模型）：把产品的正交前视投影成覆盖率，逐段比配方里写死的目标曲线。
  //
  // 这条门禁读的是「函数」，不是像素：目标是配方里声明的 `band → 平均跨度`，
  // 实测是把 GLB 三角汤投影后按覆盖量分位求行跨度再归一化到身高。判据只有一条
  // 「每段 |Δw| ≤ tolerance」，归因（哪一段、差多少、谁负责）全部写进 detail。
  let silhouetteData: Record<string, unknown> | null = null;
  if (input.silhouette) {
    const targets = input.silhouette;
    const projected = projectCoverage(parsed, { width: 724, height: 720, view: "front", yawDeg: targets.yawDeg });
    const model = buildModel(projected.coverage);
    if (model.bottom < model.top) {
      issues.push({
        code: "check/silhouette-empty",
        severity: "error",
        message: "前视投影没有任何实心行（几何为空或取景失败）",
        detail: { scale: projected.scale, drawn: projected.drawn, skipped: projected.skipped },
      });
    } else {
      const cut = groundCut(model);
      const profile = toProfile(model, cut, 2048);
      const samples = targets.bands.map((band) => {
        const from = Math.max(0, Math.floor(band.t0 * profile.n));
        const to = Math.min(profile.n, Math.max(from + 1, Math.ceil(band.t1 * profile.n)));
        let sum = 0;
        for (let index = from; index < to; index++) sum += profile.w[index]!;
        const actual = sum / (to - from);
        return { ...band, actual, delta: actual - band.span };
      });
      const worst = samples.reduce((a, b) => (Math.abs(b.delta) > Math.abs(a.delta) ? b : a), samples[0]!);
      const over = samples.filter((item) => Math.abs(item.delta) > targets.tolerance);
      if (over.length > 0) {
        issues.push({
          code: "check/silhouette-band",
          severity: "warning",
          message:
            `${over.length}/${samples.length} 段剪影超出 ±${targets.tolerance.toFixed(3)}，` +
            `最大偏差 ${worst.delta >= 0 ? "+" : ""}${worst.delta.toFixed(3)}（t=${worst.t.toFixed(3)}）`,
          detail: {
            tolerance: targets.tolerance,
            source: targets.source,
            worst: {
              band: [worst.t0, worst.t1],
              target: worst.span,
              actual: worst.actual,
              delta: worst.delta,
              shiftPerSide: -worst.delta / 2,
              parts: worst.parts ?? null,
            },
            bands: samples.map((item) => ({
              band: [item.t0, item.t1],
              target: Number(item.span.toFixed(4)),
              actual: Number(item.actual.toFixed(4)),
              delta: Number(item.delta.toFixed(4)),
              parts: item.parts ?? null,
            })),
          },
        });
      }
      // 相邻段的一阶差分才是「宽窄层级放反」的直接证据：单段超差可能是整体胖瘦，
      // 一阶差分变号才是「上宽下窄」被做成了「上窄下宽」。
      const slopeFlips = samples
        .filter((item, index) => index > 0)
        .map((item, index) => ({ at: (samples[index]!.t + item.t) / 2, flip: Math.sign(item.delta) - Math.sign(samples[index]!.delta) !== 0 }))
        .filter((item) => item.flip);
      if (slopeFlips.length > 2) {
        issues.push({
          code: "check/silhouette-slope",
          severity: "warning",
          message: `${slopeFlips.length} 处相邻段的偏差方向翻转（形状层级可能放反）`,
          detail: { at: slopeFlips.map((item) => Number(item.at.toFixed(3))).slice(0, 12) },
        });
      }
      silhouetteData = {
        verdictBands: over.length,
        tolerance: targets.tolerance,
        source: targets.source,
        cut,
        pxPerUnit: profile.pxPerUnit,
        scale: projected.scale,
        drawn: projected.drawn,
        skipped: projected.skipped,
        worst: { band: [worst.t0, worst.t1], delta: Number(worst.delta.toFixed(4)) },
        bands: samples.map((item) => ({
          t: Number(item.t.toFixed(4)),
          target: Number(item.span.toFixed(4)),
          actual: Number(item.actual.toFixed(4)),
          delta: Number(item.delta.toFixed(4)),
        })),
      };
    }
  }

  // 贴图声明契约：GLB extras 里带回的表面声明必须可被同一管线重新解析。
  // 装配产物复用零件时，下游按这份描述符重建图案；描述符结构非法 / 无法解析意味着
  // 「产品带走的图案定义」与「框架能求值的描述符」已经分叉。
  const surfaceContract = checkSurfaceContract(parsed);

  // 贴图声明契约：非法描述符阻断；深度通道仅在声明时纳入，不强行判据。
  if (surfaceContract.invalid.length > 0) {
    issues.push({
      code: "check/texture-contract",
      severity: "error",
      message: `${surfaceContract.invalid.length} 个材质的表面声明无法被框架重新解析`,
      detail: { invalid: surfaceContract.invalid },
    });
  }

  const errors = issues.filter((issue) => issue.severity === "error").length;
  const warnings = issues.length - errors;

  return {
    verdict: errors > 0 ? "fail" : warnings > 0 ? "warn" : "pass",
    issues,
    data: {
      triangleCount: parsed.drawnTriangleCount,
      uniqueTriangleCount: parsed.triangleCount,
      meshCount: parsed.meshes.length,
      nodeCount: objectNodes.length,
      plannedObjectCount: plan.objects.length,
      anchorCount: anchors.length,
      colliderCount: colliders.length,
      fileBytes,
      textureSizeMax: textureMax,
      degenerateTriangles,
      nonManifoldEdges,
      duplicateTriangles,
      isolatedVertices,
      uvStretchedTriangles,
      hardEdges,
      hardEdgeUnsplit,
      hardEdgeCheckedMeshes: hardEdgeChecked,
      silhouette: silhouetteData,
      texture: surfaceContract,
      errorCount: errors,
      warningCount: warnings,
    },
  };
}
