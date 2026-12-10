/**
 * 表面分层契约：所有"贴在地面附近"的面共用一个高度阶梯。
 *
 * 为什么要有这一层：地形网格、基础顶面、楼板、铺装、标线这几张面天然挤在同一个高程上，
 * 差别只有几毫米到几厘米。深度缓冲分不清谁在前，相机一动就互相抢面——表现就是
 * "地板一会儿有一会儿没有"。过去每个消费点自己写一个数字（0.0075 / 0.009 / 0.013 / cap 0.05），
 * 同一张图上四份口径，谁也说不清两张面到底该差多少。
 *
 * 这份契约只回答两件事：
 * 1. **每类面在第几档**（`SURFACE_LAYERS`，相对"地面基准面"，单位米）；
 * 2. **两档之间至少要差多少才不抢面**（`SURFACE_MIN_GAP`）。
 *
 * 它不负责画几何：谁要叠一张面，就从阶梯里取自己那一档，不再自己发明偏移量。
 * 判定用 `coplanarConflicts()`——框架只给判据，层从哪来由产品登记（产品才知道自己画了什么）。
 */

/**
 * 分层阶梯（米，相对地面基准面）。
 *
 * 层级顺序即遮挡关系，步进 0.02m：这是"肉眼看得见一步、又不会读成台阶"的尺度。
 * 只有 `ground` 是基准面本身，其余每一档都必须严格高于/低于相邻档，
 * 否则又会回到"三张面贴在一起"的老问题（`SURFACE_MIN_GAP` 是它的下限）。
 */
export const SURFACE_LAYERS = {
  /** 地体本身：地形网格、地块平台、房间地坪。基准面，不抬升。 */
  ground: 0,
  /** 基础/裙座顶面：必须埋在基准面**以下**，让地面永远盖住它，基础才不会和地面抢面。 */
  footingCap: -0.05,
  /** 铺装外围过渡带（碎石咬边）：比地体高 2cm，压住硬边。 */
  gravel: 0.02,
  /** 硬化铺装（混凝土/沥青/钢板）：比碎石带再高一档，两者常重叠，必须拉开。 */
  pavement: 0.04,
  /** 楼板顶面：室内地坪比室外铺装高一步，是真实构造，也让"地板"成为实体面而不是贴图。 */
  deck: 0.06,
  /**
   * 室内覆面（地毯/地垫/走道条）：铺在楼板上，比楼板再高一档。
   * 它必须单独占一档：地毯是薄面，一旦和楼板共用同一个高度就又会抢面。
   *
   * 0.0725 = 楼板 0.06 与标线 0.085 的正中：两侧各留 0.0125 > `SURFACE_MIN_GAP`。
   * 取正中而不是贴着楼板放 0.072，是因为 `0.072 - 0.06` 在浮点上是 0.011999…，
   * 会被 `coplanarConflicts` 判成"只差 12mm"的抢面档——数字上留余量，判据上就不必写容差。
   */
  rug: 0.0725,
  /** 表层标线（黄虚线/白边线）：最高一档，压在铺装之上。 */
  marking: 0.085,
} as const;

export type SurfaceLayer = keyof typeof SURFACE_LAYERS;

/**
 * 相邻两档的最小间距（米）。低于它，深度缓冲在任何常规 near/far 下都开始抢面。
 * 阶梯的步进（0.02）必须 ≥ 它；`coplanarConflicts()` 的默认容差也取它。
 */
export const SURFACE_MIN_GAP = 0.012;

/** 某层相对基准面的高度（米）。`base` 给出基准面自身的高程（通常是地面/装配体基面）。 */
export function layerY(layer: SurfaceLayer, base = 0): number {
  return base + SURFACE_LAYERS[layer];
}

/** 产品登记的一层实际几何：`id` 用于报错定位，`y` 是这一层的顶面世界高程。 */
export interface SurfaceLevel {
  readonly id: string;
  readonly y: number;
}

export interface SurfaceConflict {
  readonly a: string;
  readonly b: string;
  /** `b.y - a.y`（米），带符号：正数表示 b 在 a 之上。 */
  readonly gap: number;
}

/**
 * 找出彼此靠得太近的两层。
 *
 * 为什么要成对判定而不是"查重复值"：抢面不看是否相等，只看深度差是否落在精度内。
 * 9mm 的铺装贴 0mm 的地面，和完全共面在渲染上是同一件事。
 */
export function coplanarConflicts(
  levels: readonly SurfaceLevel[],
  minGap: number = SURFACE_MIN_GAP,
): SurfaceConflict[] {
  const conflicts: SurfaceConflict[] = [];
  const sorted = levels.slice().sort((a, b) => a.y - b.y || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
  for (let i = 0; i < sorted.length; i++) {
    for (let j = i + 1; j < sorted.length; j++) {
      const gap = sorted[j]!.y - sorted[i]!.y;
      if (gap >= minGap) break;
      conflicts.push({ a: sorted[i]!.id, b: sorted[j]!.id, gap });
    }
  }
  return conflicts;
}