import { openShapeKernel, closeShapeKernel } from "../build/bake/shapeKernel.js";
import { bakeSweepFromParams } from "../build/bake/adapter.js";
import { expandSweepProfile } from "../build/bake/profileFormula.js";
import fs from "node:fs";
await openShapeKernel(process.env.SCENEBAKE_SHAPE_WASM);
const recipe = JSON.parse(fs.readFileSync("D:/Project/Main/Product/CharacterLab/recipes/role_deepseek.json","utf8"));
const head = recipe.decl.nodes.find(n=>n.id==="head");
const p = expandSweepProfile({ ...head.params });
const geom = bakeSweepFromParams(p);
const s = geom.userData.surface;
console.log("sides", p.sides, "stations", s.stations, "verts", geom.getAttribute("position").count);
for (const target of [0.30,0.41,0.47,0.55]) {
  const i = s.stationIndexAt(target);
  console.log(`t=${target} -> i=${i} stationT=${s.stationT[i].toFixed(4)}`);
}
const d=[]; for(let i=1;i<s.stations;i++) d.push(s.stationT[i]-s.stationT[i-1]);
console.log("step min/max", Math.min(...d).toFixed(5), Math.max(...d).toFixed(5));
for (const phi of [0,45,90,135,180,270]) {
  const sm = s.sample(0.41, phi);
  console.log(`phi=${phi} p=(${sm.point.map(v=>v.toFixed(4)).join(",")}) n=(${sm.normal.map(v=>v.toFixed(2)).join(",")})`);
}
closeShapeKernel();
