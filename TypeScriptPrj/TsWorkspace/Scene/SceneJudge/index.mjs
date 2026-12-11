#!/usr/bin/env node
// SceneJudge —— 模型质量评判框架的入口。
//
// 三个动词，与模型语义无关：
//   measure <glb> [--out report.json]        只测，输出全部测量量
//   judge   <glb> --spec <spec.json> [--md]  测 + 按 spec 判定，带退出码
//   diff    <a.json> <b.json>                两版测量结果对比（回答「进步还是退步」）
//
// 退出码：0 通过 / 1 有 error 级失败 / 2 有 blocking 级失败 / 3 参数或读取错误

import fs from "node:fs";
import path from "node:path";
import { loadGlb } from "./src/glb.mjs";
import { weldVertices } from "./src/weld.mjs";
import { measureTopology } from "./src/topology.mjs";
import { measureCurvature, vertexMaxAngle } from "./src/curvature.mjs";
import { measureGeometry } from "./src/geometry.mjs";
import { evaluateRules, formatTable } from "./src/rules.mjs";
import { rasterize, readPngMask, iou, overlay, edges, normalizeMask } from "./src/silhouette.mjs";
import { renderHeatmap, withLegend, bandOf } from "./src/heatmap.mjs";
import { profileAlongX, profileAlongY, analyzeProfile } from "./src/profile.mjs";
import { plotSeries } from "./src/plot.mjs";
import { encodePng } from "./src/png.mjs";

const argv = process.argv.slice(2);
const cmd = argv[0];
const positional = argv.filter((a) => !a.startsWith("--"));
const flag = (name, fallback = undefined) => {
  const i = argv.indexOf(`--${name}`);
  return i >= 0 ? (argv[i + 1] && !argv[i + 1].startsWith("--") ? argv[i + 1] : true) : fallback;
};

function measureAll(glbPath, spec = null) {
  const t0 = Date.now();
  const raw = loadGlb(glbPath, fs);
  const t1 = Date.now();
  const glb = weldVertices(raw);
  const t2 = Date.now();
  const topology = measureTopology(glb);
  const t3 = Date.now();
  const curvature = measureCurvature(glb);
  const t4 = Date.now();
  const geometry = measureGeometry(glb);
  const t5 = Date.now();

  // 派生量：把「主体」单独提出来。
  // 主体 = 顶点数最多的那个材质（人形是皮肤，机械是主装甲）。这样任何模型都能
  // 直接写 subject.xxx 的规则，不必在 spec 里写死材质名。
  const subject = curvature.parts[0] ?? null;

  // 剖面探针：spec 里声明的测线，跑完把签名挂到 probes.<id>，规则直接引用。
  // 测线位置是「模型知识」，必须写在 spec 里，不能由代码猜——这是框架能通用又不硬编码的关键。
  //
  // 但「写死的常数」也是一种病：改一次造型就要手工重定位一次测线，忘一次量到的就是别的部位
  // （role_deepseek 的 nose-h 曾在 1534.91 挂了六个版本，量的其实是额头穹顶）。
  // 所以 fixed 支持声明式定位 —— "fixedFrom": "<probeId>" 表示本测线的站位取那个探针命中的
  // 峰位（peakX）。站位因此**跟着网格走**，声明一次，之后每次改造型都自动对齐。
  // 定位探针必须先声明：单趟顺序解析，前面的结果供后面用。
  let probes = null;
  if (spec?.probes?.length) {
    probes = {};
    for (const p of spec.probes) {
      let fixedMm = p.fixed;
      if (p.fixedFrom) {
        const loc = probes[p.fixedFrom];
        if (!loc || loc.ok === false) {
          probes[p.id] = { ok: false, reason: `station: 定位探针 ${p.fixedFrom} 无峰位`, hitCount: 0 };
          continue;
        }
        fixedMm = loc.peakX * 1000;
      }
      if (!Number.isFinite(fixedMm)) {
        probes[p.id] = { ok: false, reason: "station: 既无 fixed 也无 fixedFrom", hitCount: 0 };
        continue;
      }
      const opts = {
        samples: p.samples ?? 320,
        zFar: p.zFar ?? 2.0,
        materials: p.only ?? undefined,
      };
      const prof =
        p.axis === "y"
          ? profileAlongY(glb, { x: fixedMm / 1000, from: p.from / 1000, to: p.to / 1000, ...opts })
          : profileAlongX(glb, { y: fixedMm / 1000, x0: p.from / 1000, x1: p.to / 1000, ...opts });
      const sig = analyzeProfile(prof);
      probes[p.id] = sig.ok
        ? {
            ...sig,
            hitCount: prof.hitCount,
            station: fixedMm,
            stationFrom: p.fixedFrom ?? "literal",
            // 长度同时给毫米别名：spec 的 from/to/fixed 一律用毫米书写，规则里若要断言
            // 「峰位在哪」也必须能用毫米，否则同一个 spec 里两套单位，必然写错（已踩过）。
            // 曲率与比值保持 SI，因为阈值是按 1/m² 校准的，换单位会让历史读数失去可比性。
            peakMm: sig.peakX * 1000,
            fwhmMm: sig.fwhm * 1000,
            peakHeightMm: sig.peakHeight * 1000,
            prominenceMm: sig.localProminence * 1000,
            reversalMm: sig.reversal * 1000,
          }
        : { ok: false, reason: sig.reason, hitCount: prof.hitCount, station: fixedMm };
    }
  }

  return {
    schema: "scene-judge/measure/v1",
    target: path.basename(glbPath),
    glbPath,
    generatedAt: new Date().toISOString(),
    contract: {
      byteLength: raw.byteLength,
      vertexCount: raw.vertexCount,
      triangleCount: raw.triangleCount,
      materialCount: raw.materialCount,
      textureCount: raw.textureCount,
      nodeCount: raw.nodeCount,
      meshCount: raw.meshes.length,
      weldedVertexCount: glb.vertexCount,
      weldRatio: glb.welded.ratio,
    },
    timing: { loadMs: t1 - t0, weldMs: t2 - t1, topologyMs: t3 - t2, curvatureMs: t4 - t3, geometryMs: t5 - t4 },
    topology,
    curvature,
    geometry,
    probes,
    subject: subject
      ? {
          material: subject.material,
          vertices: subject.vertices,
          slopeRatio: subject.slopeRatio,
          flatRatio: subject.flatRatio,
          structureRatio: subject.structureRatio,
          creaseRatio: subject.creaseRatio,
          bendMean: subject.bendMean,
        }
      : null,
  };
}

function cmdMeasure() {
  const glbPath = positional[1];
  if (!glbPath) throw new Error("measure 需要 <glb> 路径");
  const m = measureAll(glbPath);
  const out = flag("out");
  if (typeof out === "string") {
    fs.mkdirSync(path.dirname(path.resolve(out)), { recursive: true });
    fs.writeFileSync(out, JSON.stringify(m, null, 2), "utf8");
    console.log(`measure → ${out}`);
  } else {
    console.log(JSON.stringify(m, null, 2));
  }
  return 0;
}

function loadSpec(specPath, depth = 0) {
  const spec = JSON.parse(fs.readFileSync(specPath, "utf8"));
  if (!spec.extends) return spec;
  if (depth > 4) throw new Error(`spec 继承链过深：${specPath}`);
  const base = loadSpec(path.join(path.dirname(specPath), spec.extends), depth + 1);
  const byId = new Map(base.rules.map((r) => [r.id, r]));
  for (const r of spec.rules) byId.set(r.id, r); // 子 spec 同名规则覆盖父规则
  return { ...base, ...spec, rules: [...byId.values()], source: `${spec.source} ← ${base.id}` };
}

function cmdJudge() {
  const glbPath = positional[1];
  const specPath = flag("spec");
  if (!glbPath || typeof specPath !== "string") throw new Error("judge 需要 <glb> 与 --spec <spec.json>");
  const spec = loadSpec(specPath);
  const m = measureAll(glbPath, spec);
  const ev = evaluateRules(m, spec);

  console.log(`\nSceneJudge · ${m.target}`);
  console.log(`spec: ${path.basename(specPath)}  (${spec.source ?? "unknown"} / ${spec.rules.length} 条)`);
  console.log(`三角 ${m.contract.triangleCount}  顶点 ${m.contract.vertexCount}  网格 ${m.contract.meshCount}  材质 ${m.contract.materialCount}`);
  if (m.probes) {
    const ps = Object.entries(m.probes);
    console.log(
      "测线 " +
        ps
          .map(([id, p]) =>
            p.station === undefined
              ? `${id}=未解析`
              : `${id}@${p.station.toFixed(2)}mm${p.stationFrom !== "literal" ? `(←${p.stationFrom})` : ""}`
          )
          .join("  ")
    );
  }
  console.log("─".repeat(112));
  console.log(formatTable(ev));
  console.log("─".repeat(112));
  const s = ev.summary;
  console.log(`verdict = ${s.verdict}   pass ${s.pass} / fail ${s.fail} / unmeasured ${s.unmeasured}`);

  const parts = m.curvature.parts.filter((p) => p.vertices >= 200);
  if (parts.length > 1) {
    console.log("\n分区读数（整模读数会被配件稀释，必须按材质单独看）");
    console.log("  struct  crease  flat   bend   verts   material");
    for (const p of parts.slice(0, 14)) {
      console.log(
        `  ${p.structureRatio.toFixed(3)}   ${p.creaseRatio.toFixed(3)}   ${p.flatRatio.toFixed(3)}  ${p.bendMean
          .toFixed(1)
          .padStart(5)}  ${String(p.vertices).padStart(6)}   ${p.material}`
      );
    }
  }

  if (m.topology.selfIntersectByMesh.length) {
    console.log("\n同壳自交归因（top 6）");
    for (const x of m.topology.selfIntersectByMesh.slice(0, 6)) {
      console.log(`  ${String(x.pairs).padStart(6)} 对 / ${String(x.triangles).padStart(6)} 面   ${x.material}  ${x.name}`);
    }
  }

  const mdPath = flag("md");
  if (typeof mdPath === "string") {
    const lines = [
      `# SceneJudge · ${m.target}`,
      "",
      `- spec: \`${path.basename(specPath)}\`（${spec.source ?? "unknown"}）`,
      `- 三角 ${m.contract.triangleCount} / 顶点 ${m.contract.vertexCount} / 网格 ${m.contract.meshCount} / 材质 ${m.contract.materialCount}`,
      `- verdict: **${s.verdict}**（pass ${s.pass} / fail ${s.fail} / unmeasured ${s.unmeasured}）`,
      "",
      "| 状态 | 规则 | 量 | 实测 | 期望 |",
      "|---|---|---|---|---|",
      ...ev.results.map((r) => {
        const mark = r.pass === true ? "ok" : r.pass === false ? "**FAIL**" : "n/a";
        const val = r.actual === null ? "—" : typeof r.actual === "number" ? r.actual.toFixed(4) : String(r.actual);
        const want = Array.isArray(r.value) ? `[${r.value.join(", ")}]` : String(r.value);
        return `| ${mark} | ${r.id} | \`${r.path}\` | ${val} | ${r.op} ${want} |`;
      }),
      "",
      `测量耗时：load ${m.timing.loadMs}ms / topology ${m.timing.topologyMs}ms / curvature ${m.timing.curvatureMs}ms / geometry ${m.timing.geometryMs}ms`,
    ];
    fs.mkdirSync(path.dirname(path.resolve(mdPath)), { recursive: true });
    fs.writeFileSync(mdPath, lines.join("\n"), "utf8");
    console.log(`report → ${mdPath}`);
  }
  return s.verdict === "blocked" ? 2 : s.verdict === "fail" ? 1 : 0;
}

function flatten(obj, prefix = "", out = {}) {
  for (const [k, v] of Object.entries(obj)) {
    const p = prefix ? `${prefix}.${k}` : k;
    if (v && typeof v === "object" && !Array.isArray(v)) flatten(v, p, out);
    else if (typeof v === "number") out[p] = v;
  }
  return out;
}

function cmdSilhouette() {
  const glbPath = positional[1];
  const vs = flag("vs");
  if (!glbPath || typeof vs !== "string") throw new Error("silhouette 需要 <glb> 与 --vs <glb|png>");
  const size = Number(flag("size", 512));
  const margin = Number(flag("margin", 0.08));
  const view = String(flag("view", "front"));
  const cropRaw = flag("crop");
  const crop =
    typeof cropRaw === "string" ? cropRaw.split(",").map((v) => Number(v.trim())) : null;
  if (crop && (crop.length !== 4 || crop.some((v) => !Number.isFinite(v)))) {
    throw new Error("--crop 需要 4 个 0–1 的数：u0,v0,u1,v1（v 从顶部 0 开始）");
  }

  const aGlb = weldVertices(loadGlb(glbPath, fs));
  // 裁切后内容会缩到画布一角，所以再按内容包围盒重新归一化一次，保持构图一致
  const A = normalizeMask(rasterize(aGlb, { size, margin, view, crop }), size, margin);

  const isPng = vs.toLowerCase().endsWith(".png");
  let B, kind, extra = {};
  if (isPng) {
    kind = "png";
    B = readPngMask(vs, size, margin);
    extra = { background: B.background, usedAlpha: B.usedAlpha };
  } else {
    kind = "glb";
    const bGlb = weldVertices(loadGlb(vs, fs));
    B = normalizeMask(rasterize(bGlb, { size, margin, view, crop }), size, margin);
  }

  const r = iou(A, B);
  const cov = (m) => {
    let c = 0;
    for (let i = 0; i < m.mask.length; i++) c += m.mask[i];
    return c / m.mask.length;
  };
  console.log(`\nSceneJudge · silhouette  ${path.basename(glbPath)}  vs  ${path.basename(vs)}`);
  console.log(`视图 ${view}  画布 ${size}²  对比对象 ${kind}${crop ? `  裁切 [${crop.join(", ")}]` : ""}`);
  if (kind === "png") console.log(`背景 ${extra.background}  用 alpha ${extra.usedAlpha}`);
  console.log("─".repeat(72));
  console.log(`覆盖率  A ${(cov(A) * 100).toFixed(2)}%   B ${(cov(B) * 100).toFixed(2)}%`);
  console.log(`交 ${r.intersect}  并 ${r.union}`);
  console.log(`IoU = ${r.iou.toFixed(4)}`);
  console.log(`只 A 有 ${(r.onlyA * 100).toFixed(1)}%   只 B 有 ${(r.onlyB * 100).toFixed(1)}%`);

  const outDir = flag("out");
  if (typeof outDir === "string") {
    fs.mkdirSync(outDir, { recursive: true });
    const base = `silhouette_${view}`;
    fs.writeFileSync(path.join(outDir, `${base}_overlay.png`), encodePng(overlay(A, B)));
    fs.writeFileSync(path.join(outDir, `${base}_edges.png`), encodePng(edges(A, B)));
    console.log(`叠图 → ${path.join(outDir, `${base}_overlay.png`)}`);
    console.log(`轮廓 → ${path.join(outDir, `${base}_edges.png`)}`);
    fs.writeFileSync(
      path.join(outDir, `${base}_iou.json`),
      JSON.stringify({ view, size, crop, kind, a: path.basename(glbPath), b: path.basename(vs), ...r, coverageA: cov(A), coverageB: cov(B) }, null, 2),
      "utf8"
    );
  }
  return r.iou > 0 ? 0 : 1;
}

function cmdHeatmap() {
  const glbPath = positional[1];
  const outPath = flag("out");
  if (!glbPath || typeof outPath !== "string") throw new Error("heatmap 需要 <glb> 与 --out <file.png>");
  const size = Number(flag("size", 768));
  const margin = Number(flag("margin", 0.06));
  const view = String(flag("view", "front"));
  const cropRaw = flag("crop");
  const crop = typeof cropRaw === "string" ? cropRaw.split(",").map((v) => Number(v.trim())) : null;
  if (crop && (crop.length !== 4 || crop.some((v) => !Number.isFinite(v)))) {
    throw new Error("--crop 需要 4 个 0–1 的数：u0,v0,u1,v1");
  }
  const glb = weldVertices(loadGlb(glbPath, fs));
  const angles = vertexMaxAngle(glb);
  const img = renderHeatmap(glb, angles, { size, margin, view, crop });
  // 统计分档占比，控制台也给一份数字，免得只靠看图
  const bins = new Array(img.legend.length).fill(0);
  for (let i = 0; i < angles.length; i++) bins[bandOf(angles[i])]++;
  const total = angles.length || 1;
  console.log(`\nSceneJudge · heatmap  ${path.basename(glbPath)}  视图 ${view}  ${size}²`);
  console.log("─".repeat(72));
  for (let i = 0; i < img.legend.length; i++) {
    const l = img.legend[i];
    const up = l.upToDeg === null || !Number.isFinite(l.upToDeg) ? "∞" : l.upToDeg;
    console.log(`  <${String(up).padStart(3)}°  ${(bins[i] / total * 100).toFixed(2).padStart(6)}%  ${l.name}`);
  }
  fs.mkdirSync(path.dirname(path.resolve(outPath)), { recursive: true });
  fs.writeFileSync(outPath, encodePng(withLegend(img, img.legend)));
  console.log(`\n热力图 → ${outPath}`);
  return 0;
}

function cmdProfile() {
  const glbPath = positional[1];
  const outDir = flag("out");
  if (!glbPath) throw new Error("profile 需要 <glb>");
  const axis = String(flag("axis", "x"));
  const fixed = Number(flag(axis === "x" ? "y" : "x"));
  const from = Number(flag("from", axis === "x" ? flag("x0", -0.04) : flag("y0")));
  const to = Number(flag("to", axis === "x" ? flag("x1", 0.04) : flag("y1")));
  const samples = Number(flag("samples", 320));
  const zFar = Number(flag("zfar", 2.0));
  if (!Number.isFinite(fixed)) throw new Error(`profile 需要 --${axis === "x" ? "y" : "x"} <米>（测线固定坐标）`);
  if (!Number.isFinite(from) || !Number.isFinite(to)) throw new Error("profile 需要 --from / --to");

  const glb = weldVertices(loadGlb(glbPath, fs));
  const onlyRaw = flag("only");
  const materials = typeof onlyRaw === "string" ? onlyRaw.split(",").map((s) => s.trim()) : undefined;
  const prof =
    axis === "x"
      ? profileAlongX(glb, { y: fixed, x0: from, x1: to, samples, zFar, materials })
      : profileAlongY(glb, { x: fixed, from, to, samples, zFar, materials });
  const sig = analyzeProfile(prof);

  const mm = (v) => (v * 1000).toFixed(2);
  console.log(`\nSceneJudge · profile  ${path.basename(glbPath)}`);
  console.log(
    `测线 ${axis === "x" ? `y = ${mm(fixed)} mm，x` : `x = ${mm(fixed)} mm，y`} ∈ [${mm(from)}, ${mm(to)}] mm，${samples} 采样，命中 ${prof.hitCount}/${samples}`
  );
  console.log("─".repeat(72));
  if (!sig.ok) {
    console.log(`签名提取失败：${sig.reason}（候选三角 ${prof.candidates}）`);
    return 1;
  }
  console.log(`形状判定      ${sig.shape}`);
  console.log(`峰高          ${(sig.peakHeight * 1000).toFixed(3)} mm  @ ${axis} = ${mm(sig.peakX)} mm`);
  console.log(`半高宽 FWHM   ${mm(sig.fwhm)} mm`);
  console.log(`平台宽度      ${mm(sig.plateauWidth)} mm  （平台度 ${sig.plateauRatio.toFixed(3)}）`);
  console.log(`峰顶曲率      ${sig.peakCurvature.toFixed(1)} 1/m²`);
  console.log(`局部突出度    ${(sig.localProminence * 1000).toFixed(3)} mm  （${sig.prominenceBasis}，高宽比 ${sig.prominenceAspect.toFixed(4)}）`);
  console.log(`趋势回退量    ${(sig.reversal * 1000).toFixed(3)} mm  （趋势 ${sig.trend}）`);
  console.log(`局部极大      ${sig.localMaxima} 个`);

  if (typeof outDir === "string") {
    fs.mkdirSync(outDir, { recursive: true });
    const rel = prof.xs.map((x, i) => (Number.isFinite(prof.zs[i]) ? prof.zs[i] - sig.baseline : NaN));
    fs.writeFileSync(
      path.join(outDir, "profile.json"),
      JSON.stringify({ file: path.basename(glbPath), axis, fixed, from, to, samples, hitCount: prof.hitCount, signature: sig, curve: { x: Array.from(prof.xs), h: rel } }, null, 2),
      "utf8"
    );
    const img = plotSeries(960, 380, [
      { xs: Array.from(prof.xs), ys: rel, color: [36, 74, 150], width: 2, markPeak: true },
    ]);
    fs.writeFileSync(path.join(outDir, "profile.png"), encodePng(img));
    console.log(`\n曲线 → ${path.join(outDir, "profile.png")}`);
    console.log(`数据 → ${path.join(outDir, "profile.json")}`);
  }
  return 0;
}

function cmdDiff() {
  const [aPath, bPath] = [positional[1], positional[2]];
  if (!aPath || !bPath) throw new Error("diff 需要 <a.json> <b.json>");
  const a = JSON.parse(fs.readFileSync(aPath, "utf8"));
  const b = JSON.parse(fs.readFileSync(bPath, "utf8"));
  const fa = flatten(a);
  const fb = flatten(b);
  const keys = [...new Set([...Object.keys(fa), ...Object.keys(fb)])].sort();
  const rows = [];
  for (const k of keys) {
    if (k.startsWith("timing.") || k.startsWith("geometry.bbox.min") || k.startsWith("geometry.bbox.max")) continue;
    const av = fa[k], bv = fb[k];
    if (av === undefined || bv === undefined) continue;
    if (Math.abs(bv - av) < 1e-9) continue;
    const rel = av !== 0 ? (bv - av) / Math.abs(av) : Infinity;
    rows.push({ key: k, a: av, b: bv, rel });
  }
  rows.sort((x, y) => Math.abs(y.rel) - Math.abs(x.rel));
  console.log(`${path.basename(aPath)}  →  ${path.basename(bPath)}   变化项 ${rows.length}`);
  console.log("─".repeat(96));
  for (const r of rows.slice(0, 40)) {
    const rel = Number.isFinite(r.rel) ? `${(r.rel * 100).toFixed(1)}%` : "新增";
    console.log(`${r.key.padEnd(44)} ${r.a.toFixed(4).padStart(12)} → ${r.b.toFixed(4).padStart(12)}  ${rel.padStart(9)}`);
  }
  return 0;
}

try {
  const code =
    cmd === "measure" ? cmdMeasure()
    : cmd === "judge" ? cmdJudge()
    : cmd === "silhouette" ? cmdSilhouette()
    : cmd === "heatmap" ? cmdHeatmap()
    : cmd === "profile" ? cmdProfile()
    : cmd === "diff" ? cmdDiff()
    : (console.log("用法：node index.mjs measure|judge|silhouette|heatmap|profile|diff ..."), 3);
  process.exit(code);
} catch (err) {
  console.error(`SceneJudge 错误：${err.message}`);
  process.exit(3);
}
