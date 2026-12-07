/**
 * 剪影函数模型的命令行入口：读两张覆盖率图（Export-Coverage.ps1 产出），算全部公式指标。
 *
 *   node tools/Silhouette-Model.mjs <ref-cov.json> <our-cov.json> [--bands 20] [--kmax 12] [--json out.json]
 *
 * 设计原则：这里没有阈值、没有分带常数、没有「数格子」。所有量都由 silhouette.ts 的积分与
 * 级数给出；分带只用来给人看，不参与判定。
 */

import { readFileSync, writeFileSync } from "node:fs";
import { silhouetteReport } from "../build/check/silhouette.js";

function decodeCoverage(json) {
  const buf = Buffer.from(json.cov, "base64");
  const data = new Float64Array(buf.length);
  for (let i = 0; i < buf.length; i++) data[i] = buf[i] / 255;
  return { width: json.width, height: json.height, data };
}

const args = process.argv.slice(2);
if (args.length < 2) {
  console.error("用法：node tools/Silhouette-Model.mjs <ref-cov.json> <our-cov.json> [--bands N] [--kmax K] [--json out]");
  process.exit(2);
}
const opts = { bands: 20, kMax: 12, jsonOut: null };
for (let i = 2; i < args.length; i += 2) {
  if (args[i] === "--bands") opts.bands = Number(args[i + 1]);
  else if (args[i] === "--kmax") opts.kMax = Number(args[i + 1]);
  else if (args[i] === "--json") opts.jsonOut = args[i + 1];
}

const refJson = JSON.parse(readFileSync(args[0], "utf8"));
const ourJson = JSON.parse(readFileSync(args[1], "utf8"));
const ref = decodeCoverage(refJson);
const our = decodeCoverage(ourJson);

const report = silhouetteReport(ref, our, { bands: opts.bands, kMax: opts.kMax });

const f = (v, d = 4) => v.toFixed(d);
console.log(`ref  ${ref.width}x${ref.height}  背景模型=${refJson.model.background} 极性=${refJson.model.polarity} σ=${refJson.model.sdResidual}`);
console.log(`our  ${our.width}x${our.height}  背景模型=${ourJson.model.background} 极性=${ourJson.model.polarity} σ=${ourJson.model.sdResidual}`);
console.log("");
console.log(`底座切除后参考人物的有效高度比例 = ${f(report.bodyFraction, 3)}`);
console.log("");
console.log("—— 面积量（单区间模型，单位：身高²）——");
console.log(`  IoU             = ${f(report.iou)}`);
console.log(`  面积相对误差    = ${f(report.areaErr)}`);
console.log(`  对称差面积      = ${f(report.symDiff)}`);
console.log(`  中心漂移 L1     = ${f(report.centerDrift)}`);
console.log(`  周长相对误差    = ${f(report.perimeterErr)}`);
console.log(`  模型残差占比    = ${f(report.modelResidual)}   （腿缝/臂缝被单区间模型吃掉的量）`);
console.log("");
console.log("—— 函数量 ——");
console.log(`  ‖Δw‖₂ (Parseval) = ${f(report.l2)}`);
console.log(`  ‖Δw‖₂ (直接积分) = ${f(report.l2Check)}   （两者之差应 < 1e-3）`);
const means = report.spectrum;
console.log(`  平均宽度 ref=${f(means.ref.mean)}  our=${f(means.our.mean)}`);
console.log("");
console.log("—— Δw 的谐波幅值（k=1 上宽下窄、k=2 腰胯、k≥5 褶皱/细节）——");
for (let k = 0; k < report.harmonics.length; k++) {
  const bar = "#".repeat(Math.min(40, Math.round(report.harmonics[k] * 200)));
  console.log(`  k=${String(k + 1).padStart(2)}  ${f(report.harmonics[k])}  ${bar}`);
}
console.log("");
console.log("—— 逐段目标（生成器直接吃这张表，不是给人读的）——");
console.log("   t       ref      our      Δw      每侧位移");
for (const b of report.bands) {
  console.log(`  ${f(b.t, 3)}  ${f(b.ref)}  ${f(b.our)}  ${f(b.delta, 4).padStart(7)}  ${f(b.shiftPerSide, 4).padStart(7)}`);
}

if (opts.jsonOut) {
  writeFileSync(opts.jsonOut, JSON.stringify({
    bodyFraction: report.bodyFraction,
    iou: report.iou,
    areaErr: report.areaErr,
    symDiff: report.symDiff,
    centerDrift: report.centerDrift,
    perimeterErr: report.perimeterErr,
    modelResidual: report.modelResidual,
    l2: report.l2,
    l2Check: report.l2Check,
    harmonics: report.harmonics,
    bands: report.bands,
    refModel: refJson.model,
    ourModel: ourJson.model,
  }, null, 2));
  console.log(`\n已写出 ${opts.jsonOut}`);
}
