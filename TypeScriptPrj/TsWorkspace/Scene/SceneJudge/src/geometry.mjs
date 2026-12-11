// 几何测量器 —— 回答「这个形状的尺度和对称对不对」。
//
// 全部与语义无关，任何网格都能算：
//   bbox / size / aspect      尺度与比例
//   surfaceArea / volume      表面积（体积对非闭合壳无意义，用 signedVolume 的绝对值并标注 closed）
//   minFeature                最小特征尺度 = 边长 p5。小于它两倍的特征在渲染里必然糊掉
//   symmetryDeviation         镜像后最近点距离的中位数（找出最佳对称平面固定为 x=0）
//   closedness                开放边界环数 ÷ 面数（壳是否闭合）

function quantile(sorted, p) {
  if (!sorted.length) return 0;
  const i = Math.min(sorted.length - 1, Math.max(0, Math.round((sorted.length - 1) * p)));
  return sorted[i];
}

/** 顶点镜像后到原网格的最近距离（用 0.5 mm 栅格哈希近似，够判断对称性）。 */
function symmetryDeviation(pos, nv) {
  const cell = 0.0005;
  const map = new Map();
  const k = (x, y, z) => `${x},${y},${z}`;
  for (let i = 0; i < nv; i++) {
    const x = Math.round(pos[i * 3] / cell), y = Math.round(pos[i * 3 + 1] / cell), z = Math.round(pos[i * 3 + 2] / cell);
    const kk = k(x, y, z);
    if (!map.has(kk)) map.set(kk, i);
  }
  const samples = Math.min(nv, 4000);
  const step = Math.max(1, Math.floor(nv / samples));
  const devs = [];
  for (let i = 0; i < nv; i += step) {
    const mx = -pos[i * 3], my = pos[i * 3 + 1], mz = pos[i * 3 + 2];
    const bx = Math.round(mx / cell), by = Math.round(my / cell), bz = Math.round(mz / cell);
    let best = Infinity;
    for (let dx = -2; dx <= 2; dx++)
      for (let dy = -2; dy <= 2; dy++)
        for (let dz = -2; dz <= 2; dz++) {
          const j = map.get(k(bx + dx, by + dy, bz + dz));
          if (j === undefined) continue;
          const d = Math.hypot(pos[j * 3] - mx, pos[j * 3 + 1] - my, pos[j * 3 + 2] - mz);
          if (d < best) best = d;
        }
    devs.push(Number.isFinite(best) ? best : 0.01);
  }
  devs.sort((a, b) => a - b);
  return { median: quantile(devs, 0.5), p90: quantile(devs, 0.9) };
}

export function measureGeometry(glb) {
  const pos = glb.positions;
  const idx = glb.indices;
  const nv = glb.vertexCount;
  const nt = glb.triangleCount;

  const min = [Infinity, Infinity, Infinity];
  const max = [-Infinity, -Infinity, -Infinity];
  for (let i = 0; i < nv; i++) {
    for (let a = 0; a < 3; a++) {
      const v = pos[i * 3 + a];
      if (v < min[a]) min[a] = v;
      if (v > max[a]) max[a] = v;
    }
  }
  const size = [max[0] - min[0], max[1] - min[1], max[2] - min[2]];
  const center = [(max[0] + min[0]) / 2, (max[1] + min[1]) / 2, (max[2] + min[2]) / 2];

  let area = 0;
  let vol6 = 0;
  const edgeLens = [];
  for (let t = 0; t < nt; t++) {
    const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
    const a = [pos[i0 * 3], pos[i0 * 3 + 1], pos[i0 * 3 + 2]];
    const b = [pos[i1 * 3], pos[i1 * 3 + 1], pos[i1 * 3 + 2]];
    const c = [pos[i2 * 3], pos[i2 * 3 + 1], pos[i2 * 3 + 2]];
    const ab = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
    const ac = [c[0] - a[0], c[1] - a[1], c[2] - a[2]];
    const nx = ab[1] * ac[2] - ab[2] * ac[1];
    const ny = ab[2] * ac[0] - ab[0] * ac[2];
    const nz = ab[0] * ac[1] - ab[1] * ac[0];
    area += 0.5 * Math.hypot(nx, ny, nz);
    vol6 += a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0]);
    edgeLens.push(Math.hypot(ab[0], ab[1], ab[2]));
    edgeLens.push(Math.hypot(ac[0], ac[1], ac[2]));
    edgeLens.push(Math.hypot(c[0] - b[0], c[1] - b[1], c[2] - b[2]));
  }
  edgeLens.sort((x, y) => x - y);

  return {
    bbox: { min, max, center, size },
    aspect: { w: size[0], h: size[1], d: size[2], wh: size[0] / (size[1] || 1), wd: size[0] / (size[2] || 1) },
    surfaceArea: area,
    volumeAbs: Math.abs(vol6 / 6),
    edge: {
      p5: quantile(edgeLens, 0.05),
      median: quantile(edgeLens, 0.5),
      p95: quantile(edgeLens, 0.95),
      max: edgeLens.length ? edgeLens[edgeLens.length - 1] : 0,
    },
    minFeature: quantile(edgeLens, 0.05),
    symmetryDeviation: symmetryDeviation(pos, nv),
  };
}
