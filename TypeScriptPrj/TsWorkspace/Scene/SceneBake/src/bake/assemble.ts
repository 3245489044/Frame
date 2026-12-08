/**
 * 装配：把 THREE 场景（buildScene 产物）转成「单文件产品」的内存形态。
 *
 * 关键点：实例 → 声明对象的身份映射不能靠猜。做法是按 plan.objects 顺序重算
 * 批次键（与 Props 共用 propBatchKey），再对同名 InstancedMesh 的实例按序一一对应；
 * 数量不符直接失败——不允许「对着错的对象写 extras」。
 */

import * as THREE from "three";
import { computeTangents } from "scene-framework";
import type {
  ScenePlan,
  ScenePlanAnchor,
  ScenePlanCollider,
  ScenePlanObject,
  SlotRule,
} from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { contentHash, sha256Hex } from "../hash.js";
import type { BakeMaterial, ResolvedMaterials } from "../recipe/materials.js";
import { propBatchKey } from "./props.js";
import { buildMeshSlots, toMeshSlotRules } from "./slots.js";
import type {
  BakedAnchor,
  BakedAsset,
  BakedCollider,
  BakedFootprint,
  BakedMesh,
  BakedNode,
  BakedProvenance,
  MeshSlot,
  Vec3,
} from "./types.js";

interface GeometryPayload {
  readonly positions: Float32Array;
  readonly normals: Float32Array;
  readonly uvs: Float32Array | null;
  /** 顶点色（线性 albedo）；几何没有 color 属性时为 null。 */
  readonly colors: Float32Array | null;
  readonly indices: Uint32Array;
}

interface TangentPayload {
  readonly tangents: Float32Array;
}

function readAttribute(geometry: THREE.BufferGeometry, name: string): Float32Array | null {
  const attribute = geometry.getAttribute(name) as THREE.BufferAttribute | undefined;
  if (!attribute) return null;
  const source = attribute.array;
  if (Array.isArray(source) || !(source instanceof Float32Array)) {
    throw new SceneBakeError(
      "bake/attribute-unsupported",
      `几何属性 ${name} 不是 Float32Array（暂不支持交错缓冲）`,
      { name },
    );
  }
  return Float32Array.from(source);
}

function readIndices(geometry: THREE.BufferGeometry): Uint32Array {
  const index = geometry.getIndex();
  if (!index) {
    const position = geometry.getAttribute("position");
    const count = position ? position.count : 0;
    const sequential = new Uint32Array(count);
    for (let i = 0; i < count; i++) sequential[i] = i;
    return sequential;
  }
  return Uint32Array.from(index.array as ArrayLike<number>);
}

function payloadOf(geometry: THREE.BufferGeometry, requireUv: boolean): GeometryPayload {
  const positions = readAttribute(geometry, "position");
  if (!positions) {
    throw new SceneBakeError("bake/position-missing", "几何缺少 position 属性");
  }
  const normals = readAttribute(geometry, "normal");
  if (!normals) {
    throw new SceneBakeError("bake/normal-missing", "几何缺少 normal 属性（产品必须是实心可着色网格）");
  }
  // UV 是产品契约的一部分：即使当前没有贴图，下游换材质 / 加贴花也要能直接复用。
  const uvs = readAttribute(geometry, "uv");
  if (requireUv && !uvs) {
    throw new SceneBakeError("bake/uv-missing", "几何缺少 uv（产品恒需 TEXCOORD_0）");
  }
  const indices = readIndices(geometry);
  if (indices.length % 3 !== 0) {
    throw new SceneBakeError("bake/topology-invalid", `索引数不是 3 的倍数: ${indices.length}`);
  }
  const vertexCount = positions.length / 3;
  for (const value of indices) {
    if (value >= vertexCount) {
      throw new SceneBakeError(
        "bake/index-out-of-range",
        `索引 ${value} 超出顶点数 ${vertexCount}`,
      );
    }
  }
  // 顶点色是可选通道：有就必须和 position 对齐，否则写出去的 COLOR_0 会串色。
  const colors = readAttribute(geometry, "color");
  if (colors && colors.length !== vertexCount * 3) {
    throw new SceneBakeError(
      "bake/color-mismatch",
      `几何 color 属性长度 ${colors.length} 与顶点数 ${vertexCount} 不匹配（应为 ${vertexCount * 3}）`,
    );
  }
  return { positions, normals, uvs, colors, indices };
}

/** 切线纯计算：复用 position/normal/uv/index，输出每顶点 VEC4 切线。 */
function tangentOf(payload: GeometryPayload): TangentPayload {
  const { tangents } = computeTangents({
    positions: payload.positions,
    normals: payload.normals,
    uvs: payload.uvs,
    indices: payload.indices,
  });
  return { tangents };
}

function hashGeometry(payload: GeometryPayload, tangents: Float32Array): string {
  const parts: Uint8Array[] = [
    new Uint8Array(payload.positions.buffer, payload.positions.byteOffset, payload.positions.byteLength),
    new Uint8Array(payload.normals.buffer, payload.normals.byteOffset, payload.normals.byteLength),
  ];
  if (payload.uvs) {
    parts.push(new Uint8Array(payload.uvs.buffer, payload.uvs.byteOffset, payload.uvs.byteLength));
  }
  if (payload.colors) {
    parts.push(new Uint8Array(payload.colors.buffer, payload.colors.byteOffset, payload.colors.byteLength));
  }
  parts.push(new Uint8Array(tangents.buffer, tangents.byteOffset, tangents.byteLength));
  parts.push(new Uint8Array(payload.indices.buffer, payload.indices.byteOffset, payload.indices.byteLength));

  const total = parts.reduce((sum, part) => sum + part.length, 0);
  const joined = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    joined.set(part, offset);
    offset += part.length;
  }
  return sha256Hex(joined);
}

interface BatchPlanEntry {
  readonly object: ScenePlanObject;
}

export interface AssembleOptions {
  readonly plan: ScenePlan;
  readonly materials: ResolvedMaterials;
  readonly provenance: BakedProvenance;
  /**
   * prop scope 归一化：XZ 居中、min.y=0，并把平移烘进 node/anchor/碰撞矩阵。
   * 组装场景（compose）不归一化，否则整张地图会被搬到原点。
   */
  readonly normalize?: boolean;
  /**
   * 用整模 footprint 替换 recipe 声明的逐零件碰撞。
   * prop 默认应开：否则 barrier/truck 这类多零件资产只盖住被声明碰撞的那个零件。
   */
  readonly footprintCollider?: boolean;
}

/** 世界包围盒：逐 node 的 mesh 顶点乘 node.matrix。 */
function boundsOf(nodes: readonly BakedNode[], meshes: readonly BakedMesh[]): {
  min: [number, number, number];
  max: [number, number, number];
} {
  const min: [number, number, number] = [Infinity, Infinity, Infinity];
  const max: [number, number, number] = [-Infinity, -Infinity, -Infinity];
  for (const node of nodes) {
    const mesh = meshes[node.meshIndex];
    if (!mesh) continue;
    const m = node.matrix;
    const { positions } = mesh;
    for (let i = 0; i < positions.length; i += 3) {
      const x = positions[i]!;
      const y = positions[i + 1]!;
      const z = positions[i + 2]!;
      // 列主序：world = M · (x,y,z,1)。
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

function translatedMatrix(matrix: readonly number[], offset: readonly [number, number, number]): number[] {
  const out = [...matrix];
  // 世界空间平移：T · M 只改最后一列。
  out[12] = matrix[12]! + offset[0];
  out[13] = matrix[13]! + offset[1];
  out[14] = matrix[14]! + offset[2];
  return out;
}

export function assembleScene(root: THREE.Object3D, options: AssembleOptions): BakedAsset {
  const { plan, materials, provenance } = options;

  // ① 声明对象按批次归位（顺序 = 实例顺序）。
  const expected = new Map<string, BatchPlanEntry[]>();
  // 分桶派生的批次（solidSet 这类「一对象 → N 材质桶」）按 `kind|paramsKey|` 前缀归属：
  // 桶批次必须是某个计划对象生出来的，不能凭空多出一个批次。
  const owned = new Map<string, BatchPlanEntry[]>();
  for (const object of plan.objects) {
    const key = propBatchKey(object.kind, object.params, object.slots);
    const list = expected.get(key.batchId) ?? [];
    list.push({ object });
    expected.set(key.batchId, list);
    const prefix = `${object.kind}|${key.paramsKey}|`;
    const ownedList = owned.get(prefix) ?? [];
    ownedList.push({ object });
    owned.set(prefix, ownedList);
  }

  const entriesFor = (batchId: string): BatchPlanEntry[] | undefined => {
    const direct = expected.get(batchId);
    if (direct) return direct;
    // 最长前缀优先：避免 `a|b|` 抢先认领 `a|b|c|` 的批次。
    let best: { prefix: string; entries: BatchPlanEntry[] } | null = null;
    for (const [prefix, list] of owned) {
      if (!batchId.startsWith(prefix)) continue;
      if (!best || prefix.length > best.prefix.length) best = { prefix, entries: list };
    }
    return best?.entries;
  };

  root.updateMatrixWorld(true);

  const meshes: BakedMesh[] = [];
  const meshIndexByKey = new Map<string, number>();
  let nodes: BakedNode[] = [];
  const usedMaterials = new Map<string, BakeMaterial>();

  const registerMaterial = (material: THREE.Material): BakeMaterial => {
    const found = materials.items.find((item) => item.three === material);
    if (!found) {
      throw new SceneBakeError(
        "bake/material-unowned",
        "发现非配方声明的材质（构建器必须从 MaterialLibrary 取材质）",
      );
    }
    usedMaterials.set(found.id, found);
    return found;
  };

  /**
   * 分槽规则引用的材质按 id 纳表。
   *
   * 与 `registerMaterial` 同一道门禁：槽位材质必须在配方里声明过。区别只在入参——
   * 槽位来自 JSON 声明，手上只有 id，没有 THREE 实例可比对。
   */
  const registerMaterialById = (materialId: string, source: string): BakeMaterial => {
    const found = materials.items.find((item) => item.id === materialId);
    if (!found) {
      throw new SceneBakeError(
        "bake/material-unowned",
        `${source} 引用了未在配方声明的材质: ${materialId}`,
        { materialId, source },
      );
    }
    usedMaterials.set(found.id, found);
    return found;
  };

  /**
   * 按规则把整组索引分到材质槽。
   *
   * 规则为空返回 undefined——单材质历史路径不写 `slots`，GLB 仍是单 primitive，
   * 字节与改动前逐位一致。
   */
  const slotsOf = (object: ScenePlanObject, payload: GeometryPayload, material: BakeMaterial): MeshSlot[] | undefined => {
    const declared: readonly SlotRule[] | undefined = object.slots;
    if (!declared || declared.length === 0) return undefined;

    const rules = toMeshSlotRules(declared);
    for (const rule of rules) registerMaterialById(rule.materialId, `分槽规则（${object.key}）`);

    const slots = buildMeshSlots(payload.indices, rules, {
      // 顶点标签通道尚未由上游打标（配方只声明 tag 名）；无标签时依靠法线朝向规则命中。
      normals: payload.normals,
      defaultMaterialId: material.id,
    });
    // 默认槽也要纳表：它走的是主材质 id，但门禁必须和次槽走同一处。
    for (const slot of slots) registerMaterialById(slot.materialId, `槽位（${object.key}）`);
    return slots;
  };

  const addMesh = (
    geometry: THREE.BufferGeometry,
    material: BakeMaterial,
    owner?: ScenePlanObject,
  ): number => {
    const payload = payloadOf(geometry, true);
    const slots = owner ? slotsOf(owner, payload, material) : undefined;
    const tangent = tangentOf(payload);
    const geometryKey = hashGeometry(payload, tangent.tangents);
    // 槽位规则参与去重键：同几何同主材质但分槽不同的两份网格不能被合成一份，
    // 否则先到的那份槽位会被后到的那份「借用」。无槽时键保持历史形态。
    const slotKey = slots ? `|slots:${contentHash(slots.map((slot) => [slot.materialId, Array.from(slot.triangles)]))}` : "";
    const key = `${geometryKey}|${material.id}${slotKey}`;
    const existing = meshIndexByKey.get(key);
    if (existing !== undefined) return existing;

    const mesh: BakedMesh = {
      key,
      materialId: material.id,
      positions: payload.positions,
      normals: payload.normals,
      uvs: payload.uvs,
      tangents: tangent.tangents,
      indices: payload.indices,
      ...(slots && slots.length > 0 ? { slots } : {}),
    };
    meshes.push(mesh);
    meshIndexByKey.set(key, meshes.length - 1);
    return meshes.length - 1;
  };

  const instanceMatrix = new THREE.Matrix4();
  const worldMatrix = new THREE.Matrix4();

  root.traverse((child) => {
    const instanced = child as THREE.InstancedMesh;
    if ((instanced as unknown as { isInstancedMesh?: boolean }).isInstancedMesh === true) {
      const entries = entriesFor(child.name);
      if (!entries) {
        throw new SceneBakeError(
          "bake/batch-unknown",
          `发现未在计划中的实例批次: ${child.name || "(无名)"}`,
          { batchId: child.name },
        );
      }
      const count = instanced.count;
      if (count !== entries.length) {
        throw new SceneBakeError(
          "bake/instance-mismatch",
          `批次 ${child.name} 实例数 ${count} 与计划对象数 ${entries.length} 不一致（PropBuilder 必须一对象一实例）`,
          { batchId: child.name, instances: count, planned: entries.length },
        );
      }
      const material = registerMaterial(instanced.material as THREE.Material);
      // 同批次的槽位规则必然一致（批次键含 slots），取首个对象即可；
      // 顶点标签由上游计划对象透传到节点 tags，装配不二次推断。
      const meshIndex = addMesh(instanced.geometry, material, entries[0]!.object);

      for (let index = 0; index < count; index++) {
        instanceMatrix.fromArray(instanced.instanceMatrix.array as unknown as ArrayLike<number>, index * 16);
        worldMatrix.multiplyMatrices(instanced.matrixWorld, instanceMatrix);
        const object = entries[index].object;
        nodes.push({
          key: object.key,
          id: object.id,
          kind: object.kind,
          loc: object.loc,
          placementId: object.placementId,
          tags: [...object.tags],
          matrix: worldMatrix.toArray(),
          meshIndex,
        });
      }
      return;
    }

    const mesh = child as THREE.Mesh;
    if ((mesh as unknown as { isMesh?: boolean }).isMesh === true && mesh.geometry) {
      if (Array.isArray(mesh.material)) {
        throw new SceneBakeError(
          "bake/multi-material-unsupported",
          `网格 ${mesh.name} 使用多材质数组：v1 只支持单材质网格`,
          { name: mesh.name },
        );
      }
      const material = registerMaterial(mesh.material as THREE.Material);
      const meshIndex = addMesh(mesh.geometry, material);
      nodes.push({
        key: `mesh/${mesh.name || `#${nodes.length}`}`,
        id: mesh.name || `mesh_${nodes.length}`,
        kind: "mesh",
        loc: "",
        placementId: "",
        tags: [],
        matrix: mesh.matrixWorld.toArray(),
        meshIndex,
      });
    }
  });

  if (nodes.length === 0) {
    throw new SceneBakeError(
      "bake/empty",
      "构建结果不含任何网格（检查 kind 是否已注册、loc 是否反解成功）",
      { planned: plan.objects.length },
    );
  }

  // ── 资产契约：归一化 + footprint + 碰撞推导 ─────────────────────────
  // 归一化必须在装配之后做：node.matrix 才是世界矩阵，且量化前的几何已经可读。
  let bounds = boundsOf(nodes, meshes);
  let offset: [number, number, number] = [0, 0, 0];
  if (options.normalize) {
    const cx = (bounds.min[0] + bounds.max[0]) / 2;
    const cz = (bounds.min[2] + bounds.max[2]) / 2;
    offset = [-cx, -bounds.min[1], -cz];
    nodes = nodes.map((node) => ({ ...node, matrix: translatedMatrix(node.matrix, offset) }));
    bounds = {
      min: [bounds.min[0] + offset[0], bounds.min[1] + offset[1], bounds.min[2] + offset[2]],
      max: [bounds.max[0] + offset[0], bounds.max[1] + offset[1], bounds.max[2] + offset[2]],
    };
  }

  let footprint: BakedFootprint | undefined;
  if (options.normalize || options.footprintCollider) {
    // 归一化后 min.y 只会剩浮点误差；契约要求精确 0，避免下游反复判 -1e-7。
    const min: Vec3 = [bounds.min[0], options.normalize ? 0 : bounds.min[1], bounds.min[2]];
    const max: Vec3 = [bounds.max[0], bounds.max[1], bounds.max[2]];
    footprint = {
      min,
      max,
      size: [max[0] - min[0], max[1] - min[1], max[2] - min[2]],
      center: [(min[0] + max[0]) / 2, (min[1] + max[1]) / 2, (min[2] + max[2]) / 2],
    };
  }

  const anchors: BakedAnchor[] = plan.anchors.map((anchor: ScenePlanAnchor) => ({
    key: anchor.key,
    id: anchor.id,
    kind: anchor.kind,
    loc: anchor.loc,
    placementId: anchor.placementId,
    tags: [...anchor.tags],
    matrix: translatedMatrix(anchor.matrix, offset),
  }));

  let colliders: BakedCollider[] = plan.colliders.map((collider: ScenePlanCollider) => ({
    nodeId: collider.nodeId,
    placementId: collider.placementId,
    min: [
      collider.min.x + offset[0],
      collider.min.y + offset[1],
      collider.min.z + offset[2],
    ],
    max: [
      collider.max.x + offset[0],
      collider.max.y + offset[1],
      collider.max.z + offset[2],
    ],
  }));

  if (options.footprintCollider && footprint) {
    // 一个资产一个 footprint：多零件资产（barrier / truck / building）也盖得住整模。
    colliders = [{ nodeId: "footprint", placementId: "", min: footprint.min, max: footprint.max }];
  }

  const materialList = [...usedMaterials.values()].sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));

  const uniqueTriangleCount = meshes.reduce((sum, mesh) => sum + mesh.indices.length / 3, 0);
  // 预算判的是绘制量：一个网格被 N 个对象共用，就按 N 份算。
  const drawnTriangleCount = nodes.reduce((sum, node) => {
    const mesh = meshes[node.meshIndex];
    return sum + (mesh ? mesh.indices.length / 3 : 0);
  }, 0);
  let vertexCount = 0;
  for (const mesh of meshes) {
    vertexCount += mesh.positions.length / 3;
  }
  const textured = materialList.filter((material) => material.pixels() !== null);
  const textureSizeMax = textured.reduce((max, material) => Math.max(max, material.textureSize), 0);

  return {
    provenance,
    meshes,
    nodes,
    anchors,
    colliders,
    materials: materialList,
    ...(footprint ? { footprint } : {}),
    stats: {
      triangleCount: drawnTriangleCount,
      uniqueTriangleCount,
      vertexCount,
      meshCount: meshes.length,
      nodeCount: nodes.length,
      anchorCount: anchors.length,
      colliderCount: colliders.length,
      materialCount: materialList.length,
      textureCount: textured.length * 3,
      textureSizeMax,
    },
  };
}
