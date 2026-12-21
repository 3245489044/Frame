/**
 * 远景裁撤：按"批次离相机多远"整批隐藏，省掉的是**整批的 draw call**，不是像素。
 *
 * 为什么必须是批次粒度：压实之后一件道具的部件被折进 InstancedMesh，一批的包围盒
 * 覆盖它所有实例的落点。按对象判可见性对 InstancedMesh 无效（藏一个实例还是画整批），
 * 所以要么按批，要么不动。`compact({ chunkSize })` 把批次按空间格切开之后，
 * "远的那几格"才有独立身份，这里才裁得掉东西。
 *
 * 为什么可以裁：本工程远景本来就被雾吃掉（`FogExp2`，密度 0.011 时 150 m 处透射率已 ≈ 2%），
 * 超过裁撤距离的批次在屏幕上只剩雾色，隐藏它与画它的像素几乎无法区分；省下的却是实打实的
 * 提交与三角形。裁撤距离由调用方按雾密度给，别写死。
 *
 * 迟滞（hysteresis）：入/出用两个阈值，避免相机在边界上来回走时同一批反复开关
 * （那会变成闪烁，比少画东西更难看）。
 *
 * LOD 层级（`userData.chunkLods`）：
 * - 节点可声明档位表 `[{ level, switchDistance }]`（按 switchDistance 升序，0 = 最精细）；
 *   带档位的节点在可见状态下的层级变化由本模块判定：激活报 `key@level`，
 *   仍在目标集但层级变化报 `invalidatedLods: ['key@level']`（供流送侧作废旧层、签发新层）；
 * - 层级应用默认按子节点的 `userData.lodLevel` 开关可见性（缺省 `applyLodLevel`）；
 * - 无档位声明的节点行为与旧版完全一致：激活/离场一律报纯 `key`。
 *
 * 运行时增删：`add(node)` / `remove(key)` 支持流送批次动态进表、撤表，无需整表 rebuild。
 */

import * as THREE from "three";

/** 单个 LOD 档位声明：相机距离 ≥ switchDistance 时进入该层（level 0 必须为 0）。 */
export interface ChunkLodLevel {
  readonly level: number;
  readonly switchDistance: number;
}

interface CullNode {
  node: THREE.Object3D;
  /** 批次稳定键（`userData[keyKey]` → `node.name` → `chunk#<序号>`），用于可见性差分。 */
  key: string;
  x: number;
  y: number;
  z: number;
  radius: number;
  visible: boolean;
  /** LOD 档位表（升序）；null = 单层节点（旧行为）。 */
  lods: readonly ChunkLodLevel[] | null;
  /** 当前生效层级（单层节点恒为 0）。 */
  level: number;
}

export interface ChunkCullOptions {
  /** 打标记的 `userData` 键前缀，默认读 `chunkCenter` / `chunkRadius`。 */
  readonly centerKey?: string;
  readonly radiusKey?: string;
  /** 批次稳定键所在的 `userData` 键，默认 `chunkKey`；缺省回退 `node.name`。 */
  readonly keyKey?: string;
  /** 出圈阈值相对入圈阈值的比例（0.85 表示回退 15% 才重新显示）。 */
  readonly hysteresis?: number;
  /** LOD 档位表所在的 `userData` 键，默认 `chunkLods`。 */
  readonly lodsKey?: string;
  /** 子节点层级标记的 `userData` 键，默认 `lodLevel`。 */
  readonly lodLevelKey?: string;
  /** 层级回细的迟滞比例（0.9 表示退到 0.9× 当前档阈值内才切回更细层）。 */
  readonly levelHysteresis?: number;
  /** 自定义层级应用钩子；缺省按子节点 `userData[lodLevelKey]` 开关可见性。 */
  readonly applyLodLevel?: (node: THREE.Object3D, level: number) => void;
}

export interface ChunkCullStats {
  /** 本帧判定为可见的批次数。 */
  visible: number;
  /** 本帧被隐藏的批次数。 */
  hidden: number;
  /** 因半径过大（跨全图、没分块）而不参与裁撤的批次数。 */
  exempt: number;
  /** 这一帧状态真的变化了的批次数（可见性或层级变化，排查闪烁用）。 */
  changed: number;
}

/**
 * 可见性差分（目标集差分）：只报「这一帧目标集变了什么」，不报全量。
 *
 * 命名沿用 Godot 引擎侧验证过的运行时状态机（`Product/GodotGame` 的 `ChunkVisibilityDiff`）：
 * - `removedChunks`：由可见转隐藏（离开目标集）—— 流送 / 驻留侧据此作废在飞请求；
 * - `activatedLods`：进入目标集、需要构建 / 呈现的批次 —— 单层节点报 `key`，
 *   带 LOD 档位的节点报 `key@level`（按期望层级细分）；
 * - `invalidatedLods`：仍在目标集但期望细化层级变化、需作废重算的批次 —— 报 `key@level`。
 */
export interface ChunkVisibilityDiff {
  readonly removedChunks: readonly string[];
  readonly activatedLods: readonly string[];
  readonly invalidatedLods: readonly string[];
}

export interface ChunkCullUpdate {
  readonly stats: ChunkCullStats;
  readonly diff: ChunkVisibilityDiff;
}

/** 解析档位表：非法条目丢弃，按 switchDistance 升序、同层去重。 */
function parseLods(raw: unknown): readonly ChunkLodLevel[] | null {
  if (!Array.isArray(raw) || raw.length === 0) return null;
  const valid: ChunkLodLevel[] = [];
  for (const item of raw) {
    if (!item || typeof item !== "object") continue;
    const level = (item as { level?: unknown }).level;
    const switchDistance = (item as { switchDistance?: unknown }).switchDistance;
    if (typeof level !== "number" || !Number.isInteger(level) || level < 0) continue;
    if (typeof switchDistance !== "number" || !Number.isFinite(switchDistance) || switchDistance < 0) continue;
    valid.push(Object.freeze({ level, switchDistance }));
  }
  if (valid.length === 0) return null;
  valid.sort((a, b) => a.switchDistance - b.switchDistance || a.level - b.level);
  const seen = new Set<number>();
  const unique: ChunkLodLevel[] = [];
  for (const tier of valid) {
    if (seen.has(tier.level)) continue;
    seen.add(tier.level);
    unique.push(tier);
  }
  // 最近档必须从距离 0 起生效；缺了补 level 0@0，保证任意距离都有层可落。
  if (unique[0]!.switchDistance > 0) {
    unique.unshift(Object.freeze({ level: 0, switchDistance: 0 }));
  }
  return Object.freeze(unique);
}

export class ChunkCuller {
  private readonly nodes: CullNode[] = [];
  private readonly centerKey: string;
  private readonly radiusKey: string;
  private readonly keyKey: string;
  private readonly hysteresis: number;
  private readonly lodsKey: string;
  private readonly lodLevelKey: string;
  private readonly levelHysteresis: number;
  private readonly applyLodLevel: (node: THREE.Object3D, level: number) => void;
  private readonly stats: ChunkCullStats = { visible: 0, hidden: 0, exempt: 0, changed: 0 };

  constructor(root: THREE.Object3D, options: ChunkCullOptions = {}) {
    this.centerKey = options.centerKey ?? "chunkCenter";
    this.radiusKey = options.radiusKey ?? "chunkRadius";
    this.keyKey = options.keyKey ?? "chunkKey";
    this.hysteresis = options.hysteresis ?? 0.85;
    this.lodsKey = options.lodsKey ?? "chunkLods";
    this.lodLevelKey = options.lodLevelKey ?? "lodLevel";
    this.levelHysteresis = options.levelHysteresis ?? 0.9;
    this.applyLodLevel = options.applyLodLevel ?? ((node, level) => this.defaultApplyLod(node, level));
    this.collect(root);
  }

  /** 重新扫描（换图/重建世界后调用）。 */
  rebuild(root: THREE.Object3D): void {
    this.nodes.length = 0;
    this.collect(root);
  }

  /**
   * 运行时增表：登记一个（或一棵子树里的）带标记节点，不重建整表。
   * 同 key 已存在时以新节点替换（流送批次重进）。返回是否登记了至少一个批次。
   *
   * 需要目标集差分（新增批次算 `activatedLods`、被替换且原可见的算 `removedChunks`）
   * 时用 `addWithDiff()`；本方法保留布尔返回兼容旧调用。
   */
  add(node: THREE.Object3D): boolean {
    return this.addWithDiff(node).activatedLods.length > 0;
  }

  /**
   * 运行时增表并返回目标集差分（只遍历传入子树，不重扫全表）。
   * 新登记节点按 `activatedLods` 报告；同 key 替换时若旧条目处于可见态先报 `removedChunks`。
   */
  addWithDiff(node: THREE.Object3D): ChunkVisibilityDiff {
    const removedChunks: string[] = [];
    const activatedLods: string[] = [];
    this.collect(node, (entry) => {
      const existing = this.nodes.findIndex((item) => item.key === entry.key);
      if (existing >= 0) {
        const old = this.nodes[existing]!;
        if (old.visible) removedChunks.push(old.key);
        // 同 key 重进接续旧条目的当前 LOD 层级，避免切换批次时层级从 0 重跳。
        if (old.lods) {
          entry.level = old.level;
          (entry.node.userData as Record<string, unknown>).activeLodLevel = old.level;
          this.applyLodLevel(entry.node, old.level);
        }
        this.nodes.splice(existing, 1);
      }
      this.nodes.push(entry);
      // 新条目初始可见性为 true（节点自身 visible），入表即进入目标集。
      if (entry.visible) {
        activatedLods.push(entry.lods ? `${entry.key}@${entry.level}` : entry.key);
      }
    });
    return { removedChunks, activatedLods, invalidatedLods: [] };
  }

  /**
   * 运行时撤表：按稳定键（或节点引用）移除条目，不重扫全表。
   * 节点本身由调用方从场景树摘除；若被移除条目当时处于可见态，报 `removedChunks`，
   * 并恢复节点 `visible=true`，避免同一节点再次入表时继承旧的隐藏状态。
   */
  remove(keyOrNode: string | THREE.Object3D): boolean {
    const before = this.nodes.length;
    this.removeWithDiff(keyOrNode);
    return this.nodes.length < before;
  }

  /** 运行时撤表并返回目标集差分（可见条目离开目标集 → `removedChunks`）。 */
  removeWithDiff(keyOrNode: string | THREE.Object3D): ChunkVisibilityDiff {
    const removedChunks: string[] = [];
    const index =
      typeof keyOrNode === "string"
        ? this.nodes.findIndex((item) => item.key === keyOrNode)
        : this.nodes.findIndex((item) => item.node === keyOrNode);
    if (index >= 0) {
      const entry = this.nodes[index]!;
      if (entry.visible) removedChunks.push(entry.key);
      entry.node.visible = true;
      this.nodes.splice(index, 1);
    }
    return { removedChunks, activatedLods: [], invalidatedLods: [] };
  }

  /** 当前是否登记了某稳定键（或节点引用对应的稳定键）。 */
  has(key: string | THREE.Object3D): boolean {
    if (typeof key === "string") return this.nodes.some((item) => item.key === key);
    return this.nodes.some((item) => item.node === key);
  }

  /**
   * 刷新已登记节点的包围球读数（增量合批改桶后调用），不改变可见性、不重扫全表。
   * 节点 `userData.chunkCenter/chunkRadius` 缺失或非法时返回 false（保留旧读数）。
   */
  updateExtent(keyOrNode: string | THREE.Object3D): boolean {
    const index =
      typeof keyOrNode === "string"
        ? this.nodes.findIndex((item) => item.key === keyOrNode)
        : this.nodes.findIndex((item) => item.node === keyOrNode);
    if (index < 0) return false;
    const entry = this.nodes[index]!;
    const data = entry.node.userData as Record<string, unknown> | undefined;
    const center = data?.[this.centerKey] as { x: number; y: number; z: number } | undefined;
    const radius = data?.[this.radiusKey] as number | undefined;
    if (!center || typeof radius !== "number" || !Number.isFinite(radius)) return false;
    entry.x = center.x;
    entry.y = center.y;
    entry.z = center.z;
    entry.radius = radius;
    return true;
  }

  private collect(root: THREE.Object3D, accept?: (entry: CullNode) => void): void {
    root.traverse((object) => {
      const data = object.userData as Record<string, unknown> | undefined;
      const center = data?.[this.centerKey] as { x: number; y: number; z: number } | undefined;
      const radius = data?.[this.radiusKey] as number | undefined;
      if (!center || typeof radius !== "number") return;
      const rawKey = data?.[this.keyKey];
      const key =
        typeof rawKey === "string" && rawKey.length > 0
          ? rawKey
          : object.name.length > 0
            ? object.name
            : `chunk#${this.nodes.length}`;
      const lods = parseLods(data?.[this.lodsKey]);
      const entry: CullNode = {
        node: object,
        key,
        x: center.x,
        y: center.y,
        z: center.z,
        radius,
        visible: object.visible !== false,
        lods,
        level: lods ? lods[0]!.level : 0,
      };
      if (accept) accept(entry);
      else this.nodes.push(entry);
    });
  }

  /** 参与裁撤的批次数（不含超额半径被豁免的）。 */
  get size(): number {
    return this.nodes.length;
  }

  /** 某批次当前生效的 LOD 层级（未登记返回 undefined）。 */
  levelOf(key: string): number | undefined {
    return this.nodes.find((item) => item.key === key)?.level;
  }

  private defaultApplyLod(node: THREE.Object3D, level: number): void {
    for (const child of node.children) {
      const childLevel = (child.userData as Record<string, unknown> | undefined)?.[this.lodLevelKey];
      if (typeof childLevel === "number") child.visible = childLevel === level;
    }
  }

  /**
   * 按相机位置与本帧裁撤距离刷新可见性。
   *
   * `distance <= 0` 或非有限值一律视为"关闭裁撤"，全部恢复可见——排障时可以这样一键回滚。
   */
  update(cameraPosition: THREE.Vector3, distance: number): ChunkCullStats {
    return this.refresh(cameraPosition, distance);
  }

  /**
   * 与 `update` 同一次判定，但额外返回「目标集差分」。
   *
   * 逐帧调用方（每帧只要 stats）继续用 `update()`，不分配数组；
   * 流送 / 渐进构建 / LOD 调度侧用 `updateWithDiff()`，按差分驱动请求签发与作废。
   */
  updateWithDiff(cameraPosition: THREE.Vector3, distance: number): ChunkCullUpdate {
    const removedChunks: string[] = [];
    const activatedLods: string[] = [];
    const invalidatedLods: string[] = [];
    const stats = this.refresh(cameraPosition, distance, { removedChunks, activatedLods, invalidatedLods });
    return {
      stats,
      diff: { removedChunks, activatedLods, invalidatedLods },
    };
  }

  private refresh(
    cameraPosition: THREE.Vector3,
    distance: number,
    sink?: { removedChunks: string[]; activatedLods: string[]; invalidatedLods: string[] },
  ): ChunkCullStats {
    const stats = this.stats;
    stats.visible = 0;
    stats.hidden = 0;
    stats.exempt = 0;
    stats.changed = 0;
    const enabled = Number.isFinite(distance) && distance > 0;
    const out = distance;
    const back = distance * this.hysteresis;
    const out2 = out * out;
    const back2 = back * back;

    for (const entry of this.nodes) {
      let show: boolean;
      let dist = 0;
      if (!enabled) {
        show = true;
      } else {
        const dx = entry.x - cameraPosition.x;
        const dy = entry.y - cameraPosition.y;
        const dz = entry.z - cameraPosition.z;
        const d2 = dx * dx + dy * dy + dz * dz;
        dist = Math.sqrt(d2);
        // 半径本身就超过裁撤距离的批次（跨全图）不参与裁撤：关掉它等于关掉整类物件。
        if (entry.radius * 2 >= out) {
          stats.exempt += 1;
          show = true;
        } else if (entry.visible) {
          show = d2 <= out2;
        } else {
          show = d2 <= back2;
        }
      }

      let level = entry.level;
      if (entry.lods) {
        level = enabled
          ? this.resolveLevel(entry.lods, dist, entry.level)
          : entry.lods[0]!.level;
      }

      const visibilityChanged = show !== entry.visible;
      const levelChanged = entry.lods !== null && level !== entry.level;

      if (visibilityChanged) {
        entry.visible = show;
        entry.node.visible = show;
        stats.changed += 1;
        if (sink) {
          if (show) sink.activatedLods.push(entry.lods ? `${entry.key}@${level}` : entry.key);
          else sink.removedChunks.push(entry.key);
        }
      } else if (show && levelChanged) {
        stats.changed += 1;
        if (sink) sink.invalidatedLods.push(`${entry.key}@${level}`);
      }

      if (show && entry.lods) {
        entry.level = level;
        (entry.node.userData as Record<string, unknown>).activeLodLevel = level;
        this.applyLodLevel(entry.node, level);
      }

      if (show) stats.visible += 1;
      else stats.hidden += 1;
    }
    return stats;
  }

  /**
   * 层级判定：先按阈值找最粗的可用层；若比当前更细，必须退到「当前档阈值 × levelHysteresis」
   * 以内才回细（避免在档位边界抖动），变粗则立即生效。
   */
  private resolveLevel(lods: readonly ChunkLodLevel[], dist: number, current: number): number {
    let desired = lods[0]!.level;
    for (const tier of lods) {
      if (dist >= tier.switchDistance) desired = tier.level;
    }
    if (desired < current) {
      const currentTier = lods.find((tier) => tier.level === current);
      if (currentTier && dist > currentTier.switchDistance * this.levelHysteresis) return current;
    }
    return desired;
  }
}