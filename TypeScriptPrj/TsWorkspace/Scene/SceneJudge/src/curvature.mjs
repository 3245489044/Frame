// 曲率 / 结构测量器 —— 回答「这个形状有没有结构」，与它是什么东西无关。
//
// 这一层是评判框架里最容易被忽略、却最能区分「面团」和「结构」的部分。
// 只用三角数、只用肉眼「像不像」，都测不出它；必须看法线的**分布**。
//
// 三个量：
//   aniso       邻域法线协方差的主特征值分裂：(λ1−λ2)/(λ1+λ2+λ3)
//               球面上邻域法线朝各方向散开 → 三个 λ 相近 → aniso≈0（面团）
//               柱面/折边上法线只沿一个方向变 → λ1≫λ2 → aniso 高（有棱/有沟）
//   bend        邻域法线相对中心法线的最大偏角 / 平均边长（弧度/米）= 弯曲强度
//   creaseRatio 邻域最大偏角 > 40° 的顶点占比（真正意义上的硬边比例）
//
// 三个都只看**局部**，所以与模型的语义、朝向、尺度无关，任何网格都能测。

function normalize(v) {
  const l = Math.hypot(v[0], v[1], v[2]) || 1;
  return [v[0] / l, v[1] / l, v[2] / l];
}

/** 3×3 对称矩阵的特征值（Jacobi 迭代），返回降序三元组。 */
function eigen3(m) {
  const a = [
    [m[0], m[1], m[2]],
    [m[1], m[3], m[4]],
    [m[2], m[4], m[5]],
  ];
  for (let sweep = 0; sweep < 24; sweep++) {
    let off = 0;
    for (let p = 0; p < 3; p++) for (let q = p + 1; q < 3; q++) off += a[p][q] * a[p][q];
    if (off < 1e-18) break;
    for (let p = 0; p < 3; p++) {
      for (let q = p + 1; q < 3; q++) {
        if (Math.abs(a[p][q]) < 1e-18) continue;
        const theta = (a[q][q] - a[p][p]) / (2 * a[p][q]);
        const t = Math.sign(theta || 1) / (Math.abs(theta) + Math.sqrt(theta * theta + 1));
        const c = 1 / Math.sqrt(t * t + 1);
        const s = t * c;
        for (let k = 0; k < 3; k++) {
          const akp = a[k][p], akq = a[k][q];
          a[k][p] = c * akp - s * akq;
          a[k][q] = s * akp + c * akq;
        }
        for (let k = 0; k < 3; k++) {
          const apk = a[p][k], aqk = a[q][k];
          a[p][k] = c * apk - s * aqk;
          a[q][k] = s * apk + c * aqk;
        }
      }
    }
  }
  return [a[0][0], a[1][1], a[2][2]].sort((x, y) => y - x);
}

function quantile(sorted, p) {
  if (sorted.length === 0) return 0;
  const i = Math.min(sorted.length - 1, Math.max(0, Math.round((sorted.length - 1) * p)));
  return sorted[i];
}

/** 逐顶点「邻域法线最大偏角」（弧度）。热力图与定位缺陷时用。 */
export function vertexMaxAngle(glb) {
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
  const vertN = new Float64Array(nv * 3);
  const incident = Array.from({ length: nv }, () => []);
  for (let t = 0; t < nt; t++)
    for (let e = 0; e < 3; e++) {
      const v = idx[t * 3 + e];
      vertN[v * 3] += faceN[t * 3];
      vertN[v * 3 + 1] += faceN[t * 3 + 1];
      vertN[v * 3 + 2] += faceN[t * 3 + 2];
      incident[v].push(t);
    }
  const out = new Float32Array(nv);
  for (let v = 0; v < nv; v++) {
    const n = normalize([vertN[v * 3], vertN[v * 3 + 1], vertN[v * 3 + 2]]);
    let maxAng = 0;
    for (const t of incident[v]) {
      const u = normalize([faceN[t * 3], faceN[t * 3 + 1], faceN[t * 3 + 2]]);
      const c = Math.min(1, Math.max(-1, u[0] * n[0] + u[1] * n[1] + u[2] * n[2]));
      const a = Math.acos(c);
      if (a > maxAng) maxAng = a;
    }
    out[v] = maxAng;
  }
  return out;
}

export function measureCurvature(glb) {  const pos = glb.positions;
  const idx = glb.indices;
  const nv = glb.vertexCount;
  const nt = glb.triangleCount;

  // ── 面法线（面积加权）──
  const faceN = new Float64Array(nt * 3);
  for (let t = 0; t < nt; t++) {
    const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
    const ax = pos[i1 * 3] - pos[i0 * 3], ay = pos[i1 * 3 + 1] - pos[i0 * 3 + 1], az = pos[i1 * 3 + 2] - pos[i0 * 3 + 2];
    const bx = pos[i2 * 3] - pos[i0 * 3], by = pos[i2 * 3 + 1] - pos[i0 * 3 + 1], bz = pos[i2 * 3 + 2] - pos[i0 * 3 + 2];
    const nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
    faceN[t * 3] = nx;
    faceN[t * 3 + 1] = ny;
    faceN[t * 3 + 2] = nz;
  }

  // ── 顶点法线 + 顶点→面邻接 ──
  const vertN = new Float64Array(nv * 3);
  const incident = Array.from({ length: nv }, () => []);
  for (let t = 0; t < nt; t++) {
    for (let e = 0; e < 3; e++) {
      const v = idx[t * 3 + e];
      vertN[v * 3] += faceN[t * 3];
      vertN[v * 3 + 1] += faceN[t * 3 + 1];
      vertN[v * 3 + 2] += faceN[t * 3 + 2];
      incident[v].push(t);
    }
  }
  for (let v = 0; v < nv; v++) {
    const n = normalize([vertN[v * 3], vertN[v * 3 + 1], vertN[v * 3 + 2]]);
    vertN[v * 3] = n[0];
    vertN[v * 3 + 1] = n[1];
    vertN[v * 3 + 2] = n[2];
  }

  // ── 三角形 → 材质（用于分区测量）──
  // 整模读数会被配件稀释：一张光滑的脸 + 一堆有折边的衣服 = 「看起来有结构」。
  // 所以每个量都要能按材质/部件单独读，否则「面团脸」永远测不出来。
  const triMat = new Array(nt).fill(null);
  glb.meshes.forEach((m) => {
    const t0 = m.firstIndex / 3;
    const t1 = t0 + m.triangleCount;
    for (let t = t0; t < t1; t++) triMat[t] = m.material ?? m.name ?? "unknown";
  });
  const part = new Map(); // material → { verts, crease, flat, struct, bendSum }

  // ── 逐顶点：邻域法线协方差 → 各向异性；邻域最大偏角 → 弯曲强度 ──
  const aniso = [];
  const bend = [];
  const coherence = [];
  let creaseVerts = 0;
  let flatVerts = 0;
  let structureVerts = 0;
  const CREASE_RAD = (40 * Math.PI) / 180;
  const FLAT_RAD = (3 * Math.PI) / 180;
  const STRUCT_RAD = (15 * Math.PI) / 180;

  for (let v = 0; v < nv; v++) {
    const faces = incident[v];
    if (faces.length < 3) continue;
    const nv3 = [vertN[v * 3], vertN[v * 3 + 1], vertN[v * 3 + 2]];

    let mx = 0, my = 0, mz = 0, wsum = 0;
    let maxAng = 0;
    let perim = 0;
    // 法线偏移的主方向集中度：Σd 的模 ÷ Σ|d|
    // 柱面/沟槽上所有法线朝同一侧偏 → 接近 1；球面/鞍面上朝各方向散开 → 接近 0
    let sx = 0, sy = 0, sz = 0, smag = 0;
    for (const t of faces) {
      const a = [faceN[t * 3], faceN[t * 3 + 1], faceN[t * 3 + 2]];
      const la = Math.hypot(a[0], a[1], a[2]);
      if (la < 1e-18) continue;
      const u = normalize(a);
      mx += u[0]; my += u[1]; mz += u[2]; wsum++;
      const c = Math.min(1, Math.max(-1, u[0] * nv3[0] + u[1] * nv3[1] + u[2] * nv3[2]));
      const ang = Math.acos(c);
      if (ang > maxAng) maxAng = ang;
      sx += u[0] - nv3[0]; sy += u[1] - nv3[1]; sz += u[2] - nv3[2];
      smag += Math.hypot(u[0] - nv3[0], u[1] - nv3[1], u[2] - nv3[2]);
    }
    if (wsum === 0) continue;
    coherence.push(smag > 1e-12 ? Math.hypot(sx, sy, sz) / smag : 0);
    mx /= wsum; my /= wsum; mz /= wsum;

    // 协方差（去均值后的二阶矩）
    let cxx = 0, cyy = 0, czz = 0, cxy = 0, cxz = 0, cyz = 0;
    for (const t of faces) {
      const u = normalize([faceN[t * 3], faceN[t * 3 + 1], faceN[t * 3 + 2]]);
      const dx = u[0] - mx, dy = u[1] - my, dz = u[2] - mz;
      cxx += dx * dx; cyy += dy * dy; czz += dz * dz;
      cxy += dx * dy; cxz += dx * dz; cyz += dy * dz;
    }
    const inv = 1 / wsum;
    const [l1, l2, l3] = eigen3([cxx * inv, cxy * inv, cxz * inv, cyy * inv, cyz * inv, czz * inv]);
    const denom = l1 + l2 + l3;
    aniso.push(denom > 1e-12 ? (l1 - l2) / denom : 0);

    // 弯曲强度：用 incident 面的平均边长归一
    for (const t of faces) {
      const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
      const d = (p, q) =>
        Math.hypot(pos[p * 3] - pos[q * 3], pos[p * 3 + 1] - pos[q * 3 + 1], pos[p * 3 + 2] - pos[q * 3 + 2]);
      perim += d(i0, i1) + d(i1, i2) + d(i2, i0);
    }
    const avgEdge = perim / (faces.length * 3) || 1e-6;
    bend.push(maxAng / avgEdge);
    if (maxAng > CREASE_RAD) creaseVerts++;
    if (maxAng < FLAT_RAD) flatVerts++;
    if (maxAng > STRUCT_RAD) structureVerts++;

    const mat = triMat[faces[0]];
    let p = part.get(mat);
    if (!p) part.set(mat, (p = { verts: 0, crease: 0, flat: 0, struct: 0, bendSum: 0 }));
    p.verts++;
    if (maxAng > CREASE_RAD) p.crease++;
    if (maxAng < FLAT_RAD) p.flat++;
    if (maxAng > STRUCT_RAD) p.struct++;
    p.bendSum += maxAng / avgEdge;
  }

  aniso.sort((a, b) => a - b);
  bend.sort((a, b) => a - b);
  coherence.sort((a, b) => a - b);

  return {
    measuredVertices: aniso.length,
    anisotropy: {
      median: quantile(aniso, 0.5),
      p75: quantile(aniso, 0.75),
      p90: quantile(aniso, 0.9),
      p99: quantile(aniso, 0.99),
      max: aniso.length ? aniso[aniso.length - 1] : 0,
    },
    coherence: {
      median: quantile(coherence, 0.5),
      p10: quantile(coherence, 0.1),
      p90: quantile(coherence, 0.9),
    },
    bend: {
      median: quantile(bend, 0.5),
      p90: quantile(bend, 0.9),
      p99: quantile(bend, 0.99),
    },
    creaseVertexRatio: aniso.length ? creaseVerts / aniso.length : 0,
    flatVertexRatio: aniso.length ? flatVerts / aniso.length : 0,
    structureVertexRatio: aniso.length ? structureVerts / aniso.length : 0,
    // 「缓坡」= 既不平（>3°）也不成折（<15°）的那一段。
    // 这是「面团脸」的几何定义：五官没有折线界定，全靠 3°–15° 的缓坡过渡，
    // 于是每一处都"有点像又不太像"。比值越高，特征越糊。
    slopeVertexRatio: aniso.length ? (aniso.length - flatVerts - structureVerts) / aniso.length : 0,
    parts: [...part.entries()]
      .map(([material, p]) => ({
        material,
        vertices: p.verts,
        structureRatio: p.verts ? p.struct / p.verts : 0,
        creaseRatio: p.verts ? p.crease / p.verts : 0,
        flatRatio: p.verts ? p.flat / p.verts : 0,
        slopeRatio: p.verts ? (p.verts - p.flat - p.struct) / p.verts : 0,
        bendMean: p.verts ? p.bendSum / p.verts : 0,
      }))
      .sort((a, b) => b.vertices - a.vertices),
  };
}
