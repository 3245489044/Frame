/**
 * 网格空地：极大空矩形枚举与占位标记（柱状图法）。
 *
 * 用途：在一张已经"涂黑"了占用格的栅格上，找出面积最大的若干块空矩形。
 * 典型场景是地块规划——房间、门位、关键点各自压成禁区之后，剩下的空地才是能盖楼的候选。
 *
 * 纯计算：只吃布尔栅格，不碰 THREE、不碰布局配置；坐标单位是"格"。
 */

/** 格坐标矩形（x/z 为左上角，w/d 为格数）。 */
export interface GridRect {
  readonly x: number;
  readonly z: number;
  readonly w: number;
  readonly d: number;
}

/**
 * 枚举极大空矩形，按面积从大到小返回；只返回 w ≥ minW 且 d ≥ minD 的。
 *
 * 做法是柱状图法：逐行把"上方连续空格高度"累成直方图，用单调栈求每个位置能扩到的左右边界，
 * 再剔除被其它矩形完全包含的那些（只留极大块）。复杂度 O(width × depth)。
 */
export function maximalFreeRects(
  occupied: readonly (readonly boolean[])[],
  width: number,
  depth: number,
  minW: number,
  minD: number,
): GridRect[] {
  const heights = new Array<number>(width).fill(0);
  const found: GridRect[] = [];
  for (let z = 0; z < depth; z++) {
    const row = occupied[z];
    for (let x = 0; x < width; x++) heights[x] = row[x] ? 0 : heights[x] + 1;
    const stack: number[] = [];
    for (let x = 0; x <= width; x++) {
      const h = x === width ? 0 : heights[x];
      while (stack.length > 0 && heights[stack[stack.length - 1]] >= h) {
        const index = stack.pop() as number;
        const left = stack.length > 0 ? stack[stack.length - 1] + 1 : 0;
        const rectH = heights[index];
        const rectW = x - left;
        if (rectW >= minW && rectH >= minD) found.push({ x: left, z: z - rectH + 1, w: rectW, d: rectH });
      }
      stack.push(x);
    }
  }
  // 去掉被其它矩形包含的那些，只留「极大空块」。
  const kept: GridRect[] = [];
  for (const rect of found) {
    const contained = found.some(
      (other) =>
        other !== rect &&
        other.x <= rect.x &&
        other.z <= rect.z &&
        other.x + other.w >= rect.x + rect.w &&
        other.z + other.d >= rect.z + rect.d &&
        (other.w * other.d > rect.w * rect.d ||
          (other.w * other.d === rect.w * rect.d && (other.x < rect.x || other.z < rect.z))),
    );
    if (!contained) kept.push(rect);
  }
  return kept.sort((a, b) => b.w * b.d - a.w * a.d);
}

/**
 * 在栅格上把一块矩形涂成占用（按数组下标裁剪，越界部分忽略）。
 * `originX/originZ` 是该栅格左上角在全局格坐标里的位置，矩形用全局坐标传入。
 */
export function markGridRect(
  occupied: boolean[][],
  rect: GridRect,
  originX: number,
  originZ: number,
  width: number,
  depth: number,
): void {
  for (let z = rect.z - originZ; z < rect.z - originZ + rect.d; z++) {
    for (let x = rect.x - originX; x < rect.x - originX + rect.w; x++) {
      if (z < 0 || z >= depth || x < 0 || x >= width) continue;
      occupied[z][x] = true;
    }
  }
}
