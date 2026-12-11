// 曲率热力图 —— 把「哪里是面团」直接画出来。
//
// 一个比例数字（缓坡占 13.5%）只能说明「有问题」，说不出「在哪」。
// 热力图把每个顶点邻域法线的最大偏角映射成颜色，铺回投影面上，
// 于是一眼看得出：脸的哪一段是 3°–15° 的缓坡（黄），哪一段是真正的平（蓝），
// 哪一段是折线（红）。
//
// 分档不是随手选的，它对应三种可读性：
//   <1°     完全平 —— 读成「一块面」，只有当它够大面积时才像皮肤
//   1–3°    微斜 —— 仍读成平
//   3–8°    缓坡 —— 开始读成「有东西」
//   8–15°   缓坡核心 —— 面团：每处都像一点，没有一处成形
//   15–40°  转折 —— 读成一条阴影，二次元正脸的五官边界就在这一档
//   >40°    折边 —— 硬边界，非刻意不要

import fs from "node:fs";
import { decodePng, encodePng } from "./png.mjs";

const BANDS = [
  { max: 1, color: [38, 52, 84], name: "平" },
  { max: 3, color: [58, 96, 148], name: "微斜" },
  { max: 8, color: [72, 150, 110], name: "缓坡" },
  { max: 15, color: [216, 195, 74], name: "缓坡核心·面团" },
  { max: 40, color: [224, 138, 60], name: "转折·阴影线" },
  { max: Infinity, color: [208, 72, 60], name: "折边" },
];

const VIEWS = { front: { u: 0, v: 1 }, side: { u: 2, v: 1 }, top: { u: 0, v: 2 } };

export function bandOf(rad) {
  const deg = (rad * 180) / Math.PI;
  for (let i = 0; i < BANDS.length; i++) if (deg < BANDS[i].max) return i;
  return BANDS.length - 1;
}

/**
 * 渲染热力图为 RGBA 缓冲。
 * shade=true 时叠加一个简单朗伯明暗，便于同时看清造型。
 */
export function renderHeatmap(glb, angles, opts = {}) {
  const size = opts.size ?? 512;
  const margin = opts.margin ?? 0.08;
  const view = VIEWS[opts.view ?? "front"];
  const crop = opts.crop ?? null;
  const pos = glb.positions;
  const idx = glb.indices;
  const nv = glb.vertexCount;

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

  // crop 存在时按裁切区域重新定构图（而不是只筛三角形），否则内容仍缩在全模型构图里
  let cU0 = uMin, cU1 = uMax, cV0 = vMin, cV1 = vMax;
  if (crop) {
    cU0 = uMin + crop[0] * du;
    cU1 = uMin + crop[2] * du;
    cV1 = vMax - crop[1] * dv;
    cV0 = vMax - crop[3] * dv;
  }
  const cu = (cU0 + cU1) / 2;
  const cv = (cV0 + cV1) / 2;
  const scale = (size * (1 - margin * 2)) / Math.max(cU1 - cU0 || 1, cV1 - cV0 || 1);

  const sx = new Float64Array(nv);
  const sy = new Float64Array(nv);
  for (let i = 0; i < nv; i++) {
    sx[i] = (uv[i * 2] - cu) * scale + size / 2;
    sy[i] = -(uv[i * 2 + 1] - cv) * scale + size / 2;
  }

  const out = Buffer.alloc(size * size * 4);
  const zbuf = new Float32Array(size * size).fill(-Infinity);
  const nt = glb.triangleCount;

  for (let t = 0; t < nt; t++) {
    const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
    if (crop) {
      const mu = (uv[i0 * 2] + uv[i1 * 2] + uv[i2 * 2]) / 3;
      const mv = (uv[i0 * 2 + 1] + uv[i1 * 2 + 1] + uv[i2 * 2 + 1]) / 3;
      const nu = (mu - uMin) / du;
      const nvv = 1 - (mv - vMin) / dv;
      if (nu < crop[0] || nu > crop[2] || nvv < crop[1] || nvv > crop[3]) continue;
    }

    const ax = sx[i0], ay = sy[i0];
    const bx = sx[i1], by = sy[i1];
    const cxp = sx[i2], cyp = sy[i2];
    const area2 = (bx - ax) * (cyp - ay) - (by - ay) * (cxp - ax);
    if (Math.abs(area2) < 1e-9) continue;

    // 三角取三顶点平均角度 → 分档；比逐顶点插值更能体现「这一小块整体处于哪一档」
    const bandA = bandOf(angles[i0]), bandB = bandOf(angles[i1]), bandC = bandOf(angles[i2]);
    const band = Math.round((bandA + bandB + bandC) / 3);
    const col = BANDS[band].color;

    // 深度：取投影轴坐标，同时用面法线算朗伯明暗
    const nrm = faceNormal(pos, i0, i1, i2);
    const lightDir = view.u === 0 && view.v === 1 ? [0.35, 0.25, 0.9] : [0.9, 0.25, 0.35];
    const lam = Math.max(0, nrm[0] * lightDir[0] + nrm[1] * lightDir[1] + nrm[2] * lightDir[2]);
    const shadeK = opts.shade === false ? 1 : 0.55 + 0.45 * lam;

    let x0 = Math.floor(Math.min(ax, bx, cxp)), x1 = Math.ceil(Math.max(ax, bx, cxp));
    let y0 = Math.floor(Math.min(ay, by, cyp)), y1 = Math.ceil(Math.max(ay, by, cyp));
    if (x0 < 0) x0 = 0;
    if (y0 < 0) y0 = 0;
    if (x1 > size - 1) x1 = size - 1;
    if (y1 > size - 1) y1 = size - 1;

    const inv = 1 / area2;
    for (let y = y0; y <= y1; y++) {
      const py = y + 0.5;
      for (let x = x0; x <= x1; x++) {
        const px = x + 0.5;
        const w0 = ((bx - px) * (cyp - py) - (by - py) * (cxp - px)) * inv;
        const w1 = ((cxp - px) * (ay - py) - (cyp - py) * (ax - px)) * inv;
        const w2 = 1 - w0 - w1;
        if (w0 < 0 || w1 < 0 || w2 < 0) continue;
        // 深度：沿投影轴的第三坐标，越大越靠前
        const depth = w0 * pos[i0 * 3 + 3 - view.u - view.v] + w1 * pos[i1 * 3 + 3 - view.u - view.v] + w2 * pos[i2 * 3 + 3 - view.u - view.v];
        const di = y * size + x;
        if (depth <= zbuf[di]) continue;
        zbuf[di] = depth;
        const i4 = di * 4;
        out[i4] = Math.min(255, col[0] * shadeK);
        out[i4 + 1] = Math.min(255, col[1] * shadeK);
        out[i4 + 2] = Math.min(255, col[2] * shadeK);
        out[i4 + 3] = 255;
      }
    }
  }

  return { width: size, height: size, data: out, legend: BANDS.map((b) => ({ upToDeg: b.max, name: b.name, color: b.color })) };
}

function faceNormal(pos, i0, i1, i2) {
  const ax = pos[i1 * 3] - pos[i0 * 3], ay = pos[i1 * 3 + 1] - pos[i0 * 3 + 1], az = pos[i1 * 3 + 2] - pos[i0 * 3 + 2];
  const bx = pos[i2 * 3] - pos[i0 * 3], by = pos[i2 * 3 + 1] - pos[i0 * 3 + 1], bz = pos[i2 * 3 + 2] - pos[i0 * 3 + 2];
  const nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
  const l = Math.hypot(nx, ny, nz) || 1;
  return [nx / l, ny / l, nz / l];
}

/** 在右下角画一条色带图例（无文字，纯色块，宽度按比例）。 */
export function withLegend(img, legend) {
  const { width, height, data } = img;
  const out = Buffer.from(data);
  const pad = Math.round(width * 0.02);
  const barW = Math.round(width * 0.02);
  const barH = Math.round(height * 0.5);
  const x0 = width - pad - barW;
  const y0 = Math.round(height * 0.25);
  const step = barH / legend.length;
  for (let i = 0; i < legend.length; i++) {
    const c = legend[i].color;
    const ya = Math.round(y0 + i * step);
    const yb = Math.round(y0 + (i + 1) * step);
    for (let y = ya; y < yb; y++)
      for (let x = x0; x < x0 + barW; x++) {
        const o = (y * width + x) * 4;
        out[o] = c[0]; out[o + 1] = c[1]; out[o + 2] = c[2]; out[o + 3] = 255;
      }
  }
  return { width, height, data: out };
}
