/**
 * 关卡三层契约：声明 / 状态 / 实例。
 *
 * 对齐《通用框架构建方案》§5：
 * - `LevelDefinition`：可序列化、可校验的纯数据（边界、出生/撤离点、道具放置、碰撞），
 *   不持有 Mesh / Material / DOM。
 * - `LevelState`：玩法只读状态（任务进度、阶段计数等），由玩法层填充，框架只给空壳协议。
 * - `LevelInstance`：运行时实例，持有 root、资源句柄、逐帧更新与统一 dispose。
 *
 * 几何/碰撞/材质仍走 SceneFrameworkThree 的 PropRegistry + MaterialLibrary + ColliderSink；
 * 本模块只把"声明 → 计划 → 实例"这条装配链收敛到一个门面，不重复造构建器。
 */

import * as THREE from "three";
import type { Diagnostic, ScenePlan, Vec3Input } from "scene-framework";
import { mat4Compose, type Mat4, quatFromEuler, toVec3, vec3 } from "scene-framework";
import type { PropRegistry } from "../adapter/registry.js";
import type { MaterialLibrary } from "../adapter/materials.js";
import type { ColliderSink } from "../physics/sink.js";
import { buildScene, type SceneInstance } from "../adapter/instance.js";

/** 单个道具放置记录：引用已注册的 prop kind + 局部变换 + 参数。 */
export interface PropPlacement {
  /** 对应 PropBuilder 的 kind。 */
  readonly kind: string;
  /** 局部位置（关卡坐标系）。 */
  readonly position: Vec3Input;
  /** 欧拉角 XYZ（弧度），可选。 */
  readonly rotation?: Vec3Input;
  /** 均匀缩放或三轴缩放，可选。 */
  readonly scale?: number | Vec3Input;
  /** 道具参数（材质 id、表面预设、尺寸等）。 */
  readonly params?: Readonly<Record<string, unknown>>;
  readonly tags?: readonly string[];
}

/** 语义锚点：出生点、撤离点、中继、搜刮箱等。 */
export interface LevelAnchor {
  readonly id: string;
  readonly kind: string;
  readonly position: Vec3Input;
  readonly params?: Readonly<Record<string, unknown>>;
}

/** 关卡声明：纯数据，可 JSON 往返、可校验。 */
export interface LevelDefinition {
  readonly id: string;
  readonly version: number;
  /** 关卡边界 AABB（局部坐标）。 */
  readonly bounds: { readonly min: Vec3Input; readonly max: Vec3Input };
  readonly props: readonly PropPlacement[];
  readonly anchors?: readonly LevelAnchor[];
  /** 过程化种子；缺省时由 id + version 派生。 */
  readonly seed?: number;
}

/** 玩法状态：不含 Mesh/Material，由玩法层实现；框架只约束可读写命名空间。 */
export interface LevelState {
  readonly [key: string]: unknown;
}

/** 关卡实例：root、碰撞句柄、资源释放、更新入口。 */
export interface LevelInstance {
  readonly definition: LevelDefinition;
  readonly state: LevelState;
  readonly root: THREE.Group;
  /** 碰撞输出句柄（与 root 同生命周期）；缺省时由实例内部收集。 */
  readonly colliders: ColliderSink;
  readonly diagnostics: readonly Diagnostic[];
  update(dt: number): void;
  dispose(): void;
}

/** LevelBuilder 装配选项。 */
export interface LevelBuilderOptions {
  readonly registry: PropRegistry;
  readonly materials: MaterialLibrary;
  /** 碰撞输出；缺省时实例内部收集。 */
  colliders?: ColliderSink;
}

/** 由声明构造一个空状态（占位；玩法层可替换为自己的 State 实现）。 */
export function createLevelState(): LevelState {
  return {};
}

/** 由放置记录合成世界矩阵（位置 + 欧拉角 + 缩放）。 */
function placementMatrix(placement: PropPlacement): Mat4 {
  const position = toVec3(placement.position);
  const rotation = quatFromEuler(placement.rotation);
  const scale = toVec3(placement.scale, 1);
  return mat4Compose(position, rotation, scale);
}

/**
 * 把 LevelDefinition 转成内部 ScenePlan 的最小对象清单。
 *
 * 第一版直接用放置记录生成 plan 对象矩阵（matrix 由位置/旋转/缩放合成）；
 * 后续接 LocProvider 时，这里换成 `planScene(decl, provider)`，实例装配入口不变。
 * 纯函数：不修改 definition，不读取任何全局状态；对外导出是为了让边界测试
 * 能直接核对「声明 → 计划」这一段的数据形状（instance 只消费计划，不反解声明）。
 */
export function definitionToPlan(definition: LevelDefinition): ScenePlan {
  const objects = definition.props.map((placement, index) => ({
    key: `${definition.id}::prop-${index}`,
    id: `prop-${index}`,
    kind: placement.kind,
    loc: "level",
    placementId: `prop-${index}`,
    matrix: placementMatrix(placement),
    position: toVec3(placement.position),
    params: placement.params ?? {},
    tags: placement.tags ?? [],
  }));

  const anchors = (definition.anchors ?? []).map((anchor) => ({
    key: `${definition.id}::${anchor.id}`,
    id: anchor.id,
    kind: anchor.kind,
    loc: "level",
    placementId: anchor.id,
    matrix: mat4Compose(toVec3(anchor.position), quatFromEuler(), vec3(1, 1, 1)),
    position: toVec3(anchor.position),
    params: anchor.params ?? {},
    tags: [],
  }));

  return {
    sceneId: definition.id,
    version: definition.version,
    objects,
    anchors,
    colliders: [],
    diagnostics: [],
  };
}

/**
 * 关卡构建门面：definition + state → LevelInstance。
 *
 * 内部委托 `buildScene` 完成几何/批次/碰撞/更新注册；本函数只补声明-实例的两层包装，
 * 不直接 new Mesh，也不持有全局可变形状态。
 */
export function buildLevel(
  definition: LevelDefinition,
  options: LevelBuilderOptions,
  state: LevelState = createLevelState(),
): LevelInstance {
  const plan = definitionToPlan(definition);
  const scene: SceneInstance = buildScene(plan, {
    registry: options.registry,
    materials: options.materials,
    colliders: options.colliders,
    seed: definition.seed,
  });

  let disposed = false;
  return {
    definition,
    state,
    root: scene.root,
    colliders: scene.colliders,
    get diagnostics() {
      return scene.diagnostics;
    },
    update(dt: number) {
      if (disposed) return;
      scene.update(dt);
    },
    dispose() {
      if (disposed) return;
      disposed = true;
      scene.dispose();
    },
  };
}
