import fs from "node:fs";
import { loadGlb } from "./src/glb.mjs";
import { weldVertices } from "./src/weld.mjs";
const [a,b,mat] = process.argv.slice(2);
function bb(path){
  const g = weldVertices(loadGlb(path, fs));
  let mn=[1e9,1e9,1e9], mx=[-1e9,-1e9,-1e9], n=0;
  g.meshes.forEach(m=>{ if(m.material!==mat) return;
    for(let t=0;t<m.triangleCount;t++) for(let k=0;k<3;k++){
      const v=g.indices[m.firstIndex+t*3+k]; n++;
      for(let c=0;c<3;c++){ const p=g.positions[v*3+c]; if(p<mn[c])mn[c]=p; if(p>mx[c])mx[c]=p; }
    }});
  return {mn:mn.map(x=>+(x*1000).toFixed(3)), mx:mx.map(x=>+(x*1000).toFixed(3)), cornerRefs:n};
}
const A=bb(a), B=bb(b);
console.log("A", JSON.stringify(A));
console.log("B", JSON.stringify(B));
console.log("Δmin(mm)", A.mn.map((x,i)=>+(B.mn[i]-x).toFixed(3)), "Δmax(mm)", A.mx.map((x,i)=>+(B.mx[i]-x).toFixed(3)));