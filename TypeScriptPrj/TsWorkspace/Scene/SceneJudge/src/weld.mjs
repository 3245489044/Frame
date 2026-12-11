// 顶点焊接 —— 在测量之前，把「同一位置的不同顶点」合并成一个。
//
// 为什么必须有这一步：建模器为硬边/UV 缝/法线分裂会复制顶点，同一处几何在缓冲区里
// 躺着 2–3 个顶点。如果不焊接：
//   · 折边两侧的顶点互不相邻 → 检测不到折边（自验里立方体 crease=0 就是这个原因）
//   · 每条真实边的两侧顶点不同 → 全部被算成开放边（立方体报出 24 条虚假边界）
//   · 真正相邻的两个面被当成「无共享顶点」→ 误报自交
// 焊接只合并位置，不动三角顺序，所以「三角形 → 网格」的归属表仍然有效。
//
// **焊接范围限定在同一网格内**（per-mesh welding）。
// 早期版本按全局位置焊接，把相邻的不同件也合并了 —— 装配式模型里发盖与头壳、
// 袖子与躯干常常在一个顶点位置上贴着，全局焊接会把它们当成同一个顶点：
//   · 一个件的改动会污染另一件的读数（实测：只把发盖外扩 5 mm，m_skin 的斜率占比
//     从 0.1345 掉到 0.1037，而脸一个顶点都没动）
//   · 两件贴合的三角被算成「共享顶点」而被排除，同件自交被漏报
// 不同件之间的贴合是「装配关系」，不是「同一张面的连续性」，不该合并。

const Q = 1e5; // 0.01 mm 量化

export function weldVertices(glb, eps = 1 / Q) {
  const pos = glb.positions;
  const nv = glb.vertexCount;
  const q = 1 / eps;
  const map = new Map();
  const oldToNew = new Int32Array(nv).fill(-1);
  const newPos = [];
  // 每个顶点属于哪个网格：焊接键里带上网格号，跨件不合并。
  const vertMesh = new Int32Array(nv).fill(-1);
  glb.meshes.forEach((m, mi) => {
    const first = m.firstVertex ?? 0;
    const count = m.vertexCount ?? 0;
    for (let i = first; i < first + count; i++) vertMesh[i] = mi;
  });
  for (let i = 0; i < nv; i++) {
    const k = `${vertMesh[i]}|${Math.round(pos[i * 3] * q)},${Math.round(pos[i * 3 + 1] * q)},${Math.round(pos[i * 3 + 2] * q)}`;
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
