/**
 * 挂点空间管理（通用）：挂点登记、占用、间距避让、越界裁剪。
 *
 * 占位是全场共享的；宿主类别可声明为"独立占位"（只与同类保持间距、不被其它宿主挤占）
 * 或"免边界内缩"（挂点本身贴边界，件可出挑）。本模块不碰件册、不取件、不记账。
 */

export interface AnchorPlacement<H extends string = string> {
  readonly u: number;
  readonly v: number;
  readonly y: number;
  readonly yaw: number;
  readonly host: H;
}

export interface AnchorSpaceOptions<H extends string> {
  /** 每类宿主的默认最小间距。 */
  readonly spacing: Readonly<Record<H, number>>;
  /** 不按件半占地裁边界的宿主（挂点本身贴着边界内沿）。 */
  readonly borderExempt?: readonly H[];
  /** 独立占位宿主：彼此之间按间距避让，不与其它宿主共享占位。 */
  readonly independent?: readonly H[];
}

interface Placed {
  readonly u: number;
  readonly v: number;
  readonly r: number;
}

export class AnchorSpace<H extends string = string> {
  private readonly pools = new Map<H, AnchorPlacement<H>[]>();
  private readonly taken: Placed[] = [];
  /** 独立占位宿主的已占记录：只与同类之间算间距。 */
  private readonly independentTaken = new Map<H, Set<Placed>>();

  constructor(
    private readonly half: { readonly u: number; readonly v: number },
    private readonly options: AnchorSpaceOptions<H>,
  ) {}

  /** 登记一个候选挂点；出边界的直接丢。 */
  anchor(host: H, u: number, v: number, y: number, yaw = 0): void {
    if (Math.abs(u) > this.half.u || Math.abs(v) > this.half.v) return;
    const pool = this.pools.get(host) ?? [];
    pool.push({ u, v, y, yaw, host });
    this.pools.set(host, pool);
  }

  /** 该宿主当前登记了多少挂点。 */
  anchorCount(host: H): number {
    return this.pools.get(host)?.length ?? 0;
  }

  /** 该宿主当前还剩多少挂点。 */
  anchorRemaining(host: H): number {
    return this.pools.get(host)?.length ?? 0;
  }

  /**
   * 取一个还没被占的挂点，找不到返回 undefined（调用方记账，不要硬塞）。
   * `radius` 是件自身的半占地；未登记 `borderExempt` 的宿主会在"点 + 半占地"越界时跳过。
   */
  takeAnchor(host: H, minDist: number = this.options.spacing[host], radius = 0): AnchorPlacement<H> | undefined {
    const pool = this.pools.get(host);
    if (!pool || pool.length === 0) return undefined;
    const borderExempt = this.options.borderExempt?.includes(host) ?? false;
    const independent = this.options.independent?.includes(host) ?? false;
    const ownTaken = independent ? this.independentTaken.get(host) : undefined;
    for (let i = 0; i < pool.length; i += 1) {
      const candidate = pool[i]!;
      if (!borderExempt && (Math.abs(candidate.u) + radius > this.half.u || Math.abs(candidate.v) + radius > this.half.v)) {
        continue;
      }
      const free = independent
        ? (ownTaken ? [...ownTaken] : []).every(
            (other) => Math.hypot(candidate.u - other.u, candidate.v - other.v) >= minDist,
          )
        : this.taken.every((other) => Math.hypot(candidate.u - other.u, candidate.v - other.v) >= minDist);
      if (!free) continue;
      pool.splice(i, 1);
      const placed: Placed = { u: candidate.u, v: candidate.v, r: minDist };
      this.taken.push(placed);
      if (independent) {
        const set = this.independentTaken.get(host) ?? new Set<Placed>();
        set.add(placed);
        this.independentTaken.set(host, set);
      }
      return { ...candidate, host };
    }
    return undefined;
  }
}