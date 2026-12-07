/**
 * UV 图集槽位排布 —— 引擎无关纯计算。
 *
 * 现状缺 UV 布局工具：没有接缝规划、图集打包与 UV 重投影，细节贴图易拉伸错位。
 * 本模块先把「待打包矩形 → 图集槽位」的排布拆成纯计算协议：shelf（行式）打包，
 * 输出每个矩形在归一化 [0,1] 图集内的 UV 槽位；适配器/写端后续把网格 UV 重投影进槽位。
 *
 * v1 未含：接缝规划、逐岛重投影、旋转打包、图集容量装箱失败回退；本模块只做矩形排布
 * 与重叠探针，不创建 THREE 对象，也不改写任何网格 UV。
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
