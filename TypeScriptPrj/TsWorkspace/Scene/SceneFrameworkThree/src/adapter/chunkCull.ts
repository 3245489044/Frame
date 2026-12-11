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
 */

import * as THREE from "three";

interface CullNode {
  node: THREE.Object3D;
  x: number;
  y: number;
  z: number;
  radius: number;
  visible: boolean;
}

export interface ChunkCullOptions {
  /** 打标记的 `userData` 键前缀，默认读 `chunkCenter` / `chunkRadius`。 */
  readonly centerKey?: string;
  readonly radiusKey?: string;
  /** 出圈阈值相对入圈阈值的比例（0.85 表示回退 15% 才重新显示）。 */
  readonly hysteresis?: number;
}

export interface ChunkCullStats {
  /** 本帧判定为可见的批次数。 */
  visible: number;
  /** 本帧被隐藏的批次数。 */
  hidden: number;
  /** 因半径过大（跨全图、没分块）而不参与裁撤的批次数。 */
  exempt: number;
  /** 这一帧状态真的变化了的批次数（排查闪烁用）。 */
  changed: number;
}

export class ChunkCuller {
  private readonly nodes: CullNode[] = [];
  private readonly centerKey: string;
  private readonly radiusKey: string;
  private readonly hysteresis: number;
  private readonly stats: ChunkCullStats = { visible: 0, hidden: 0, exempt: 0, changed: 0 };

  constructor(root: THREE.Object3D, options: ChunkCullOptions = {}) {
    this.centerKey = options.centerKey ?? "chunkCenter";
    this.radiusKey = options.radiusKey ?? "chunkRadius";
    this.hysteresis = options.hysteresis ?? 0.85;
    this.collect(root);
  }

  /** 重新扫描（换图/重建世界后调用）。 */
  rebuild(root: THREE.Object3D): void {
    this.nodes.length = 0;
    this.collect(root);
  }

  private collect(root: THREE.Object3D): void {
    root.traverse((object) => {
      const data = object.userData as Record<string, unknown> | undefined;
      const center = data?.[this.centerKey] as { x: number; y: number; z: number } | undefined;
      const radius = data?.[this.radiusKey] as number | undefined;
      if (!center || typeof radius !== "number") return;
      this.nodes.push({
        node: object,
        x: center.x,
        y: center.y,
        z: center.z,
        radius,
        visible: object.visible !== false,
      });
    });
  }

  /** 参与裁撤的批次数（不含超额半径被豁免的）。 */
  get size(): number {
    return this.nodes.length;
  }

  /**
   * 按相机位置与本帧裁撤距离刷新可见性。
   *
   * `distance <= 0` 或非有限值一律视为"关闭裁撤"，全部恢复可见——排障时可以这样一键回滚。
   */
  update(cameraPosition: THREE.Vector3, distance: number): ChunkCullStats {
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
      if (!enabled) {
        show = true;
      } else {
        const dx = entry.x - cameraPosition.x;
        const dy = entry.y - cameraPosition.y;
        const dz = entry.z - cameraPosition.z;
        const d2 = dx * dx + dy * dy + dz * dz;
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
      if (show !== entry.visible) {
        entry.visible = show;
        entry.node.visible = show;
        stats.changed += 1;
      }
      if (show) stats.visible += 1;
      else stats.hidden += 1;
    }
    return stats;
  }
}