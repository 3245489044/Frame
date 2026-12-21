import * as THREE from "three";

/**
 * 阴影投射候选预筛（引擎借鉴 04 · 切片 4）。
 *
 * three 的阴影遍会对场景里所有 `castShadow` 对象逐个做层位测试并提交绘制；
 * 本模块用专用层位把「本期阴影窗口内、真的会投影的对象」挑出来：
 * - 层位约定：主相机用 layer 0、武器视图相机用 layer 1（见 LayeredCameraRig）；
 *   阴影专用层取 4（bit 16），与两者都不冲突。候选 Mesh 在保留原层位的前提下
 *   `layers.enable(4)`，非候选 `layers.disable(4)`；
 * - 太阳阴影相机 `layers.set(4)` 后只会看见候选对象，窗口外对象不再占阴影绘制；
 * - 登记集合按 `sync(root)` 与上次集合做差量更新（新增/移除/开关变化），
 *   稳态每帧只跑 `updateWindow()` 对已登记对象做 O(n) 球-窗口判定，只切状态变化的对象；
 * - 窗口判定在光空间正交基里做：`|u| ≤ R + r && |v| ≤ R + r`（沿光方向不收紧，保守不漏影）。
 */

/** 阴影候选专用层位；0=主相机、1=武器视图，4 留给阴影预筛。 */
export const SHADOW_CASTER_LAYER = 4;

/** 阴影窗口描述：与 RenderPost.ShadowWindow 的 state() 形状兼容。 */
export interface ShadowCasterWindow {
  readonly radius: number;
  readonly center: { readonly x: number; readonly y: number; readonly z: number };
  readonly right?: { readonly x: number; readonly y: number; readonly z: number };
  readonly up?: { readonly x: number; readonly y: number; readonly z: number };
}

export interface ShadowCasterSetOptions {
  /** 阴影专用层位，默认 4。 */
  readonly layer?: number;
  /** 需要配置为「只看候选层」的阴影相机（如 sun.shadow.camera）；构造时写入。 */
  readonly cameras?: readonly THREE.Camera[];
}

export interface ShadowCasterSetStats {
  /** 已登记的 castShadow 网格数。 */
  readonly casters: number;
  /** 当前窗口内、已打开专用层位的候选数。 */
  readonly candidates: number;
  /** 已登记但被窗口筛掉的数量。 */
  readonly culled: number;
  /** 最近一次 updateWindow 切换层位的对象数。 */
  readonly layerToggles: number;
  /** 累计切换层位次数（排查闪烁）。 */
  readonly totalToggles: number;
}

export interface ShadowCasterSyncResult {
  readonly added: number;
  readonly removed: number;
  readonly changed: number;
}

interface CasterEntry {
  readonly object: THREE.Mesh;
  localCenter: THREE.Vector3;
  localRadius: number;
  hasBounds: boolean;
  /** 当前是否打开了专用层位（= 是否被选为候选）。 */
  included: boolean;
}

const _worldCenter = new THREE.Vector3();
const _delta = new THREE.Vector3();

export class ShadowCasterSet {
  private readonly layerIndex: number;
  private readonly entries = new Map<THREE.Object3D, CasterEntry>();
  private candidateCount = 0;
  private lastToggles = 0;
  private totalToggles = 0;
  private window: ShadowCasterWindow = {
    radius: 0,
    center: { x: 0, y: 0, z: 0 },
  };

  constructor(options: ShadowCasterSetOptions = {}) {
    this.layerIndex = options.layer ?? SHADOW_CASTER_LAYER;
    for (const camera of options.cameras ?? []) this.configureCamera(camera);
  }

  /** 让阴影相机只看候选层（会覆盖相机原有 layers 掩码）。 */
  configureCamera(camera: THREE.Camera): void {
    camera.layers.set(this.layerIndex);
  }

  /** 是否已完成过一次同步（宿主判断是否需要首次 sync）。 */
  get initialized(): boolean {
    return this.synced;
  }

  private synced = false;

  stats(): ShadowCasterSetStats {
    const casters = this.entries.size;
    return {
      casters,
      candidates: this.candidateCount,
      culled: casters - this.candidateCount,
      layerToggles: this.lastToggles,
      totalToggles: this.totalToggles,
    };
  }

  /**
   * 与场景树对账（阴影重算帧调用）：只登记 `castShadow` 网格，摘掉已不在树上的登记；
   * 已登记对象若 `castShadow` 被关掉或换了几何，在这里同步层位与包围球。
   * 返回本次新增/移除/变更数量；无变化时所有计数为 0，不会产生任何层位写。
   */
  sync(root: THREE.Object3D): ShadowCasterSyncResult {
    const seen = new Set<THREE.Object3D>();
    let added = 0;
    let changed = 0;
    root.traverse((object) => {
      const mesh = object as THREE.Mesh;
      if (!mesh.isMesh) return;
      seen.add(object);
      const existing = this.entries.get(object);
      if (mesh.castShadow) {
        if (!existing) {
          this.addEntry(mesh);
          added += 1;
        } else {
          const bounds = this.boundsOf(mesh);
          if (
            existing.hasBounds !== bounds.hasBounds ||
            existing.localRadius !== bounds.radius ||
            !existing.localCenter.equals(bounds.center)
          ) {
            existing.localCenter.copy(bounds.center);
            existing.localRadius = bounds.radius;
            existing.hasBounds = bounds.hasBounds;
            changed += 1;
          }
        }
      } else if (existing) {
        this.removeEntry(existing);
        changed += 1;
      }
    });
    let removed = 0;
    for (const entry of [...this.entries.values()]) {
      if (seen.has(entry.object)) continue;
      this.removeEntry(entry);
      removed += 1;
    }
    this.synced = true;
    // 集合变化后立即按当前窗口重算候选，避免新登记对象在下一次 updateWindow 前漏影。
    this.refresh();
    return { added, removed, changed };
  }

  /**
   * 增量登记一棵子树里的 castShadow 网格（运行时模型接入/阴影候选注册用）。
   * 返回新增的登记数；已在表中的对象不重复计。
   */
  add(object: THREE.Object3D): number {
    let added = 0;
    object.traverse((child) => {
      const mesh = child as THREE.Mesh;
      if (!mesh.isMesh || !mesh.castShadow) return;
      if (this.entries.has(child)) return;
      this.addEntry(mesh);
      added += 1;
    });
    if (added > 0) {
      this.synced = true;
      this.refresh();
    }
    return added;
  }

  /** 增量撤出一棵子树里的登记；返回移除数量。 */
  remove(object: THREE.Object3D): number {
    let removed = 0;
    object.traverse((child) => {
      const entry = this.entries.get(child);
      if (!entry) return;
      this.removeEntry(entry);
      removed += 1;
    });
    if (removed > 0) this.candidateCount = this.countIncluded();
    return removed;
  }

  /** 重新计算某个已登记对象（或其子树）的包围球读数（几何/实例范围变化后调用）。 */
  invalidateBounds(object: THREE.Object3D): number {
    let changed = 0;
    object.traverse((child) => {
      const entry = this.entries.get(child);
      if (!entry) return;
      const bounds = this.boundsOf(entry.object);
      entry.localCenter.copy(bounds.center);
      entry.localRadius = bounds.radius;
      entry.hasBounds = bounds.hasBounds;
      changed += 1;
    });
    if (changed > 0) this.refresh();
    return changed;
  }

  /**
   * 更新阴影窗口并重算候选：只对状态变化的 Mesh 增/摘专用层位。
   * `window.radius <= 0` 或非有限值 = 不做窗口裁减（全部 castShadow 进入候选）。
   */
  updateWindow(window: ShadowCasterWindow): ShadowCasterSetStats {
    this.window = window;
    this.refresh();
    return this.stats();
  }

  /** 用最近一次窗口重新评估候选（对象矩阵/可见性变化后可单独调用）。 */
  refresh(): void {
    const window = this.window;
    const limited = Number.isFinite(window.radius) && window.radius > 0;
    const { center, radius } = window;
    const right = window.right;
    const up = window.up;
    const hasAxes =
      !!right &&
      !!up &&
      (right.x !== 0 || right.y !== 0 || right.z !== 0) &&
      (up.x !== 0 || up.y !== 0 || up.z !== 0);
    let candidates = 0;
    let toggles = 0;

    for (const entry of this.entries.values()) {
      let candidate = entry.object.castShadow && entry.object.visible !== false;
      if (candidate && limited) {
        if (!entry.hasBounds) {
          candidate = true;
        } else {
          _worldCenter.copy(entry.localCenter).applyMatrix4(entry.object.matrixWorld);
          _delta.set(_worldCenter.x - center.x, _worldCenter.y - center.y, _worldCenter.z - center.z);
          const expanded = radius + entry.localRadius;
          if (hasAxes) {
            const u = _delta.x * right!.x + _delta.y * right!.y + _delta.z * right!.z;
            const v = _delta.x * up!.x + _delta.y * up!.y + _delta.z * up!.z;
            candidate = Math.abs(u) <= expanded && Math.abs(v) <= expanded;
          } else {
            candidate =
              Math.abs(_delta.x) <= expanded &&
              Math.abs(_delta.y) <= expanded &&
              Math.abs(_delta.z) <= expanded;
          }
        }
      }
      if (candidate !== entry.included) {
        this.setIncluded(entry, candidate);
        toggles += 1;
      }
      if (entry.included) candidates += 1;
    }

    this.candidateCount = candidates;
    this.lastToggles = toggles;
    this.totalToggles += toggles;
  }

  private addEntry(mesh: THREE.Mesh): void {
    const bounds = this.boundsOf(mesh);
    const entry: CasterEntry = {
      object: mesh,
      localCenter: bounds.center,
      localRadius: bounds.radius,
      hasBounds: bounds.hasBounds,
      included: false,
    };
    this.entries.set(mesh, entry);
    // 新登记对象先保持非候选；refresh 根据窗口决定是否开层位。
  }

  private removeEntry(entry: CasterEntry): void {
    this.setIncluded(entry, false);
    this.entries.delete(entry.object);
  }

  private setIncluded(entry: CasterEntry, included: boolean): void {
    if (included) {
      entry.object.layers.enable(this.layerIndex);
    } else {
      entry.object.layers.disable(this.layerIndex);
    }
    entry.included = included;
  }

  private countIncluded(): number {
    let count = 0;
    for (const entry of this.entries.values()) if (entry.included) count += 1;
    return count;
  }

  private boundsOf(mesh: THREE.Mesh): { center: THREE.Vector3; radius: number; hasBounds: boolean } {
    const instanced = mesh as THREE.InstancedMesh;
    if (instanced.isInstancedMesh) {
      const holder = instanced as unknown as { boundingSphere: THREE.Sphere | null };
      if (!holder.boundingSphere) instanced.computeBoundingSphere();
      if (holder.boundingSphere) {
        return {
          center: holder.boundingSphere.center.clone(),
          radius: holder.boundingSphere.radius,
          hasBounds: true,
        };
      }
    }
    const geometry = mesh.geometry as THREE.BufferGeometry | undefined;
    if (!geometry) return { center: new THREE.Vector3(), radius: Number.POSITIVE_INFINITY, hasBounds: false };
    if (!geometry.boundingSphere) geometry.computeBoundingSphere();
    const sphere = geometry.boundingSphere;
    if (!sphere) return { center: new THREE.Vector3(), radius: Number.POSITIVE_INFINITY, hasBounds: false };
    return { center: sphere.center.clone(), radius: sphere.radius, hasBounds: true };
  }
}