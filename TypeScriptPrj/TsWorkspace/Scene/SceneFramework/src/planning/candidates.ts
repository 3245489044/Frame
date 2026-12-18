/**
 * 栅格候选算子（通用）：占地外扩取整、朝向枚举、贴角 / 偏置候选偏移、分组切片与亲和排序。
 *
 * 全部纯函数：不读包表、不取随机、不写外部状态；「哪个包具备某角色」由调用方以谓词注入。
 * 栅格涂写与布局引擎相关的入口留在调用方（由具体栅格库承接）。
 */

/** 占地（米）外扩余量后向上取整成格档。 */
export function footprintCells(
  footprint: { readonly w: number; readonly d: number },
  marginM: number,
  cell: number,
): { readonly w: number; readonly d: number } {
  return {
    w: Math.ceil((footprint.w + marginM * 2) / cell),
    d: Math.ceil((footprint.d + marginM * 2) / cell),
  };
}

/** 单朝向格位尺寸；`yaw` 为四分之一转角，换轴时宽深对调。 */
export interface CellOrientation {
  readonly w: number;
  readonly d: number;
  readonly yaw: number;
}

/**
 * 枚举朝向中能放进目标空地矩形的格位朝向；格位尺寸按世界轴取。
 * 过滤口径：朝向格位宽 ≤ 空地宽且深 ≤ 空地深。
 */
export function enumerateOrientations(
  size: { readonly w: number; readonly d: number },
  yaws: readonly number[],
  free: { readonly w: number; readonly d: number },
  footprintAtYaw: (size: readonly [number, number], yaw: number) => readonly [number, number],
): CellOrientation[] {
  return yaws
    .map((yaw) => {
      const [w, d] = footprintAtYaw([size.w, size.d], yaw);
      return { w, d, yaw };
    })
    .filter((orientation) => orientation.w <= free.w && orientation.d <= free.d);
}

/** 沿一根轴的贴角偏移候选：尺寸与跨度相等时只落中（偏移 0）；否则取两端点。 */
export function edgeOffsets(span: number, size: number): readonly number[] {
  return span === size ? [0] : [0, span - size];
}

/** 垂直轴偏置带派生候选偏移：取下界 / 中值 / 上界三点；水平分量沿用声明偏移。 */
export function biasOffsets(
  base: { readonly u: number; readonly v: number },
  bias: readonly [number, number],
): readonly { readonly u: number; readonly v: number }[] {
  const [biasMin, biasMax] = bias;
  const mid = (biasMin + biasMax) / 2;
  return [biasMin, mid, biasMax].map((v) => ({ u: base.u, v: base.v + v }));
}

/** 把序列按固定步长顺序切片分组；多余条目进下一组，槽位多于条目时槽位留空。 */
export function sliceGroups<T>(list: readonly T[], groupSize: number): readonly T[][] {
  if (groupSize <= 0) return [list.slice()];
  const groups: T[][] = [];
  for (let start = 0; start < list.length; start += groupSize) {
    groups.push(list.slice(start, start + groupSize));
  }
  return groups;
}

/** 分组条目抽象：只要能取到分组键（如包 id）即可做亲和排序。 */
export interface GroupableEntry {
  readonly pack: string;
}

/**
 * 组内亲和排序（纯函数、确定性）：把满足 `isPrimary` 的条目稳定提到组首，
 * 其余保持原相对次序。排序稳定、不取随机，同一输入序列得到同一归簇结果。
 */
export function affinitiveOrder<T extends GroupableEntry>(
  entries: readonly T[],
  isPrimary: (entry: T) => boolean,
): readonly T[] {
  const primary: T[] = [];
  const rest: T[] = [];
  for (const entry of entries) {
    if (isPrimary(entry)) primary.push(entry);
    else rest.push(entry);
  }
  return [...primary, ...rest];
}

/** 亲和归簇分组：先按步长切片，再对每组做亲和排序；分组边界与 `sliceGroups` 一致。 */
export function affinityGroups<T extends GroupableEntry>(
  list: readonly T[],
  groupSize: number,
  isPrimary: (entry: T) => boolean,
): readonly (readonly T[])[] {
  return sliceGroups(list, groupSize).map((group) => affinitiveOrder(group, isPrimary));
}