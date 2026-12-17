/**
 * 区域三角裁剪：把三角形裁到"区域内"，而不是"重心在区域内就整片留、否则整片丢"。
 *
 * 做法：三个角有里有外时，把在外侧的角沿"内角→外角"这条边二分到边界上（保留内侧
 * 端点，宁可少半毫米也不越过轮廓）；三个角全在外、但重心在内的窄格，按中点四分成
 * 4 个小三角再看一层。相邻面共享的那条边会二分出同一个交点，所以边长不同的两块地
 * 之间不会露出缝。
 *
 * 区域谓词 `inside` 与边界抬升重采 `resampleY` 由调用方注入；模块不绑定具体地形来源。
 */

/** 三维点（x/z 参与区域判定，y 为抬升量）。 */
export interface ClipPoint {
  readonly x: number;
  readonly y: number;
  readonly z: number;
}

/** 二分到边界的迭代次数：10 次 = 格长的 1/1024，远小于格距本身。 */
const BISECT_STEPS = 10;

/** 退化面积拦截阈值：两个外角被拉到同一交点时挡住零面积面。 */
const DEGENERATE_AREA = 1e-6;

const lerpPoint = (a: ClipPoint, b: ClipPoint, t: number): ClipPoint => ({
  x: a.x + (b.x - a.x) * t,
  y: a.y + (b.y - a.y) * t,
  z: a.z + (b.z - a.z) * t,
});

/** 在 "内点 a → 外点 b" 上找边界点，返回靠内侧那一端。 */
const boundaryOf = (
  a: ClipPoint,
  b: ClipPoint,
  inside: (x: number, z: number) => boolean,
): ClipPoint => {
  let lo = 0;
  let hi = 1;
  for (let step = 0; step < BISECT_STEPS; step += 1) {
    const mid = (lo + hi) / 2;
    const point = lerpPoint(a, b, mid);
    if (inside(point.x, point.z)) lo = mid;
    else hi = mid;
  }
  return lerpPoint(a, b, lo);
};

/**
 * 把三角形 (a,b,c) 裁到 `inside` 区域后逐片交出，交给调用方去生成顶点。
 *
 * `resampleY` 用于把二分出的边界点的抬升重采一次：它落在原顶点之间，直接线性插值
 * 会让贴地面在边界处偏离地形几个厘米。
 */
export function clipTriangleToRegion(
  a: ClipPoint,
  b: ClipPoint,
  c: ClipPoint,
  inside: (x: number, z: number) => boolean,
  resampleY: (x: number, z: number) => number,
  emit: (p0: ClipPoint, p1: ClipPoint, p2: ClipPoint) => void,
  depth = 0,
): void {
  const points: readonly [ClipPoint, ClipPoint, ClipPoint] = [a, b, c];
  const flags = points.map((point) => inside(point.x, point.z));
  const insideCount = flags.filter(Boolean).length;

  if (insideCount === 3) {
    emit(a, b, c);
    return;
  }

  if (insideCount === 0) {
    const mx = (a.x + b.x + c.x) / 3;
    const mz = (a.z + b.z + c.z) / 3;
    // 重心也在外：整块在外，直接丢——绝大多数岛外格走到这里就结束。
    if (!inside(mx, mz)) return;
    // 重心在内、三角全在外：窄到一格都装不下的小凸角，按中点四分成 4 片再看。
    if (depth >= 2) {
      emit(a, b, c);
      return;
    }
    const ab = lerpPoint(a, b, 0.5);
    const bc = lerpPoint(b, c, 0.5);
    const ca = lerpPoint(c, a, 0.5);
    clipTriangleToRegion(a, ab, ca, inside, resampleY, emit, depth + 1);
    clipTriangleToRegion(ab, b, bc, inside, resampleY, emit, depth + 1);
    clipTriangleToRegion(ca, bc, c, inside, resampleY, emit, depth + 1);
    clipTriangleToRegion(ab, bc, ca, inside, resampleY, emit, depth + 1);
    return;
  }

  // 有里有外：外侧的角沿"最近的角"那条边拉到边界上。
  const snapped = points.map((point, index) => {
    if (flags[index]) return point;
    // 找一条两端一内一外的边，必要时经过一个内角中转（三格里只有一个内角时）。
    const anchor = points[(index + 1) % 3];
    const anchorInside = inside(anchor.x, anchor.z);
    const other = points[(index + 2) % 3];
    const target = anchorInside ? anchor : other;
    const edge = boundaryOf(target, point, inside);
    return { x: edge.x, y: resampleY(edge.x, edge.z), z: edge.z };
  });

  const [p0, p1, p2] = snapped;
  // 两个外角被拉到同一个交点会退化成一条线，先挡掉，免得交出一个零面积面。
  const area =
    (p1.x - p0.x) * (p2.z - p0.z) - (p2.x - p0.x) * (p1.z - p0.z);
  if (Math.abs(area) < DEGENERATE_AREA) return;
  emit(p0, p1, p2);
}
