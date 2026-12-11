// 剪影测量器 —— 唯一能直接回答「像不像」的量。
//
// 做法：正交投影 → 三角形填充成 2 值掩码 → 两张掩码算交并比。
// 掩码一律先按自身内容包围盒归一化（保持长宽比、居中、四周留 margin），
// 所以比的是**形状**，不是大小——尺寸本来可以靠缩放调，轮廓不行。
//
// 用法边界（很重要）：
//   同模型两版对比  → IoU 绝对值有意义，ΔIoU 可直接说「轮廓变了多少」
//   模型 vs 2D 立绘 → 只能看趋势。立绘是手绘透视，模型是正交投影，
//                     两者永远不可能接近 1，把绝对阈值写进 spec 是错的。

import fs from "node:fs";
import { decodePng } from "./png.mjs";

const VIEWS = {
  front: { u: 0, v: 1, w: 2, flipU: false, name: "前" },
  side: { u: 2, v: 1, w: 0, flipU: false, name: "侧" },
  top: { u: 0, v: 2, w: 1, flipU: false, name: "顶" },
};

/** 把 GLB 正交投影成 size×size 的二值剪影。 */
export function rasterize(glb, opts = {}) {
  const size = opts.size ?? 512;
  const margin = opts.margin ?? 0.08;
  const view = VIEWS[opts.view ?? "front"];
  // crop：投影归一化坐标 (u0,v0,u1,v1)，v 向下、0 在顶部。
  // 作用在三角形粒度上（按质心），所以裁切不损失分辨率。
  // 全身画幅下 1 mm 的脸部差异折算不到半个像素，剪影比对必须裁到头部才有分辨力。
  const crop = opts.crop ?? null;
  if (!view) throw new Error(`未知视图 ${opts.view}`);

  const pos = glb.positions;
  const idx = glb.indices;
  const nv = glb.vertexCount;

  // 投影到 2D 并取包围盒
  const uv = new Float64Array(nv * 2);
  let uMin = Infinity, uMax = -Infinity, vMin = Infinity, vMax = -Infinity;
  for (let i = 0; i < nv; i++) {
    const u = pos[i * 3 + view.u];
    const v = pos[i * 3 + view.v];
    uv[i * 2] = u;
    uv[i * 2 + 1] = v;
    if (u < uMin) uMin = u;
    if (u > uMax) uMax = u;
    if (v < vMin) vMin = v;
    if (v > vMax) vMax = v;
  }
  const du = uMax - uMin || 1;
  const dv = vMax - vMin || 1;
  const span = Math.max(du, dv);
  const scale = (size * (1 - margin * 2)) / span;
  const cx = (uMin + uMax) / 2;
  const cy = (vMin + vMax) / 2;

  // 屏幕坐标：v 轴翻转（屏幕 y 向下），并缩放到画布
  const sx = new Float64Array(nv);
  const sy = new Float64Array(nv);
  for (let i = 0; i < nv; i++) {
    sx[i] = (uv[i * 2] - cx) * scale + size / 2;
    sy[i] = -(uv[i * 2 + 1] - cy) * scale + size / 2;
  }

  const mask = new Uint8Array(size * size);
  const nt = glb.triangleCount;
  for (let t = 0; t < nt; t++) {
    const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];

    if (crop) {
      // 质心在投影归一化空间的位置（v 向下）
      const mu = (uv[i0 * 2] + uv[i1 * 2] + uv[i2 * 2]) / 3;
      const mv = (uv[i0 * 2 + 1] + uv[i1 * 2 + 1] + uv[i2 * 2 + 1]) / 3;
      const nu = (mu - uMin) / du;
      const nv = 1 - (mv - vMin) / dv;
      if (nu < crop[0] || nu > crop[2] || nv < crop[1] || nv > crop[3]) continue;
    }

    const ax = sx[i0], ay = sy[i0];
    const bx = sx[i1], by = sy[i1];
    const cxp = sx[i2], cyp = sy[i2];
    const area2 = (bx - ax) * (cyp - ay) - (by - ay) * (cxp - ax);
    if (Math.abs(area2) < 1e-9) continue;

    let x0 = Math.floor(Math.min(ax, bx, cxp));
    let x1 = Math.ceil(Math.max(ax, bx, cxp));
    let y0 = Math.floor(Math.min(ay, by, cyp));
    let y1 = Math.ceil(Math.max(ay, by, cyp));
    if (x0 < 0) x0 = 0;
    if (y0 < 0) y0 = 0;
    if (x1 > size - 1) x1 = size - 1;
    if (y1 > size - 1) y1 = size - 1;

    const inv = 1 / area2;
    for (let y = y0; y <= y1; y++) {
      const py = y + 0.5;
      const row = y * size;
      for (let x = x0; x <= x1; x++) {
        if (mask[row + x]) continue;
        const px = x + 0.5;
        const w0 = ((bx - px) * (cyp - py) - (by - py) * (cxp - px)) * inv;
        const w1 = ((cxp - px) * (ay - py) - (cyp - py) * (ax - px)) * inv;
        const w2 = 1 - w0 - w1;
        if (w0 >= 0 && w1 >= 0 && w2 >= 0) mask[row + x] = 1;
      }
    }
  }

  let covered = 0;
  for (let i = 0; i < mask.length; i++) covered += mask[i];

  return {
    mask,
    width: size,
    height: size,
    view: opts.view ?? "front",
    coverage: covered / (size * size),
    projectSpan: { du, dv, scale, aspect: du / dv },
  };
}

/** 从 PNG 取二值掩码：优先 alpha，否则与背景色（四角多数色）差异。 */
export function maskFromPng(png, opts = {}) {
  const { width, height, data } = png;
  const thr = opts.threshold ?? 24;
  let hasAlpha = false;
  for (let i = 3; i < data.length; i += 4) if (data[i] < 250) { hasAlpha = true; break; }

  // 背景色：统计四条边的众数
  const votes = new Map();
  const addVote = (x, y) => {
    const i = (y * width + x) * 4;
    const k = (data[i] << 16) | (data[i + 1] << 8) | data[i + 2];
    votes.set(k, (votes.get(k) ?? 0) + 1);
  };
  for (let x = 0; x < width; x++) { addVote(x, 0); addVote(x, height - 1); }
  for (let y = 0; y < height; y++) { addVote(0, y); addVote(width - 1, y); }
  let bg = 0xffffff, best = -1;
  for (const [k, v] of votes) if (v > best) { best = v; bg = k; }
  const bgr = (bg >> 16) & 255, bgg = (bg >> 8) & 255, bgb = bg & 255;

  const mask = new Uint8Array(width * height);
  for (let i = 0, n = width * height; i < n; i++) {
    const r = data[i * 4], g = data[i * 4 + 1], b = data[i * 4 + 2], a = data[i * 4 + 3];
    let on;
    if (hasAlpha) on = a > 128;
    else on = Math.abs(r - bgr) + Math.abs(g - bgg) + Math.abs(b - bgb) > thr;
    mask[i] = on ? 1 : 0;
  }
  return { mask, width, height, background: `#${bg.toString(16).padStart(6, "0")}`, usedAlpha: hasAlpha };
}

/** 按内容包围盒把掩码归一化到 size×size（保持长宽比、居中）。 */
export function normalizeMask(src, size, margin = 0.08) {
  let x0 = Infinity, x1 = -Infinity, y0 = Infinity, y1 = -Infinity;
  for (let y = 0; y < src.height; y++)
    for (let x = 0; x < src.width; x++)
      if (src.mask[y * src.width + x]) {
        if (x < x0) x0 = x;
        if (x > x1) x1 = x;
        if (y < y0) y0 = y;
        if (y > y1) y1 = y;
      }
  if (!Number.isFinite(x0)) return { mask: new Uint8Array(size * size), width: size, height: size, empty: true };

  const du = x1 - x0 + 1;
  const dv = y1 - y0 + 1;
  const scale = (size * (1 - margin * 2)) / Math.max(du, dv);
  const out = new Uint8Array(size * size);
  for (let y = 0; y < size; y++) {
    const sy = (y + 0.5 - size / 2) / scale + (y0 + y1 + 1) / 2;
    if (sy < 0 || sy >= src.height) continue;
    for (let x = 0; x < size; x++) {
      const sx = (x + 0.5 - size / 2) / scale + (x0 + x1 + 1) / 2;
      if (sx < 0 || sx >= src.width) continue;
      if (src.mask[Math.floor(sy) * src.width + Math.floor(sx)]) out[y * size + x] = 1;
    }
  }
  return { mask: out, width: size, height: size, sourceBox: { x0, y0, x1, y1 } };
}

export function iou(a, b) {
  if (a.width !== b.width || a.height !== b.height) throw new Error("掩码尺寸不一致");
  let inter = 0, uni = 0, onlyA = 0, onlyB = 0;
  for (let i = 0; i < a.mask.length; i++) {
    const x = a.mask[i], y = b.mask[i];
    if (x && y) inter++;
    else if (x) onlyA++;
    else if (y) onlyB++;
    if (x || y) uni++;
  }
  return {
    intersect: inter,
    union: uni,
    iou: uni ? inter / uni : 0,
    onlyA: onlyA / (uni || 1),
    onlyB: onlyB / (uni || 1),
  };
}

/** 叠图：A=红、B=绿、交集=黄、都没有=透明。 */
export function overlay(a, b) {
  const w = a.width, h = a.height;
  const out = Buffer.alloc(w * h * 4);
  for (let i = 0; i < w * h; i++) {
    const x = a.mask[i], y = b.mask[i];
    let r = 0, g = 0, bl = 0, al = 0;
    if (x && y) { r = 235; g = 200; bl = 60; al = 255; }
    else if (x) { r = 220; g = 60; bl = 60; al = 255; }
    else if (y) { r = 60; g = 190; bl = 90; al = 255; }
    out[i * 4] = r; out[i * 4 + 1] = g; out[i * 4 + 2] = bl; out[i * 4 + 3] = al;
  }
  return { width: w, height: h, data: out };
}

/** 轮廓线上色（只画边界，便于肉眼看重合），A 红 B 绿。 */
export function edges(a, b) {
  const w = a.width, h = a.height;
  const out = Buffer.alloc(w * h * 4);
  const isEdge = (m, x, y) => {
    if (!m.mask[y * w + x]) return false;
    return x === 0 || y === 0 || x === w - 1 || y === h - 1 ||
      !m.mask[y * w + x - 1] || !m.mask[y * w + x + 1] || !m.mask[(y - 1) * w + x] || !m.mask[(y + 1) * w + x];
  };
  for (let y = 0; y < h; y++)
    for (let x = 0; x < w; x++) {
      const i = y * w + x;
      const ea = isEdge(a, x, y), eb = isEdge(b, x, y);
      if (ea && eb) { out[i * 4] = 240; out[i * 4 + 1] = 210; out[i * 4 + 2] = 60; out[i * 4 + 3] = 255; }
      else if (ea) { out[i * 4] = 225; out[i * 4 + 1] = 65; out[i * 4 + 2] = 65; out[i * 4 + 3] = 255; }
      else if (eb) { out[i * 4] = 60; out[i * 4 + 1] = 200; out[i * 4 + 2] = 95; out[i * 4 + 3] = 255; }
    }
  return { width: w, height: h, data: out };
}

export function readPngMask(filePath, size, margin) {
  const png = decodePng(fs.readFileSync(filePath));
  const m = maskFromPng(png);
  return { ...normalizeMask(m, size, margin), background: m.background, usedAlpha: m.usedAlpha };
}
