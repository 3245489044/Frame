/**
 * 立面开间编排：一面墙分成若干跨，决定每跨是实墙、窗还是门。
 *
 * 只出"每跨是什么"，不出模型、不算尺寸、不碰 THREE：
 * 模型 id 与碰撞开关由产品侧按 kind 映射（这是内容，不是几何）。
 *
 * 约定：
 * - 一扇立面只有**一扇门**（`doorBay`），也可以没有门；
 * - 窗跨最多占非门跨的 `maxWindowRatio`，避免整面墙都开成窗；
 * - 随机抽取只消费调用方给的那条流，调用方负责按"立面"派生独立种子
 *   （加一扇窗不会重排别的立面）。
 */

export type FacadeBayKind = "solid" | "window" | "door";

export interface FacadeBay {
  /** 跨序号（0 起，沿 u 或 v）。 */
  readonly index: number;
  readonly kind: FacadeBayKind;
}

export interface FacadeBayOptions {
  readonly bays: number;
  /** 门所在的跨序号；`null` / 缺省 = 这面墙没有门。 */
  readonly doorBay?: number | null;
  /** 每跨抽窗的概率，默认 0.3。 */
  readonly windowChance?: number;
  /** 窗跨最多占非门跨的比例，默认 0.6。 */
  readonly maxWindowRatio?: number;
  readonly rng: () => number;
}

/**
 * 逐跨编排立面。
 *
 * 消费随机流的顺序是"每跨一次、门跨不抽"：调用方把同一份 rng 传给多面墙会互相顺移，
 * 所以每条立面要用自己的派生流。
 */
export function planFacadeBays(options: FacadeBayOptions): FacadeBay[] {
  const bays = Math.max(0, Math.floor(options.bays));
  const doorBay = options.doorBay ?? null;
  const windowChance = options.windowChance ?? 0.3;
  const maxWindowRatio = options.maxWindowRatio ?? 0.6;
  const maxWindows = Math.floor((bays - (doorBay === null ? 0 : 1)) * maxWindowRatio);

  const baysOut: FacadeBay[] = [];
  let windows = 0;
  for (let index = 0; index < bays; index++) {
    if (doorBay === index) {
      baysOut.push({ index, kind: "door" });
      continue;
    }
    const wantWindow = options.rng() < windowChance && windows < maxWindows;
    if (wantWindow) windows++;
    baysOut.push({ index, kind: wantWindow ? "window" : "solid" });
  }
  return baysOut;
}
