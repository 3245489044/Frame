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
import { measureCurvature } from "./src/curvature.mjs";
import { measureGeometry } from "./src/geometry.mjs";
import { evaluateRules, formatTable } from "./src/rules.mjs";

const argv = process.argv.slice(2);
const cmd = argv[0];
const positional = argv.filter((a) => !a.startsWith("--"));
const flag = (name, fallback = undefined) => {
  const i = argv.indexOf(`--${name}`);
  return i >= 0 ? (argv[i + 1] && !argv[i + 1].startsWith("--") ? argv[i + 1] : true) : fallback;
};

function measureAll(glbPath) {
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
  const m = measureAll(glbPath);
  const ev = evaluateRules(m, spec);

  console.log(`\nSceneJudge · ${m.target}`);
  console.log(`spec: ${path.basename(specPath)}  (${spec.source ?? "unknown"} / ${spec.rules.length} 条)`);
  console.log(`三角 ${m.contract.triangleCount}  顶点 ${m.contract.vertexCount}  网格 ${m.contract.meshCount}  材质 ${m.contract.materialCount}`);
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
  const code = cmd === "measure" ? cmdMeasure() : cmd === "judge" ? cmdJudge() : cmd === "diff" ? cmdDiff() : (console.log("用法：node index.mjs measure|judge|diff ..."), 3);
  process.exit(code);
} catch (err) {
  console.error(`SceneJudge 错误：${err.message}`);
  process.exit(3);
}
