/**
 * 板片铺排算子：沿 u 排、沿 v 排、按模件尺寸铺满一块矩形。
 *
 * 只出**局部落位**（u / v / y / 局部朝向 / 俯仰），不带模型 id、不带语义角色：
 * 同一个算子既服务于外墙板、梁、女儿墙，也服务于屋面板与地面板带。
 *
 * 两处容易写错的算术，这里各只留一份：
 * - 铺满时按模件尺寸**取整到整数跨**（`round`），跨宽 = 铺满长度 / 跨数；
 *   直接把模件尺寸当步长会留下最后一条缝或让最后一块叠出去。
 * - 单坡：行心的 y 随坡度抬升，同时给该行打 `pitch = -slope`。
 *   `rotation.x` 取正时 +v 端**下沉**，所以"往 +v 抬升"必须传负角；
 *   行心不跟着抬，接缝就会错开半个升高量，整片屋面变锯齿。
 */

import type { LocalPoint, Size2 } from "./frame.js";

export interface PanelPlacement {
  readonly u: number;
  readonly v: number;
  readonly y: number;
  readonly yawLocal: number;
  /** 绕局部 u 轴的俯仰（弧度）；正值 = +v 端下沉。 */
  readonly pitch?: number;
}

export interface RowPanelsOptions {
  /** 第一跨的起点（u）。 */
  readonly from: number;
  readonly count: number;
  /** 跨宽（标称模件长度）。 */
  readonly step: number;
  /** 行所在的 v。 */
  readonly v: number;
  readonly y: number;
  readonly yawLocal: number;
  /**
   * 沿 u 的取点口径：`"center"`（默认）落在跨心，`"node"` 落在结构线（from + i×step）。
   * 面材（墙板/板片）用跨心，柱/梁这类结构件用节点线；两者差半个模数，混用会把柱子塞进墙里。
   */
  readonly align?: "center" | "node";
}

/** 沿 u 排一列板：默认 u = from + (i + 0.5) × step，v 固定；`align:"node"` 则去掉半跨偏移。 */
export function rowPanels(options: RowPanelsOptions): PanelPlacement[] {
  const offset = options.align === "node" ? 0 : 0.5;
  const out: PanelPlacement[] = [];
  for (let index = 0; index < options.count; index++) {
    out.push({
      u: options.from + (index + offset) * options.step,
      v: options.v,
      y: options.y,
      yawLocal: options.yawLocal,
    });
  }
  return out;
}

export interface ColumnPanelsOptions {
  /** 列所在的 u。 */
  readonly u: number;
  /** 第一跨的起点（v）。 */
  readonly from: number;
  /** 要铺满的 v 方向长度。 */
  readonly depth: number;
  /** 跨数；不足 1 按 1 处理。 */
  readonly count: number;
  readonly y: number;
  readonly yawLocal: number;
}

/** 沿 v 排一列板：把 depth **均分**成 count 跨（跨宽 = depth / count，不是标称模件长度）。 */
export function columnPanels(options: ColumnPanelsOptions): PanelPlacement[] {
  const count = Math.max(1, Math.floor(options.count));
  const step = options.depth / count;
  const out: PanelPlacement[] = [];
  for (let index = 0; index < count; index++) {
    out.push({
      u: options.u,
      v: options.from + (index + 0.5) * step,
      y: options.y,
      yawLocal: options.yawLocal,
    });
  }
  return out;
}

export interface GridPanelsOptions {
  readonly center: LocalPoint;
  readonly y: number;
  /** 要铺满的 u 方向长度（不含挑檐）。 */
  readonly width: number;
  /** 要铺满的 v 方向长度（不含挑檐）。 */
  readonly depth: number;
  /** 模件未旋转尺寸 `[沿 u, 沿 v]`。 */
  readonly moduleSize: Size2;
  /** 四边挑檐（米），默认 0.2；铺地面板带时传 0。 */
  readonly overhang?: number;
  /** 单坡：每行沿 v 抬 tan(slope)，并给该行打 `pitch = -slope`。 */
  readonly slope?: number;
  /**
   * 片数预算：超了就压成"一条板带"（单排 + 收窄），宁可窄也不叠瓦。
   * 缺省不设上限。
   */
  readonly maxTiles?: number;
  /**
   * 枚举顺序：`"u"`（先 u 后 v，默认）或 `"v"`（先 v 后 u）。
   * 产出顺序会影响调用方按序号生成的稳定 id，所以显式给，不靠调用方自己再排一次。
   */
  readonly order?: "u" | "v";
}

/** 按模件尺寸铺满 width × depth（可挑檐、可单坡、可限片数）。 */
export function gridPanels(options: GridPanelsOptions): PanelPlacement[] {
  const overhang = options.overhang ?? 0.2;
  const spanU = options.width + overhang * 2;
  const spanV = options.depth + overhang * 2;
  const tileU = options.moduleSize[0];
  const tileV = options.moduleSize[1];
  let countU = Math.max(1, Math.round(spanU / tileU));
  let countV = Math.max(1, Math.round(spanV / tileV));
  if (options.maxTiles !== undefined && countU * countV > options.maxTiles) {
    countU = Math.min(countU, Math.max(1, options.maxTiles));
    countV = 1;
  }
  const stepU = spanU / countU;
  const stepV = spanV / countV;
  const slope = options.slope ?? 0;
  const pitch = slope === 0 ? undefined : -slope;

  const out: PanelPlacement[] = [];
  const emitRow = (rowIndex: number): void => {
    for (let columnIndex = 0; columnIndex < countU; columnIndex++) {
      out.push({
        u: options.center.u - spanU / 2 + (columnIndex + 0.5) * stepU,
        v: options.center.v - spanV / 2 + (rowIndex + 0.5) * stepV,
        // 行心 y 跟着坡度走，否则每行各倾各的、接缝处错开半个升高量。
        y: options.y + rowIndex * stepV * Math.tan(slope),
        yawLocal: 0,
        ...(pitch === undefined ? {} : { pitch }),
      });
    }
  };

  if ((options.order ?? "u") === "v") {
    for (let rowIndex = 0; rowIndex < countV; rowIndex++) emitRow(rowIndex);
  } else {
    for (let columnIndex = 0; columnIndex < countU; columnIndex++) {
      for (let rowIndex = 0; rowIndex < countV; rowIndex++) {
        out.push({
          u: options.center.u - spanU / 2 + (columnIndex + 0.5) * stepU,
          v: options.center.v - spanV / 2 + (rowIndex + 0.5) * stepV,
          y: options.y + rowIndex * stepV * Math.tan(slope),
          yawLocal: 0,
          ...(pitch === undefined ? {} : { pitch }),
        });
      }
    }
  }
  return out;
}
