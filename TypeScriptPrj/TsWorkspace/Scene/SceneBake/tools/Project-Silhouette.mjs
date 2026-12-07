/**
 * 几何剪影：把 GLB 用「预览同一台正交相机」投影成覆盖率栅格。
 *
 * 为什么要有这一路：图像法测「我们」这一侧要跟白模白底的低对比搏斗，σ 大、填充率低，
 * 边缘宽度带主观性。几何投影不存在这个问题——每个像素的覆盖率是三角形覆盖的结果，
 * 实心处恒为 1，边缘是亚采样得到的真实半覆盖。
 *
 * 相机复用 src/preview/camera.ts 的 frameView/project（正交、等比、8% 边距、内容居中），
 * 因此这里的 u/v 与 preview.png 的同一视图逐像素一致。
 *
 *   node tools/Project-Silhouette.mjs <glb> --width 724 --height 720 [--view front]
 *                                        [--json out.json] [--sub 3] [--self-check preview.png]
 */

import { writeFileSync } from "node:fs";
import { parseGlbFile } from "../build/glb/parse.js";
import { buildTriangleSoup } from "../build/preview/soup.js";
import { frameView, project } from "../build/preview/camera.js";
import { decodePng, extractCoverage, coverageJson } from "./Coverage-Extract.mjs";
import { intervalMetrics, buildModel, groundCut, toProfile, alignTo } from "../build/check/silhouette.js";

const args = process.argv.slice(2);
if (args.length < 1) {
  console.error("用法：node tools/Project-Silhouette.mjs <glb> [--width 724] [--height 720] [--view front] [--sub 3] [--json out] [--self-check png]");
  process.exit(2);
}
const opts = { width: 724, height: 720, view: "front", sub: 3, json: null, selfCheck: null, yaw: 0 };
for (let i = 1; i < args.length; i += 2) {
  const k = args[i];
  const v = args[i + 1];
  if (k === "--width") opts.width = Number(v);
  else if (k === "--height") opts.height = Number(v);
  else if (k === "--view") opts.view = v;
  else if (k === "--sub") opts.sub = Number(v);
  else if (k === "--json") opts.json = v;
  else if (k === "--self-check") opts.selfCheck = v;
  else if (k === "--yaw") opts.yaw = Number(v);
  else {
    console.error("未知参数 " + k);
    process.exit(2);
  }
}

const parsed = parseGlbFile(args[0]);
const soup = buildTriangleSoup(parsed);
// 绕竖直轴把整个人转 yaw 度：参考图是 3/4 侧身，正视投影天生对不齐，
// 与其把差异算到「我们太窄」上，不如让相机对齐后再比。
if (opts.yaw) {
  const a = (opts.yaw * Math.PI) / 180;
  const c = Math.cos(a);
  const s = Math.sin(a);
  const p = soup.positions;
  for (let index = 0; index < p.length; index += 3) {
    const x = p[index];
    const z = p[index + 2];
    p[index] = x * c + z * s;
    p[index + 2] = -x * s + z * c;
  }
}
const frame = frameView(soup, opts.view);

const W = opts.width;
const H = opts.height;
const data = new Float64Array(W * H);
const tri = new Float64Array(9);

/** 亚像素点在三角形内的判定（重心坐标符号法，退化三角直接跳过）。 */
function inside(px, py) {
  const x0 = tri[0], y0 = tri[1], x1 = tri[2], y1 = tri[3], x2 = tri[4], y2 = tri[5];
  const e0 = (x1 - x0) * (py - y0) - (y1 - y0) * (px - x0);
  const e1 = (x2 - x1) * (py - y1) - (y2 - y1) * (px - x1);
  const e2 = (x0 - x2) * (py - y2) - (y0 - y2) * (px - x2);
  return (e0 >= 0 && e1 >= 0 && e2 >= 0) || (e0 <= 0 && e1 <= 0 && e2 <= 0);
}

const sub = Math.max(1, opts.sub);
const offsets = [];
for (let j = 0; j < sub; j++) for (let i = 0; i < sub; i++) offsets.push([(i + 0.5) / sub, (j + 0.5) / sub]);
const weight = 1 / (sub * sub);

let drawn = 0;
let degenerate = 0;
for (let t = 0; t < soup.triangleCount; t++) {
  const base = t * 9;
  let minX = Infinity;
  let maxX = -Infinity;
  let minY = Infinity;
  let maxY = -Infinity;
  for (let corner = 0; corner < 3; corner++) {
    const px = soup.positions[base + corner * 3];
    const py = soup.positions[base + corner * 3 + 1];
    const pz = soup.positions[base + corner * 3 + 2];
    const p = project(frame, px, py, pz);
    const sx = p.u * W;
    const sy = (1 - p.v) * H; // 视图 v 向上，图像 y 向下
    tri[corner * 2] = sx;
    tri[corner * 2 + 1] = sy;
    if (sx < minX) minX = sx;
    if (sx > maxX) maxX = sx;
    if (sy < minY) minY = sy;
    if (sy > maxY) maxY = sy;
  }
  const area2 = (tri[2] - tri[0]) * (tri[5] - tri[1]) - (tri[3] - tri[1]) * (tri[4] - tri[0]);
  if (!Number.isFinite(area2) || Math.abs(area2) < 1e-9) {
    degenerate++;
    continue;
  }
  drawn++;
  const x0 = Math.max(0, Math.floor(minX));
  const x1 = Math.min(W - 1, Math.ceil(maxX));
  const y0 = Math.max(0, Math.floor(minY));
  const y1 = Math.min(H - 1, Math.ceil(maxY));
  for (let y = y0; y <= y1; y++) {
    for (let x = x0; x <= x1; x++) {
      const idx = y * W + x;
      if (data[idx] >= 1) continue;
      let hit = 0;
      for (const [ox, oy] of offsets) {
        if (inside(x + ox, y + oy)) hit++;
      }
      if (hit > 0) data[idx] = Math.min(1, data[idx] + hit * weight);
    }
  }
}

const cov = Buffer.alloc(W * H);
for (let i = 0; i < data.length; i++) cov[i] = Math.round(data[i] * 255);

const model = {
  background: "geometric-projection",
  view: opts.view,
  subsamples: sub,
  triangles: soup.triangleCount,
  drawn,
  degenerate,
  camera: { scale: frame.scale, center: frame.center.map((c) => Math.round(c * 1e4) / 1e4) },
};
const result = { width: W, height: H, data, cov, model };
console.log(`投影 ${W}x${H}  三角 ${soup.triangleCount}（绘制 ${drawn}，退化 ${degenerate}）  相机 scale=${frame.scale.toFixed(4)}`);
console.log(`包围盒 y=[${soup.bounds.min[1].toFixed(4)}, ${soup.bounds.max[1].toFixed(4)}]  x=[${soup.bounds.min[0].toFixed(4)}, ${soup.bounds.max[0].toFixed(4)}]`);

if (opts.json) {
  writeFileSync(opts.json, coverageJson(result, args[0]));
  console.log(`已写出 ${opts.json}`);
}

if (opts.selfCheck) {
  // 预览是「iso | front」双视图，取右侧那一半
  const fullW = decodePng(opts.selfCheck).width;
  const img = extractCoverage(opts.selfCheck, { x0: fullW - W, x1: fullW });
  const mGeo = buildModel(result);
  const mImg = buildModel(img);
  // 自检要隔离「底座切点」的差异：强制两边用同一个切点（几何那侧是精确的），
  // 只看横向是否对得上。
  const cut = groundCut(mGeo);
  const pGeo = toProfile(mGeo, cut, 2048);
  const pImg = alignTo(pGeo, toProfile(mImg, cut, 2048));
  const m = intervalMetrics(pGeo, pImg);
  console.log(`\n自检（几何投影 vs 图像提取，同一视图）：IoU=${m.iou.toFixed(4)} 面积差=${m.areaErr.toFixed(4)} 中心漂移=${m.centerDrift.toFixed(4)}`);
  console.log(`  几何 top/bottom=${mGeo.top}/${mGeo.bottom}  图像 top/bottom=${mImg.top}/${mImg.bottom}`);
  if (m.iou < 0.9) console.log("  ⚠ 低于 0.9：相机复刻或裁剪区可能不一致");
}
