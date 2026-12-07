/**
 * 位姿中间层：先把"这一帧该是什么姿态"算成纯数据，最后只写一次 Object3D。
 *
 * 这是当前动画最难加效果的原因：武器每帧用 damp 直接改写
 * `model.position / rotation`（weapon.ts 的 update），任何新增效果
 * （受击抖动、连发抬枪、换弹插弹匣的位移）都没有地方放——
 * 谁最后写谁赢，只能继续往同一个表达式里塞项。
 *
 * PoseComposer 把这件事拆成"基准 + 若干叠加层"，每层只产出差量：
 *   最终 = base(rest / ADS 目标) + Σ(层差量 × 权重)
 *
 * 旋转是欧拉角相加，属于小角度近似：单层角速度 < ±0.2rad 时肉眼无差；
 * 大角度（>90°）请走骨骼/四元数，不要塞进这里。
 */

export interface Vec3Like {
  x: number;
  y: number;
  z: number;
}

/** 与 THREE.Object3D 结构性兼容：位置 / 欧拉旋转 / 缩放。 */
export interface TransformTarget {
  position: Vec3Like;
  rotation: Vec3Like;
  scale: Vec3Like;
}

export interface Pose {
  x: number;
  y: number;
  z: number;
  rx: number;
  ry: number;
  rz: number;
  sx: number;
  sy: number;
  sz: number;
}

export const POSE_FIELDS: readonly (keyof Pose)[] = [
  'x', 'y', 'z',
  'rx', 'ry', 'rz',
  'sx', 'sy', 'sz',
];

export function createPose(): Pose {
  return { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0, sx: 0, sy: 0, sz: 0 };
}

/** 把 source 里出现过的字段写进 out（未出现的字段保持原值）。 */
export function writePose(out: Pose, source: Partial<Pose>): Pose {
  for (const field of POSE_FIELDS) {
    const value = source[field];
    if (value !== undefined) out[field] = value;
  }
  return out;
}

/** 一层可叠加的位姿来源（状态机、程序化摆动、IK 残差都实现它）。 */
export interface PoseLayer {
  /** 0..1；为 0 时整层跳过。 */
  weight: number;
  /** 返回本帧差量；null 表示本帧不参与。 */
  sample(dt: number, time: number): Partial<Pose> | null;
}

export class PoseComposer {
  /** 基准位姿：rest，或每帧算出来的目标（如 ADS 的持枪位置）。 */
  readonly base: Pose = createPose();
  /** 本帧叠加出的差量。 */
  readonly delta: Pose = createPose();
  private readonly out: Pose = createPose();
  private readonly scoped: Pose = createPose();

  /** 每帧开头调用：清空差量，基准保持不变（需要改基准就用 setBase）。 */
  begin(): void {
    for (const field of POSE_FIELDS) this.delta[field] = 0;
  }

  setBase(source: Partial<Pose>): void {
    for (const field of POSE_FIELDS) this.base[field] = 0;
    writePose(this.base, source);
  }

  getBase(): Pose {
    return this.base;
  }

  add(source: Partial<Pose>, weight = 1): void {
    if (weight <= 0) return;
    for (const field of POSE_FIELDS) {
      const value = source[field];
      if (value === undefined) continue;
      this.delta[field] += value * weight;
    }
  }

  addLayer(layer: PoseLayer, dt: number, time: number): void {
    if (layer.weight <= 0) return;
    const sample = layer.sample(dt, time);
    if (sample) this.add(sample, layer.weight);
  }

  /** base + delta，写进 out（默认复用内部缓冲，别长期持有）。 */
  compose(out: Pose = this.out): Pose {
    for (const field of POSE_FIELDS) out[field] = this.base[field] + this.delta[field];
    return out;
  }

  /** 浏览器只在这一处写 transform，避免多层互相覆盖。 */
  commit(target: TransformTarget): Pose {
    const pose = this.compose(this.scoped);
    target.position.x = pose.x;
    target.position.y = pose.y;
    target.position.z = pose.z;
    target.rotation.x = pose.rx;
    target.rotation.y = pose.ry;
    target.rotation.z = pose.rz;
    target.scale.x = 1 + pose.sx;
    target.scale.y = 1 + pose.sy;
    target.scale.z = 1 + pose.sz;
    return pose;
  }
}
