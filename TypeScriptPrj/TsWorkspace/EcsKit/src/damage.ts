/**
 * 命中查询内核：球 / 锥 / 链的候选筛选与衰减，纯函数、零三方依赖。
 *
 * 为什么放在 EcsKit：这三套查询原先在产品里各写一份——legacy 管理器一份、ECS 一份，
 * 两边的"半径怎么算、潜伏算不算、链伤怎么衰减"已经分叉成不同的游戏规则。它们的
 * 本质都是"给一组目标点，选出该打谁"，与 ECS、three.js 都无关，所以抽到这里，
 * 由调用方负责枚举目标（空间索引或线性扫描）与结算伤害。
 *
 * 设计约定：
 * - 目标体积用**中心点 + 自身半径**表示。调用方给的 `y` 必须是命中中心
 *   （`pos.y + centerY`），不是脚底；这两者相差一个身高，是手雷能不能隔楼板命中的分界。
 * - 距离一律是 3D 距离。投影到 XZ 平面会让"楼上楼下"变成同一个点。
 * - 所有选项都显式传入。默认值取 legacy 口径（`perTargetRadius: true`、
 *   `skipBuried: true`），因为那是唯一被测试固定下来的行为。
 */

/** 与 three.js 无关的最小向量形状：传 `THREE.Vector3` 也满足。 */
export interface Vec3Like {
  readonly x: number;
  readonly y: number;
  readonly z: number;
}

/** 一个可被命中的目标体。`radius` 是自身命中半径，不是包围盒。 */
export interface DamageTarget {
  /** 稳定标识（ECS Entity 或数组下标），用于去重与排除。 */
  readonly id: number;
  readonly x: number;
  readonly y: number;
  readonly z: number;
  readonly radius: number;
  /** 潜伏中：躲在地里时不吃范围伤害。 */
  readonly buried?: boolean;
}

export interface SphereQueryOptions {
  /** 是否跳过潜伏目标，默认 `true`。 */
  readonly skipBuried?: boolean;
  /** 阈值是否加上目标自身半径，默认 `true`。 */
  readonly perTargetRadius?: boolean;
  /** 额外筛选（如视线判定）；返回 false 的目标不参与。 */
  readonly accept?: (target: DamageTarget) => boolean;
}

export interface ConeQueryOptions extends SphereQueryOptions {
  /** 锥内结果是否按距离升序，默认 `true`。 */
  readonly sorted?: boolean;
}

const distanceTo = (target: DamageTarget, point: Vec3Like): number =>
  Math.hypot(target.x - point.x, target.y - point.y, target.z - point.z);

/**
 * 球内筛选：3D 距离 ≤ `radius + 目标半径`。
 * 返回的是原数组元素，调用方可以顺着 `id` 找回自己的对象。
 */
export function selectInSphere(
  targets: readonly DamageTarget[],
  center: Vec3Like,
  radius: number,
  options: SphereQueryOptions = {},
): DamageTarget[] {
  const skipBuried = options.skipBuried ?? true;
  const perTargetRadius = options.perTargetRadius ?? true;
  const accept = options.accept;
  const out: DamageTarget[] = [];
  for (const target of targets) {
    if (skipBuried && target.buried === true) continue;
    if (accept !== undefined && !accept(target)) continue;
    const reach = radius + (perTargetRadius ? target.radius : 0);
    if (distanceTo(target, center) > reach) continue;
    out.push(target);
  }
  return out;
}

/** 球内最近的一个：热路径用（追踪弹每帧问一次），不分配数组。 */
export function nearestInSphere(
  targets: readonly DamageTarget[],
  point: Vec3Like,
  radius: number,
  options: SphereQueryOptions & { readonly excludeId?: number } = {},
): DamageTarget | null {
  const skipBuried = options.skipBuried ?? true;
  const perTargetRadius = options.perTargetRadius ?? true;
  const accept = options.accept;
  let best: DamageTarget | null = null;
  let bestDistance = Infinity;
  for (const target of targets) {
    if (target.id === options.excludeId) continue;
    if (skipBuried && target.buried === true) continue;
    if (accept !== undefined && !accept(target)) continue;
    const distance = distanceTo(target, point);
    const reach = radius + (perTargetRadius ? target.radius : 0);
    if (distance > reach || distance >= bestDistance) continue;
    best = target;
    bestDistance = distance;
  }
  return best;
}

/**
 * 锥内筛选：以 `origin` 为顶点、沿 `dir` 张开 `halfAngle`（弧度）。
 *
 * 半角先夹到 `[0.05, π]`：传 0 会退化成"只命中正前方一条线"，传 >π 等价于全球。
 * 距离下限 `0.05` 用来排除"贴在顶点上"的目标——它的方向向量没有意义。
 * 张角按 3D 方向判（含俯仰）：玩家俯视横扫时，锥体跟着视线一起向下，与手雷的
 * 球形口径一致；投影到 XZ 会变成"站着也能扫到脚下一层"。
 */
export function selectInCone(
  targets: readonly DamageTarget[],
  origin: Vec3Like,
  dir: Vec3Like,
  reach: number,
  halfAngle: number,
  maxTargets: number,
  options: ConeQueryOptions = {},
): DamageTarget[] {
  const skipBuried = options.skipBuried ?? true;
  const perTargetRadius = options.perTargetRadius ?? true;
  const sorted = options.sorted ?? true;
  const accept = options.accept;
  const axisLength = Math.hypot(dir.x, dir.y, dir.z) || 1;
  const ax = dir.x / axisLength;
  const ay = dir.y / axisLength;
  const az = dir.z / axisLength;
  const angle = Math.min(Math.PI, Math.max(0.05, halfAngle));
  const cosLimit = Math.cos(angle);

  const hits: { target: DamageTarget; distance: number }[] = [];
  for (const target of targets) {
    if (skipBuried && target.buried === true) continue;
    if (accept !== undefined && !accept(target)) continue;
    const distance = distanceTo(target, origin);
    if (distance < 0.05 || distance > reach + (perTargetRadius ? target.radius : 0)) continue;
    const dx = target.x - origin.x;
    const dy = target.y - origin.y;
    const dz = target.z - origin.z;
    if ((dx * ax + dy * ay + dz * az) / distance < cosLimit) continue;
    hits.push({ target, distance });
  }
  if (sorted) hits.sort((left, right) => left.distance - right.distance);
  return hits.slice(0, Math.max(1, maxTargets)).map((hit) => hit.target);
}

/** 链上的一跳。 */
export interface ChainStep {
  readonly target: DamageTarget;
  /** 第几跳，从 1 开始。 */
  readonly jump: number;
  readonly from: Vec3Like;
  readonly distance: number;
}

/**
 * 链式筛选：从 `from` 出发逐跳取"最近且没打过"的目标。
 *
 * 只负责选人，不结算伤害、不投状态——状态投给第几跳是玩法决定，由调用方按
 * `jump` 自己判。把这两件事混进内核，正是两份实现分叉的起点。
 */
export function selectChain(
  targets: readonly DamageTarget[],
  from: Vec3Like,
  radius: number,
  jumps: number,
  options: SphereQueryOptions & { readonly excludeIds?: readonly number[] } = {},
): ChainStep[] {
  const skipBuried = options.skipBuried ?? true;
  const perTargetRadius = options.perTargetRadius ?? true;
  const accept = options.accept;
  const visited = new Set<number>(options.excludeIds ?? []);
  const steps: ChainStep[] = [];
  let cursor: Vec3Like = from;
  for (let jump = 1; jump <= jumps; jump++) {
    let best: DamageTarget | null = null;
    let bestDistance = Infinity;
    for (const target of targets) {
      if (visited.has(target.id)) continue;
      if (skipBuried && target.buried === true) continue;
      if (accept !== undefined && !accept(target)) continue;
      const distance = distanceTo(target, cursor);
      const reach = radius + (perTargetRadius ? target.radius : 0);
      if (distance > reach || distance >= bestDistance) continue;
      best = target;
      bestDistance = distance;
    }
    if (best === null) break;
    visited.add(best.id);
    steps.push({ target: best, jump, from: cursor, distance: bestDistance });
    cursor = { x: best.x, y: best.y, z: best.z };
  }
  return steps;
}

/**
 * 第 `jump` 跳的伤害。默认 `falloff = 0.6`（`0.6^jump`）是 legacy 与测试锁定的口径；
 * ECS 侧曾写成 0.75 且从 0 起算，切后端时静默改数值——那类分叉不该由常量各自定义。
 */
export function chainDamage(amount: number, jump: number, falloff = 0.6): number {
  return amount * Math.pow(falloff, jump);
}

/**
 * 推击冲量的水平分量：只给 XZ，先丢 Y 再归一。
 *
 * 不归一化直接乘冲量会让"斜着打"比"正面打"推得更远；零向量/非正冲量返回 null，
 * 免得把 NaN 写进速度。
 */
export function flatKnockback(dir: Vec3Like, impulse: number): { readonly x: number; readonly z: number } | null {
  if (!(impulse > 0)) return null;
  const length = Math.hypot(dir.x, dir.z);
  if (length < 1e-3) return null;
  return { x: (dir.x / length) * impulse, z: (dir.z / length) * impulse };
}