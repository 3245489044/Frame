/**
 * 2D 俯视布局视图（MapVizKit，纯 Canvas 2D，不引 three）。
 *
 * 消费中立布局子集 `TopdownLayout`：房间矩形、墙段、道具落位、锚点类别、场地边界。
 * 视图层不反推布局几何、不调世界生成器；缺布局由调用方给占位，不在此造假图。
 *
 * 挂载约定：`mountTopdown(container, layout)` 创建画布并返回句柄；
 * `dispose()` 释放画布与引用，几何 / 材质所有权随句柄回收。
 */

import type { TopdownLayout, TopdownRect } from '../contract/layout.js';

/** 俯视视图句柄。 */
export interface TopdownHandle {
  /** 挂载画布。 */
  readonly canvas: HTMLCanvasElement;
  /** 释放画布与引用。 */
  dispose: () => void;
}

const ANCHOR_COLOR: Readonly<Record<string, string>> = {
  entry: '#5f9e78',
  exit: '#d0645a',
  loot: '#c9a24a',
  spawn: '#7c8494',
};

/** 房间填充色按空间类别区分；缺省按室内房间。 */
function roomFill(kind: string | undefined): string {
  switch (kind) {
    case 'yard': return 'rgba(120,150,120,.20)';
    case 'street': return 'rgba(140,140,150,.16)';
    default: return 'rgba(120,150,170,.18)';
  }
}

function boundsOf(layout: TopdownLayout): TopdownRect | null {
  if (layout.zone) return layout.zone.bounds;
  let minX = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxZ = -Infinity;
  for (const room of layout.rooms) {
    minX = Math.min(minX, room.rect.min.x);
    minZ = Math.min(minZ, room.rect.min.z);
    maxX = Math.max(maxX, room.rect.max.x);
    maxZ = Math.max(maxZ, room.rect.max.z);
  }
  if (!Number.isFinite(minX)) return null;
  return { min: { x: minX, z: minZ }, max: { x: maxX, z: maxZ } };
}

/** 把世界矩形投影到画布像素坐标。 */
function projector(bounds: TopdownRect, width: number, height: number) {
  const pad = 12;
  const bw = Math.max(1e-6, bounds.max.x - bounds.min.x);
  const bd = Math.max(1e-6, bounds.max.z - bounds.min.z);
  const scale = Math.min((width - pad * 2) / bw, (height - pad * 2) / bd);
  const ox = pad + (width - pad * 2 - bw * scale) / 2;
  const oz = pad + (height - pad * 2 - bd * scale) / 2;
  return {
    scale,
    px: (x: number) => ox + (x - bounds.min.x) * scale,
    py: (z: number) => oz + (z - bounds.min.z) * scale,
  };
}

/** 绘制俯视布局到画布。 */
export function drawTopdown(canvas: HTMLCanvasElement, layout: TopdownLayout): void {
  const bounds = boundsOf(layout);
  if (!bounds) return;

  const dpr = window.devicePixelRatio || 1;
  const width = canvas.clientWidth || 320;
  const height = Math.max(160, Math.round((width * (bounds.max.z - bounds.min.z)) / Math.max(1e-6, bounds.max.x - bounds.min.x)));
  canvas.width = width * dpr;
  canvas.height = height * dpr;
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  ctx.scale(dpr, dpr);
  ctx.clearRect(0, 0, width, height);

  const proj = projector(bounds, width, height);

  // 场地边界
  if (layout.zone) {
    ctx.strokeStyle = '#6b7280';
    ctx.lineWidth = 1;
    ctx.strokeRect(proj.px(bounds.min.x), proj.py(bounds.min.z), (bounds.max.x - bounds.min.x) * proj.scale, (bounds.max.z - bounds.min.z) * proj.scale);
  }

  // 房间
  for (const room of layout.rooms) {
    const x = proj.px(room.rect.min.x);
    const y = proj.py(room.rect.min.z);
    const w = (room.rect.max.x - room.rect.min.x) * proj.scale;
    const h = (room.rect.max.z - room.rect.min.z) * proj.scale;
    ctx.fillStyle = roomFill(room.kind);
    ctx.fillRect(x, y, w, h);
    ctx.strokeStyle = '#8f9db0';
    ctx.lineWidth = 1;
    ctx.strokeRect(x, y, w, h);
  }

  // 墙段
  ctx.strokeStyle = '#5a6270';
  for (const wall of layout.walls) {
    const lineWidth = Math.max(1, wall.thickness * proj.scale);
    ctx.lineWidth = lineWidth;
    if (wall.axis === 'x') {
      ctx.beginPath();
      ctx.moveTo(proj.px(wall.from), proj.py(wall.coord));
      ctx.lineTo(proj.px(wall.to), proj.py(wall.coord));
      ctx.stroke();
    } else {
      ctx.beginPath();
      ctx.moveTo(proj.px(wall.coord), proj.py(wall.from));
      ctx.lineTo(proj.px(wall.coord), proj.py(wall.to));
      ctx.stroke();
    }
  }

  // 道具
  for (const prop of layout.props) {
    const [fw = 1, fd = 1] = prop.footprint ?? [];
    const px = proj.px(prop.position.x);
    const py = proj.py(prop.position.z);
    const w = Math.max(1.5, fw * proj.scale);
    const h = Math.max(1.5, fd * proj.scale);
    ctx.fillStyle = '#d8a24a';
    ctx.fillRect(px - w / 2, py - h / 2, w, h);
  }

  // 锚点
  for (const anchor of layout.anchors) {
    ctx.fillStyle = ANCHOR_COLOR[anchor.kind] ?? '#9aa1ad';
    ctx.beginPath();
    ctx.arc(proj.px(anchor.position.x), proj.py(anchor.position.z), 3, 0, Math.PI * 2);
    ctx.fill();
  }
}

/**
 * 挂载俯视视图到容器。
 * @param container 挂载容器
 * @param layout 中立布局子集
 * @returns 视图句柄（画布 + dispose）
 */
export function mountTopdown(container: HTMLElement, layout: TopdownLayout): TopdownHandle {
  const canvas = document.createElement('canvas');
  canvas.className = 'viz-topdown';
  canvas.width = 320;
  canvas.height = 160;
  container.appendChild(canvas);
  drawTopdown(canvas, layout);

  let disposed = false;
  const dispose = () => {
    if (disposed) return;
    disposed = true;
    canvas.remove();
  };
  return { canvas, dispose };
}
