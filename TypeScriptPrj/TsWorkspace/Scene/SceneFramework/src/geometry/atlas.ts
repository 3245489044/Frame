/**
 * UV 图集槽位排布 —— 引擎无关纯计算。
 *
 * 现状缺 UV 布局工具：没有接缝规划、图集打包与 UV 重投影，细节贴图易拉伸错位。
 * 本模块先把「待打包矩形 → 图集槽位」的排布拆成纯计算协议：shelf（行式）打包，
 * 输出每个矩形在归一化 [0,1] 图集内的 UV 槽位；适配器/写端后续把网格 UV 重投影进槽位。
 *
 * v1 未含：接缝规划、逐岛重投影、旋转打包、图集容量装箱失败回退；本模块只做矩形排布
 * 与重叠探针，不创建 THREE 对象，也不改写任何网格 UV。
 *
 * 本轮已补：`packAtlasRotating` 允许矩形 90° 旋转后再 shelf 装箱（窄容量下多容纳），
 * 与 `packAtlas` 同口径归一化；旋转名单 `rotated` 供重投影端决定岛 UV 是否转向。
 * 仍不含：接缝规划（见 `geometry/uv.ts` 的接缝边标记）、逐岛重投影写回顶点属性。
 */

/** 待打包矩形：宽高单位任意（相对值即可），id 唯一可追溯。 */
export interface AtlasRect {
  readonly id: string;
  readonly width: number;
  readonly height: number;
}

/** 已排布槽位：归一化 UV 矩形 [u0, v0, u1, v1]，u0<u1、v0<v1。 */
export interface AtlasSlot {
  readonly id: string;
  readonly u0: number;
  readonly v0: number;
  readonly u1: number;
  readonly v1: number;
}

export interface AtlasPackResult {
  readonly slots: readonly AtlasSlot[];
  /** 未归一化排版总宽（所有行宽的最大值）。 */
  readonly totalWidth: number;
  /** 未归一化排版总高（各行高之和）。 */
  readonly totalHeight: number;
  /** 超出容量上限的矩形 id（v1 仅记录，不阻断排布）。 */
  readonly overflow: readonly string[];
}

/**
 * 旋转打包结果：在 `AtlasPackResult` 之上补一份「转 90° 才装入」的矩形 id。
 *
 * 字段是追加的，消费 `AtlasPackResult` 的下游无需改动；重投影端按该名单对岛 UV 走
 * `projectIslandToSlot(..., rotate = true)`，同名单缺失即按原向映射。
 */
export interface AtlasRotatingPackResult extends AtlasPackResult {
  /** 经过 90° 旋转后才放入的矩形 id（升序按放置顺序）。 */
  readonly rotated: readonly string[];
}

/** 图集层错误：稳定 code，供上层门禁/诊断归类。 */
export class AtlasError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

/** 待打包矩形表的统一校验（packAtlas / packAtlasRotating 共用同一口径）。 */
function assertRects(rects: readonly AtlasRect[]): void {
  if (!Array.isArray(rects)) {
    throw new AtlasError("atlas/invalid-input", "图集矩形表必须是数组");
  }
  const seen = new Set<string>();
  for (const rect of rects) {
    if (typeof rect.id !== "string" || rect.id.trim() === "") {
      throw new AtlasError("atlas/invalid-rect", "矩形 id 不能为空", { rect });
    }
    if (seen.has(rect.id)) {
      throw new AtlasError("atlas/duplicate-rect", `矩形 id 重复: ${rect.id}`, { id: rect.id });
    }
    seen.add(rect.id);
    if (typeof rect.width !== "number" || typeof rect.height !== "number" || rect.width <= 0 || rect.height <= 0) {
      throw new AtlasError("atlas/invalid-rect", `矩形 ${rect.id} 宽高必须为正数`, { id: rect.id, rect });
    }
  }
}

interface PlacedRect {
  readonly id: string;
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

/** 判断两个归一化 UV 矩形是否重叠；边界相切（一边贴着另一边）不算重叠。 */
export function rectsOverlap(a: AtlasSlot, b: AtlasSlot): boolean {
  return a.u0 < b.u1 && b.u0 < a.u1 && a.v0 < b.v1 && b.v0 < a.v1;
}

/**
 * shelf 行式打包：矩形按高度降序稳定排序（同高保持输入顺序），逐行累加宽度，
 * 超出当前行宽即换行；最后按排版总宽/总高归一化到图集 [0,1]。
 *
 * @param rects 待打包矩形表。
 * @param options.maxWidth/maxHeight 可选容量上限（与矩形同单位）；超出记入 overflow。
 */
export function packAtlas(
  rects: readonly AtlasRect[],
  options: { readonly maxWidth?: number; readonly maxHeight?: number } = {},
): AtlasPackResult {
  assertRects(rects);

  const order = rects.map((rect, index) => ({ rect, index }));
  order.sort((a, b) => b.rect.height - a.rect.height || a.index - b.index);

  const placed: PlacedRect[] = [];
  const overflow: string[] = [];
  const maxWidth = options.maxWidth;
  const maxHeight = options.maxHeight;

  let rowX = 0;
  let rowY = 0;
  let rowHeight = 0;
  let totalWidth = 0;

  for (const { rect } of order) {
    if (rowX + rect.width > (maxWidth ?? Number.POSITIVE_INFINITY) && placed.length > 0) {
      rowY += rowHeight;
      rowX = 0;
      rowHeight = 0;
    }
    placed.push({ id: rect.id, x: rowX, y: rowY, width: rect.width, height: rect.height });
    rowX += rect.width;
    rowHeight = Math.max(rowHeight, rect.height);
    totalWidth = Math.max(totalWidth, rowX);
    if (maxHeight !== undefined && rowY + rect.height > maxHeight) overflow.push(rect.id);
  }
  const totalHeight = rowY + rowHeight;
  if (maxWidth !== undefined && totalWidth > maxWidth) {
    for (const p of placed) if (p.x + p.width > maxWidth) overflow.push(p.id);
  }

  const normW = totalWidth > 0 ? totalWidth : 1;
  const normH = totalHeight > 0 ? totalHeight : 1;
  const slots: AtlasSlot[] = placed.map((p) => ({
    id: p.id,
    u0: p.x / normW,
    v0: p.y / normH,
    u1: (p.x + p.width) / normW,
    v1: (p.y + p.height) / normH,
  }));

  return { slots, totalWidth, totalHeight, overflow: [...new Set(overflow)] };
}

/**
 * 允许 90° 旋转的 shelf 打包。
 *
 * 排序：长边降序（同长边按原高降序、同高按下标）——旋转后长短边会互换，按长边排序让大块先占位。
 * 放置：
 * 1. 当前行能横放 → 原向放入（能横放就不转，保证与 `packAtlas` 的排布尽量一致）；
 * 2. 当前行横放不下、竖放（宽高互换）放得下 → 旋转放入并记入 `rotated`；
 * 3. 当前行两种都放不下 → 换行后按同一顺序重试；
 * 4. 换行后仍放不下（两个方向都超容量）→ 按原向落位并记入 `overflow`，与 `packAtlas` 同口径
 *    「只记录不阻断」。
 *
 * 归一化与 `packAtlas` 完全一致（按排版总宽/总高归一化到 [0,1]）。
 *
 * @param rects    待打包矩形表（id 唯一、宽高为正）。
 * @param capacity 行宽（图集容量的单边长度），必须为正有限数。
 */
export function packAtlasRotating(
  rects: readonly AtlasRect[],
  capacity: number,
): AtlasRotatingPackResult {
  assertRects(rects);
  if (typeof capacity !== "number" || !Number.isFinite(capacity) || capacity <= 0) {
    throw new AtlasError("atlas/invalid-capacity", "图集容量必须是正有限数", { capacity });
  }

  const order = rects.map((rect, index) => ({ rect, index }));
  order.sort(
    (a, b) =>
      Math.max(b.rect.width, b.rect.height) - Math.max(a.rect.width, a.rect.height) ||
      b.rect.height - a.rect.height ||
      a.index - b.index,
  );

  const placed: PlacedRect[] = [];
  const rotated: string[] = [];
  const overflow: string[] = [];

  let rowX = 0;
  let rowY = 0;
  let rowHeight = 0;
  let totalWidth = 0;

  const fitInRow = (width: number): boolean => rowX + width <= capacity;
  const newRow = (): void => {
    rowY += rowHeight;
    rowX = 0;
    rowHeight = 0;
  };

  for (const { rect } of order) {
    let width = rect.width;
    let height = rect.height;
    let turned = false;

    if (!fitInRow(width)) {
      if (rect.width !== rect.height && fitInRow(rect.height)) {
        width = rect.height;
        height = rect.width;
        turned = true;
      } else if (placed.length > 0) {
        newRow();
        if (fitInRow(rect.width)) {
          // 换行后原向即可放置，保持原向。
        } else if (rect.width !== rect.height && fitInRow(rect.height)) {
          width = rect.height;
          height = rect.width;
          turned = true;
        } else {
          overflow.push(rect.id);
        }
      } else {
        // 首块且两个方向都超容量：原向落位并记溢出。
        overflow.push(rect.id);
      }
    }

    placed.push({ id: rect.id, x: rowX, y: rowY, width, height });
    if (turned) rotated.push(rect.id);
    rowX += width;
    rowHeight = Math.max(rowHeight, height);
    totalWidth = Math.max(totalWidth, rowX);
  }

  const totalHeight = rowY + rowHeight;
  const normW = totalWidth > 0 ? totalWidth : 1;
  const normH = totalHeight > 0 ? totalHeight : 1;

  const slots: AtlasSlot[] = placed.map((p) => ({
    id: p.id,
    u0: p.x / normW,
    v0: p.y / normH,
    u1: (p.x + p.width) / normW,
    v1: (p.y + p.height) / normH,
  }));

  return { slots, totalWidth, totalHeight, overflow: [...new Set(overflow)], rotated };
}
