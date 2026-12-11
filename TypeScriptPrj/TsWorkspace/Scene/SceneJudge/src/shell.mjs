// 壳厚预算 —— 回答「这一件最厚能做多少毫米的壳」。
//
// 为什么要单独量这一件事：`applyShell` 把基面沿顶点法线 ±t/2 复制一份。这个操作
// 在**局部曲率半径小于 t/2** 的地方必然自我折叠（内层穿过外层），折叠面积正比于
// 该处面积，所以自交对数会立刻冲到几千。这不是「参数没调好」，是几何上的硬上限。
//
// 度量口径：把每条内边的二面角 θ 除以边长 L 当作该处的曲率 κ = θ/L，半径 R = L/θ。
// 顶点取周边所有边里最小的 R（最紧的一处），件内取 1% 分位（忽略几条退化边造成的
// 尖刺）。判定：t/2 < R 才安全，故安全壳厚 ≈ 2·R_p01，实际取值再留 25% 余量。
//
// 已知局限：边二面角是「离散曲率」，网格越粗 R 越大。所以它是**上界**，不是真值；
// 用它判断「当前壳厚是否超了」够用，用它反推「再细一倍会怎样」不行。

const Q = 1e-9;

export function measureShellBudget(glb) {
  const pos = glb.positions;
  const idx = glb.indices;
  const nv = glb.vertexCount;
  const nt = glb.triangleCount;

  const faceN = new Float64Array(nt * 3);
  for (let t = 0; t < nt; t++) {
    const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
    const ax = pos[i1 * 3] - pos[i0 * 3], ay = pos[i1 * 3 + 1] - pos[i0 * 3 + 1], az = pos[i1 * 3 + 2] - pos[i0 * 3 + 2];
    const bx = pos[i2 * 3] - pos[i0 * 3], by = pos[i2 * 3 + 1] - pos[i0 * 3 + 1], bz = pos[i2 * 3 + 2] - pos[i0 * 3 + 2];
    faceN[t * 3] = ay * bz - az * by;
    faceN[t * 3 + 1] = az * bx - ax * bz;
    faceN[t * 3 + 2] = ax * by - ay * bx;
  }

  const vertMesh = new Int32Array(nv).fill(-1);
  glb.meshes.forEach((m, mi) => {
    const first = m.firstVertex ?? 0;
    const count = m.vertexCount ?? 0;
    for (let i = first; i < first + count; i++) vertMesh[i] = mi;
  });

  // 每条边只处理一次：key = 小号 * 2^32 + 大号
  const vertR = new Float64Array(nv).fill(Infinity);
  const edgeT = new Map();
  for (let t = 0; t < nt; t++) {
    for (let e = 0; e < 3; e++) {
      const a = idx[t * 3 + e];
      const b = idx[t * 3 + ((e + 1) % 3)];
      const k = a < b ? a * 4294967296 + b : b * 4294967296 + a;
      const prev = edgeT.get(k);
      if (prev === undefined) {
        edgeT.set(k, t);
        continue;
      }
      // 已有一面：算二面角与边长
      const n0 = t, n1 = prev;
      const l0 = Math.hypot(faceN[n0 * 3], faceN[n0 * 3 + 1], faceN[n0 * 3 + 2]);
      const l1 = Math.hypot(faceN[n1 * 3], faceN[n1 * 3 + 1], faceN[n1 * 3 + 2]);
      if (l0 < Q || l1 < Q) continue;
      let c =
        (faceN[n0 * 3] * faceN[n1 * 3] + faceN[n0 * 3 + 1] * faceN[n1 * 3 + 1] + faceN[n0 * 3 + 2] * faceN[n1 * 3 + 2]) /
        (l0 * l1);
      c = Math.min(1, Math.max(-1, c));
      const theta = Math.acos(c);
      if (theta < 1e-4) continue; // 平面：半径无穷
      const L = Math.hypot(pos[b * 3] - pos[a * 3], pos[b * 3 + 1] - pos[a * 3 + 1], pos[b * 3 + 2] - pos[a * 3 + 2]);
      const R = L / theta;
      if (R < vertR[a]) vertR[a] = R;
      if (R < vertR[b]) vertR[b] = R;
    }
  }

  // 按材质聚合
  const byMat = new Map();
  for (let v = 0; v < nv; v++) {
    const mi = vertMesh[v];
    if (mi < 0) continue;
    const mat = glb.meshes[mi]?.material ?? null;
    if (!mat) continue;
    const arr = byMat.get(mat) ?? [];
    arr.push(vertR[v]);
    byMat.set(mat, arr);
  }

  const qnt = (sorted, p) => {
    if (!sorted.length) return Infinity;
    return sorted[Math.min(sorted.length - 1, Math.max(0, Math.floor(p * (sorted.length - 1))))];
  };

  const parts = [...byMat.entries()]
    .map(([material, list]) => {
      const finite = list.filter((x) => Number.isFinite(x)).sort((x, y) => x - y);
      const inf = list.length - finite.length;
      const min = finite[0] ?? Infinity;
      const p01 = qnt(finite, 0.01);
      const p05 = qnt(finite, 0.05);
      const med = qnt(finite, 0.5);
      return {
        material,
        vertices: list.length,
        flatVertices: inf,
        minRadius_mm: +(min * 1000).toFixed(2),
        p01Radius_mm: +(p01 * 1000).toFixed(2),
        p05Radius_mm: +(p05 * 1000).toFixed(2),
        medianRadius_mm: +(med * 1000).toFixed(2),
        // 安全壳厚：t/2 < R ⇒ t < 2R；再留 25% 余量
        safeThickness_mm: +(Math.max(0, 2 * p01 * 0.75) * 1000).toFixed(2),
      };
    })
    .sort((a, b) => a.p01Radius_mm - b.p01Radius_mm);

  return { parts };
}
