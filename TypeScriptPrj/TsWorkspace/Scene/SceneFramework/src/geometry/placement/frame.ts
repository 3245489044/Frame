/**
 * 几何内核 · 落位坐标系（P0 通用算法原语）。
 *
 * 统一约定：
 * - 地块局部平面坐标 `(u, v)`，`u` 沿面宽、`v` 沿进深；`y` 为世界标高。
 * - 边 `RoofEdge` 用 `(axis, fixed, start, end, outward)` 描述：`axis='u'` 表示边沿 u 方向延伸、
 *   `fixed` 为 v 坐标；`axis='v'` 反之。`start` 是沿边坐标（始终 `start < end`）。
 * - yaw 口径与既有装配器一致：yaw=0 时局部 +u→世界 +u、局部 +v→世界 +v；
 *   yaw 绕 Y 旋转，`atan2(-dv, du)` 把世界方向 (du,dv) 换算为 yaw。
 *
 * 所有算法纯函数、零 THREE、零随机。
 */

export interface Vec2 {
  readonly u: number;
  readonly v: number;
}

/** 一次构件落位的最小坐标系。 */
export interface PlacementFrame {
  readonly u: number;
  readonly v: number;
  readonly y: number;
  readonly yaw: number;
  /** 绕局部 u 轴的俯仰（坡面 / 斜脊用）；平面构件缺省。 */
  readonly pitch?: number;
}

/** 有向建筑边：axis='u' 时沿 u 从 start 到 end，fixed 为 v；axis='v' 时沿 v，fixed 为 u。 */
export interface RoofEdge {
  readonly id: string;
  readonly axis: 'u' | 'v';
  readonly fixed: number;
  readonly start: number;
  readonly end: number;
  readonly outward: -1 | 1;
  readonly level?: number;
}

export function edgeLength(edge: RoofEdge): number {
  return Math.max(0, edge.end - edge.start);
}

/** 边上局部坐标 s（[start,end]）与向外偏移 out → 平面点。out 正为朝外。 */
export function edgePoint(edge: RoofEdge, s: number, out = 0): Vec2 {
  if (edge.axis === 'u') return { u: s, v: edge.fixed + edge.outward * out };
  return { u: edge.fixed + edge.outward * out, v: s };
}

/** 边的世界朝向角（外法向朝向 +u/v/± 对应的 yaw）。 */
export function edgeYaw(edge: RoofEdge): number {
  if (edge.axis === 'u') return edge.outward > 0 ? 0 : Math.PI;
  return edge.outward > 0 ? Math.PI / 2 : -Math.PI / 2;
}

/** 边 → 落位坐标系：沿边弧长 s、向外偏移 out、标高 y。 */
export function edgeFrame(edge: RoofEdge, s: number, out: number, y: number, pitch?: number): PlacementFrame {
  const p = edgePoint(edge, s, out);
  return pitch === undefined
    ? { u: p.u, v: p.v, y, yaw: edgeYaw(edge) }
    : { u: p.u, v: p.v, y, yaw: edgeYaw(edge), pitch };
}

/** 平面方向向量 → yaw（局部 +u 对齐该方向）。 */
export function yawOfDirection(direction: Vec2): number {
  return Math.atan2(-direction.v, direction.u);
}