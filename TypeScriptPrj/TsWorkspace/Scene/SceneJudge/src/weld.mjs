// 顶点焊接 —— 在测量之前，把「同一位置的不同顶点」合并成一个。
//
// 为什么必须有这一步：建模器为硬边/UV 缝/法线分裂会复制顶点，同一处几何在缓冲区里
// 躺着 2–3 个顶点。如果不焊接：
//   · 折边两侧的顶点互不相邻 → 检测不到折边（自验里立方体 crease=0 就是这个原因）
//   · 每条真实边的两侧顶点不同 → 全部被算成开放边（立方体报出 24 条虚假边界）
//   · 真正相邻的两个面被当成「无共享顶点」→ 误报自交
// 焊接只合并位置，不动三角顺序，所以「三角形 → 网格」的归属表仍然有效。

const Q = 1e5; // 0.01 mm 量化

export function weldVertices(glb, eps = 1 / Q) {
  const pos = glb.positions;
  const nv = glb.vertexCount;
  const q = 1 / eps;
  const map = new Map();
  const oldToNew = new Int32Array(nv).fill(-1);
  const newPos = [];
  for (let i = 0; i < nv; i++) {
    const k = `${Math.round(pos[i * 3] * q)},${Math.round(pos[i * 3 + 1] * q)},${Math.round(pos[i * 3 + 2] * q)}`;
    let id = map.get(k);
    if (id === undefined) {
      id = newPos.length / 3;
      map.set(k, id);
      newPos.push(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
    }
    oldToNew[i] = id;
  }

  const idx = new Uint32Array(glb.indices.length);
  let degenerateAfterWeld = 0;
  for (let t = 0; t < glb.triangleCount; t++) {
    const a = oldToNew[glb.indices[t * 3]];
    const b = oldToNew[glb.indices[t * 3 + 1]];
    const c = oldToNew[glb.indices[t * 3 + 2]];
    idx[t * 3] = a;
    idx[t * 3 + 1] = b;
    idx[t * 3 + 2] = c;
    if (a === b || b === c || a === c) degenerateAfterWeld++;
  }

  return {
    positions: new Float64Array(newPos),
    indices: idx,
    vertexCount: newPos.length / 3,
    triangleCount: glb.triangleCount,
    meshes: glb.meshes,
    materialCount: glb.materialCount,
    byteLength: glb.byteLength,
    welded: {
      before: nv,
      after: newPos.length / 3,
      collapsed: nv - newPos.length / 3,
      ratio: nv ? (nv - newPos.length / 3) / nv : 0,
      degenerateAfterWeld,
    },
  };
}
