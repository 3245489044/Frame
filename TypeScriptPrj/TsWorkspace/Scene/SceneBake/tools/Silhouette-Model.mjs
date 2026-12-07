/**
 * 剪影函数模型的命令行入口：直接吃两张渲染图（PNG），给出全部函数量。
 *
 *   node tools/Silhouette-Model.mjs <ref.png> <our.png> [--our-x0 N] [--our-x1 N]
 *                                   [--bands 20] [--kmax 12] [--save-json dir]
 *
 * 这里没有阈值：背景是拟合出来的面，宽度是覆盖量的分位点，指标是积分与级数。
 * 分带表只用来给生成器当目标曲线，不参与任何判定。
 */

import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { extractCoverage, coverageJson } from "./Coverage-Extract.mjs";
import { silhouetteReport } from "../build/check/silhouette.js";

const args = process.argv.slice(2);
if (args.length < 2) {
  console.error("用法：node tools/Silhouette-Model.mjs <ref.png> <our.png> [--our-x0 N] [--bands 20] [--kmax 12] [--save-json dir]");
  process.exit(2);
}
const opts = { ourX0: 0, ourX1: undefined, bands: 20, kMax: 12, saveDir: null, refCut: undefined, ourCut: undefined };
for (let i = 2; i < args.length; i += 2) {
  const key = args[i];
  const val = args[i + 1];
  if (key === "--our-x0") opts.ourX0 = Number(val);
  else if (key === "--our-x1") opts.ourX1 = Number(val);
  else if (key === "--bands") opts.bands = Number(val);
  else if (key === "--kmax") opts.kMax = Number(val);
  else if (key === "--save-json") opts.saveDir = val;
  else if (key === "--ref-cut") opts.refCut = Number(val);
  else if (key === "--our-cut") opts.ourCut = Number(val);
  else {
    console.error("未知参数 " + key);
    process.exit(2);
  }
}

function decodeCoverage(json) {
  const buf = Buffer.from(json.cov, "base64");
  const data = new Float64Array(buf.length);
  for (let i = 0; i < buf.length; i++) data[i] = buf[i] / 255;
  return { width: json.width, height: json.height, data, cov: buf, model: json.model };
}

const load = (path, o) => (path.endsWith(".json") ? decodeCoverage(JSON.parse(readFileSync(path, "utf8"))) : extractCoverage(path, o));

const ref = load(args[0], {});
const our = load(args[1], { x0: opts.ourX0, x1: opts.ourX1 });

const report = silhouetteReport(ref, our, { bands: opts.bands, kMax: opts.kMax, refCut: opts.refCut, ourCut: opts.ourCut });
const f = (v, d = 4) => v.toFixed(d);

const mref = ref.model;
const mour = our.model;
console.log(`ref  ${ref.width}x${ref.height}  σ=${mref.sigmaPixel} 极性=${mref.polarity} 背景项=${mref.terms} 块=${mref.blockPx}px 框线剔除=${mref.droppedFrameLines}`);
console.log(`our  ${our.width}x${our.height}  σ=${mour.sigmaPixel} 极性=${mour.polarity} 背景项=${mour.terms} 块=${mour.blockPx}px 框线剔除=${mour.droppedFrameLines}`);
console.log(`参考图底座上沿 = 有效高度的 ${f(report.bodyFraction, 3)}`);
console.log("");
console.log("—— 面积量（单区间模型）——");
console.log(`  IoU           = ${f(report.iou)}`);
console.log(`  面积相对误差  = ${f(report.areaErr)}`);
console.log(`  对称差面积    = ${f(report.symDiff)}   身高²`);
console.log(`  中心漂移 L1   = ${f(report.centerDrift)}   身高`);
console.log(`  周长相对误差  = ${f(report.perimeterErr)}`);
console.log(`  平均宽度      = ref ${f(report.spectrum.ref.mean)} / our ${f(report.spectrum.our.mean)}`);
console.log(`  填充率        = ref ${f(report.fillRef, 3)} / our ${f(report.fillOur, 3)}`);
console.log("");
console.log("—— 函数量 ——");
console.log(`  ‖Δw‖₂ (Parseval) = ${f(report.l2)}`);
console.log(`  ‖Δw‖₂ (直接积分) = ${f(report.l2Check)}`);
console.log(`  截断残差         = ${f(Math.abs(report.l2 - report.l2Check))}`);
console.log("");
console.log("—— Δw 谐波幅值（k=1 整体锥度、k=2 腰胯、k≥5 褶皱/细节）——");
for (let k = 0; k < report.harmonics.length; k++) {
  console.log(`  k=${String(k + 1).padStart(2)}  ${f(report.harmonics[k])}  ${"#".repeat(Math.min(40, Math.round(report.harmonics[k] * 300)))}`);
}
console.log("");
console.log("—— 目标曲线（生成器直接消费）——");
console.log("   t        ref      our      Δw       每侧位移");
for (const b of report.bands) {
  console.log(`  ${f(b.t, 3)}   ${f(b.ref)}   ${f(b.our)}  ${b.delta.toFixed(4).padStart(7)}  ${b.shiftPerSide.toFixed(4).padStart(7)}`);
}

if (opts.saveDir) {
  mkdirSync(opts.saveDir, { recursive: true });
  writeFileSync(join(opts.saveDir, "model-report.json"), JSON.stringify({
    bodyFraction: report.bodyFraction,
    iou: report.iou,
    areaErr: report.areaErr,
    symDiff: report.symDiff,
    centerDrift: report.centerDrift,
    perimeterErr: report.perimeterErr,
    l2: report.l2,
    l2Check: report.l2Check,
    fillRef: report.fillRef,
    fillOur: report.fillOur,
    meanRef: report.spectrum.ref.mean,
    meanOur: report.spectrum.our.mean,
    harmonics: report.harmonics,
    bands: report.bands,
  }, null, 2));
  writeFileSync(join(opts.saveDir, "ref-cov.json"), coverageJson(ref, args[0]));
  writeFileSync(join(opts.saveDir, "our-cov.json"), coverageJson(our, args[1]));
  console.log(`\n已写出 ${opts.saveDir}\\{model-report.json, ref-cov.json, our-cov.json}`);
}
