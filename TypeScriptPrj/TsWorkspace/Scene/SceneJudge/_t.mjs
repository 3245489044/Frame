import fs from "node:fs";
import { loadGlb } from "./src/glb.mjs";
import { weldVertices } from "./src/weld.mjs";
import { measureShellBudget } from "./src/shell.mjs";
const g = weldVertices(loadGlb(process.argv[2], fs));
const { parts } = measureShellBudget(g);
// 配方里声明的壳厚（米）→ 半厚（mm）
const declared = { m_hair: 10, m_cloth: 12, m_cloth2: 8, m_dark: 5, m_metal: 7, m_spec: 6, m_glow: 0 };
console.log("材质        顶点   minR   p01R   p05R   中位R   安全壳厚   声明壳厚   半厚/ p01R");
for (const p of parts) {
  const t = declared[p.material] ?? null;
  const ratio = t != null && p.p01Radius_mm > 0 ? (t / 2 / p.p01Radius_mm) : null;
  console.log(
    p.material.padEnd(11),
    String(p.vertices).padStart(6),
    String(p.minRadius_mm).padStart(6),
    String(p.p01Radius_mm).padStart(6),
    String(p.p05Radius_mm).padStart(6),
    String(p.medianRadius_mm).padStart(7),
    String(p.safeThickness_mm).padStart(9) + "mm",
    (t == null ? "-" : String(t).padStart(6) + "mm"),
    ratio == null ? "-" : ratio.toFixed(2) + (ratio > 1 ? "  超" : ""),
  );
}