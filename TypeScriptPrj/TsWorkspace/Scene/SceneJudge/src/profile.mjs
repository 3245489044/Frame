// 剖面测量器 —— 把「这个部位长什么样」压缩成一维签名。
//
// 热力图能看出差异，但说不出「差在哪」。真正可判定的量是**沿一条测线的表面深度曲线**。
// 做法：在测线上均匀取点，从正面沿 -z 打射线，取最近命中面，得到 z(x)。
//
// 这条曲线把三种截然不同的形体分开（同一部位、同一测线）：
//   脊    窄的尖峰，两侧单调下降，峰顶有折（二阶导大）
//   台面  顶部一段近似水平（平台），两侧陡降，边缘各有一个拐角
//   包    宽的钟形，无平台，峰顶圆滑（二阶导小）
//
// 三者用「峰高、半高宽、平台度、峰顶曲率、局部极大数」五个数就能区分，
// 而任何全局统计量（三角数、平均曲率、缓坡占比）都区分不了。

const EPS = 1e-9;

/** Möller–Trumbore。返回 t 或 null。 */
function rayTri(orig, dir, v0, v1, v2) {
  const e1x = v1[0] - v0[0], e1y = v1[1] - v0[1], e1z = v1[2] - v0[2];
  const e2x = v2[0] - v0[0], e2y = v2[1] - v0[1], e2z = v2[2] - v0[2];
  const hx = dir[1] * e2z - dir[2] * e2y;
  const hy = dir[2] * e2x - dir[0] * e2z;
  const hz = dir[0] * e2y - dir[1] * e2x;
  const a = e1x * hx + e1y * hy + e1z * hz;
  if (Math.abs(a) < EPS) return null;
  const f = 1 / a;
  const sx = orig[0] - v0[0], sy = orig[1] - v0[1], sz = orig[2] - v0[2];
  const u = f * (sx * hx + sy * hy + sz * hz);
  if (u < 0 || u > 1) return null;
  const qx = sy * e1z - sz * e1y;
  const qy = sz * e1x - sx * e1z;
  const qz = sx * e1y - sy * e1x;
  const v = f * (dir[0] * qx + dir[1] * qy + dir[2] * qz);
  if (v < 0 || u + v > 1) return null;
  const t = f * (e2x * qx + e2y * qy + e2z * qz);
  return t > EPS ? t : null;
}

/** 通用：沿一条直线（x 或 y 变化）从 +z 打射线，取最近命中。按另一轴分桶加速。 */
function profileAxis(glb, opts) {
  const axis = opts.axis; // "x" | "y"
  const fixed = opts.fixed; // 另一轴的固定坐标
  const from = opts.from, to = opts.to;
  const samples = opts.samples ?? 256;
  const zFar = opts.zFar ?? 1.0;

  const pos = glb.positions;
  const idx = glb.indices;
  const nt = glb.triangleCount;

  const BIN = opts.bin ?? 0.01;
  const binOf = (v) => Math.floor(v / BIN);
  const buckets = new Map();
  const bucketAxis = axis === "x" ? 1 : 0; // x 变化按 y 分桶；y 变化按 x 分桶

  // 可选的材质过滤。装配式模型里刘海会垂到鼻尖高度，射线会先打中头发——
  // 不限制材质的话，量出来的是「头发的前表面」，两次都得到同一个数（因为头发没改）。
  const only = opts.materials ? new Set(opts.materials) : null;
  const triMat = new Array(nt).fill(null);
  if (only) {
    glb.meshes.forEach((m) => {
      const t0 = m.firstIndex / 3;
      for (let t = t0; t < t0 + m.triangleCount; t++) triMat[t] = m.material ?? m.name;
    });
  }

  for (let t = 0; t < nt; t++) {
    if (only && !only.has(triMat[t])) continue;
    const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
    const a = pos[i0 * 3 + bucketAxis], b = pos[i1 * 3 + bucketAxis], c = pos[i2 * 3 + bucketAxis];
    const lo = binOf(Math.min(a, b, c));
    const hi = binOf(Math.max(a, b, c));
    for (let k = lo; k <= hi; k++) {
      let arr = buckets.get(k);
      if (!arr) buckets.set(k, (arr = []));
      arr.push(t);
    }
  }
  const cand = buckets.get(binOf(fixed)) ?? [];

  const ts = new Float64Array(samples);
  const zs = new Float64Array(samples).fill(NaN);
  const normals = new Array(samples).fill(null);
  const dir = [0, 0, -1];
  const orig = [0, 0, zFar];

  for (let s = 0; s < samples; s++) {
    const v = from + ((to - from) * s) / (samples - 1);
    ts[s] = v;
    if (axis === "x") { orig[0] = v; orig[1] = fixed; }
    else { orig[0] = fixed; orig[1] = v; }

    let bestT = Infinity;
    let hitTri = -1;
    for (const t of cand) {
      const i0 = idx[t * 3], i1 = idx[t * 3 + 1], i2 = idx[t * 3 + 2];
      const v0 = [pos[i0 * 3], pos[i0 * 3 + 1], pos[i0 * 3 + 2]];
      const v1 = [pos[i1 * 3], pos[i1 * 3 + 1], pos[i1 * 3 + 2]];
      const v2 = [pos[i2 * 3], pos[i2 * 3 + 1], pos[i2 * 3 + 2]];
      const tt = rayTri(orig, dir, v0, v1, v2);
      if (tt !== null && tt < bestT) { bestT = tt; hitTri = t; }
    }
    if (hitTri >= 0) {
      zs[s] = zFar + dir[2] * bestT;
      const i0 = idx[hitTri * 3], i1 = idx[hitTri * 3 + 1], i2 = idx[hitTri * 3 + 2];
      const ax = pos[i1 * 3] - pos[i0 * 3], ay = pos[i1 * 3 + 1] - pos[i0 * 3 + 1], az = pos[i1 * 3 + 2] - pos[i0 * 3 + 2];
      const bx = pos[i2 * 3] - pos[i0 * 3], by = pos[i2 * 3 + 1] - pos[i0 * 3 + 1], bz = pos[i2 * 3 + 2] - pos[i0 * 3 + 2];
      let nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
      const l = Math.hypot(nx, ny, nz) || 1;
      normals[s] = [nx / l, ny / l, nz / l];
    }
  }

  return {
    axis,
    fixed,
    ts,
    xs: ts,
    zs,
    normals,
    samples,
    hitCount: zs.reduce((n, v) => n + (Number.isFinite(v) ? 1 : 0), 0),
    candidates: cand.length,
  };
}

export function profileAlongX(glb, opts = {}) {
  return profileAxis(glb, { ...opts, axis: "x", fixed: opts.y, from: opts.x0, to: opts.x1 });
}

/** 纵向剖面：固定 x，y 从 from 到 to。用来自动找鼻尖高度。 */
export function profileAlongY(glb, opts = {}) {
  return profileAxis(glb, { ...opts, axis: "y", fixed: opts.x ?? 0 });
}

/**
 * 从一条深度曲线里提签名。
 * 用「相对基线的超出量」而不是绝对 z，这样尺度无关。
 */
export function analyzeProfile(prof) {
  const { zs, xs } = prof;
  const valid = [];
  for (let i = 0; i < zs.length; i++) if (Number.isFinite(zs[i])) valid.push(i);
  if (valid.length < 8) return { ok: false, reason: "命中点不足", valid: valid.length };

  // 基线：两端 10% 的中位数（脸的轮廓外侧）
  const edgeIdx = [...valid.slice(0, Math.max(3, Math.floor(valid.length * 0.1))), ...valid.slice(-Math.max(3, Math.floor(valid.length * 0.1)))];
  const edgeVals = edgeIdx.map((i) => zs[i]).sort((a, b) => a - b);
  const baseline = edgeVals[Math.floor(edgeVals.length / 2)];

  const h = valid.map((i) => zs[i] - baseline); // 超出基线的隆起
  const peak = Math.max(...h);
  if (!(peak > 1e-5)) return { ok: false, reason: "无隆起", peak };

  const peakIdx = h.indexOf(peak);
  const half = peak / 2;
  // 采样间距：整条测线长度 ÷ 采样数（以实际命中区间为准）
  const spanLen = Math.abs(xs[valid[valid.length - 1]] - xs[valid[0]]);
  const dx = spanLen / Math.max(1, valid.length - 1);

  // 半高宽：从峰向两侧找第一次跌破半高（索引差 × 采样间距）
  let left = peakIdx, right = peakIdx;
  while (left > 0 && h[left] > half) left--;
  while (right < h.length - 1 && h[right] > half) right++;
  const fwhm = (right - left) * dx;

  // 平台度：峰附近 |h - peak| < 5% 峰高的连续段长度 ÷ 半高宽
  const platBand = peak * 0.05;
  let platL = peakIdx, platR = peakIdx;
  while (platL > 0 && h[platL - 1] >= peak - platBand) platL--;
  while (platR < h.length - 1 && h[platR + 1] >= peak - platBand) platR++;
  const plateau = (platR - platL) * dx;

  // 峰顶曲率：取峰 ±3 点做二阶差分，除以采样间距的平方
  const k = 3;
  let curv = 0;
  if (peakIdx - k >= 0 && peakIdx + k < h.length) {
    curv = Math.abs(h[peakIdx - k] - 2 * h[peakIdx] + h[peakIdx + k]) / (k * dx) ** 2;
  }

  // 局部突出度：峰 − 两侧**最近局部极小**连成的弦。
  //
  // 为什么需要它：peakHeight 的基线是「窗口两端的中位数」，窗口一旦比特征宽，
  // 基线就被更外围的地形拖走。s73 脸型由平板改成椭球之后，鼻子本身的几何没变，
  // peakHeight 却从 8.5 涨到 11、aspectRatio 从 0.49 涨到 0.97 —— 涨的那部分是
  // **脸颊在 ±45 mm 处下落了 20 mm**，不是鼻子变高。判据因此失去可比性。
  //
  // 局部突出度只认峰两侧最近的那对谷（鼻子的鼻唇沟），与窗口两端长什么样无关，
  // 所以同一个鼻子在平板脸和圆脸上读数一致。找不到两侧谷时退回窗口两端，
  // 并在 prominenceBasis 里标明用的是哪一种，避免无声降级。
  // 必须在**平滑后**的曲线上找谷：原始曲线带 0.01 mm 级的面片抖动，最近的「谷」
  // 常常就是隔一个采样点的抖动，弦几乎贴着峰顶 —— 首测本地就因此读成 0.010 mm。
  // 平滑窗 5 点（约 1 mm），远小于鼻唇沟 5–10 mm 的尺度，不会抹掉真正的谷。
  const smooth = h.slice();
  for (let pass = 0; pass < 2; pass++) {
    const src = smooth.slice();
    for (let i = 1; i < h.length - 1; i++) smooth[i] = (src[i - 1] + src[i] + src[i + 1]) / 3;
  }
  let lo = peakIdx, hi = peakIdx;
  while (lo > 0 && smooth[lo - 1] < smooth[lo]) lo--;          // 向左走到第一个谷
  while (hi < h.length - 1 && smooth[hi + 1] < smooth[hi]) hi++; // 向右走到第一个谷
  const bothValleys = lo > 0 && hi < h.length - 1 && lo < peakIdx && hi > peakIdx;
  const aIdx = bothValleys ? lo : valid[0];
  const bIdx = bothValleys ? hi : valid[valid.length - 1];
  const chord = smooth[aIdx] + (smooth[bIdx] - smooth[aIdx]) * ((peakIdx - aIdx) / Math.max(1, bIdx - aIdx));
  const localProminence = peak - chord;
  const prominenceAspect = fwhm > 0 ? localProminence / fwhm : 0;

  // 回退量（reversal）：沿整体趋势反着走的**最大幅度**。
  //
  // 这是「凹了一块 / 鼓了一块」的直接度量，而且与窗口宽度、绝对尺度都无关：
  // 只问「曲线在往上走的过程中，最深往回退了多少」。等价于金融里的最大回撤。
  //
  // 为什么必须要它：正中矢状面（x=0）看不到横向的地形。s72「鼻子下面全部凹陷」在
  // x=0 的读数上完全正常（三段 d2 只是 ±0.5 mm 级的抖动），真正的问题在 x=+25 mm：
  // 该处 z(y) 先升到 81.85、再退到 79.07、又升回去 —— 一条 2.78 mm 的横沟，
  // 量在眼窝特征带的下边缘。用回退量一测就现形，且改完能复查（s74 = 0.46 mm）。
  const trendUp = h[valid[valid.length - 1] - valid[0]] >= h[0];
  const trend = trendUp ? "up" : "down";
  let reversal = 0;
  let ext = h[0];
  let extIdx = 0;
  for (let i = 1; i < h.length; i++) {
    if (!Number.isFinite(h[i])) continue;
    if (trendUp ? h[i] > ext : h[i] < ext) { ext = h[i]; extIdx = i; }
    const back = trendUp ? ext - h[i] : h[i] - ext;
    if (back > reversal) reversal = back;
  }

  // 局部极大数（含平台整体算 1 个）
  let peaks = 0;
  let inPlateau = false;
  for (let i = 1; i < h.length - 1; i++) {
    const rising = h[i] > h[i - 1];
    const falling = h[i] > h[i + 1];
    const flatTop = Math.abs(h[i] - h[i + 1]) < peak * 0.02;
    if (rising && falling) { peaks++; inPlateau = false; }
    else if (flatTop && h[i] > peak * 0.5) { if (!inPlateau) { peaks++; inPlateau = true; } }
    else inPlateau = false;
  }

  // 形状判定
  const plateauRatio = fwhm > 0 ? plateau / fwhm : 0;
  const shape =
    plateauRatio > 0.45 ? "台面" :
    fwhm > 0 && curv < peak / (fwhm * fwhm) * 0.8 && plateauRatio < 0.2 ? "包" :
    plateauRatio < 0.2 && curv > peak / (fwhm * fwhm) * 0.8 ? "脊" : "中间态";

  return {
    ok: true,
    baseline,
    peakHeight: peak,
    peakX: xs[valid[peakIdx]],
    fwhm,
    // 高宽比：最直接的「尖不尖」度量。脊 ≈0.6–0.7，包 ≈0.2–0.3
    aspectRatio: fwhm > 0 ? peak / fwhm : 0,
    // 与窗口宽度无关的「尖不尖」度量，判据应优先用它
    localProminence,
    prominenceAspect,
    prominenceBasis: bothValleys ? "valley-chord" : "window-ends",
    // 沿整体趋势的最大回退（米）：反向地形（凹/鼓）的幅度，与窗口宽度无关
    trend,
    reversal,
    plateauWidth: plateau,
    plateauRatio,
    peakCurvature: curv,
    localMaxima: peaks,
    shape,
    dx,
    valid: valid.length,
  };
}
