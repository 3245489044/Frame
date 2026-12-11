import fs from "node:fs";
import crypto from "node:crypto";
import { loadGlb } from "./src/glb.mjs";
import { weldVertices } from "./src/weld.mjs";

const [a, b, mat] = process.argv.slice(2);
function fp(path) {
  const g = weldVertices(loadGlb(path, fs));
  const parts = [];
  g.meshes.forEach((m, mi) => {
    if (m.material !== mat) return;
    for (let t = 0; t < m.triangleCount; t++) {
      for (let k = 0; k < 3; k++) {
        const v = g.indices[m.firstIndex + t * 3 + k];
        parts.push(
          g.positions[v * 3].toFixed(5),
          g.positions[v * 3 + 1].toFixed(5),
          g.positions[v * 3 + 2].toFixed(5),
        );
      }
    }
  });
  const h = crypto.createHash("sha256").update(parts.join(",")).digest("hex").slice(0, 16);
  return { tri: parts.length / 9, hash: h };
}
const A = fp(a), B = fp(b);
console.log(`A ${mat} 三角 ${A.tri} hash ${A.hash}`);
console.log(`B ${mat} 三角 ${B.tri} hash ${B.hash}`);
console.log(A.hash === B.hash ? "几何逐三角完全相同" : "几何有差异");
