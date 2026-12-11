// 极简折线图 —— 只为一个目的：把剖面曲线画出来看形状。
// 不做刻度文字（自己写字体不划算），只画网格、曲线、以及半高参考线。

export function plotSeries(width, height, series, opts = {}) {
  const data = Buffer.alloc(width * height * 4);
  const pad = { l: 56, r: 20, t: 20, b: 36 };
  const W = width - pad.l - pad.r;
  const H = height - pad.t - pad.b;

  // 背景
  for (let i = 0; i < width * height; i++) {
    data[i * 4] = 250; data[i * 4 + 1] = 250; data[i * 4 + 2] = 252; data[i * 4 + 3] = 255;
  }
  const put = (x, y, r, g, b, a = 255) => {
    if (x < 0 || y < 0 || x >= width || y >= height) return;
    const o = (y * width + x) * 4;
    data[o] = r; data[o + 1] = g; data[o + 2] = b; data[o + 3] = a;
  };
  const fillRect = (x0, y0, x1, y1, r, g, b, a = 255) => {
    for (let y = Math.max(0, y0); y <= Math.min(height - 1, y1); y++)
      for (let x = Math.max(0, x0); x <= Math.min(width - 1, x1); x++) put(x, y, r, g, b, a);
  };
  const line = (x0, y0, x1, y1, r, g, b, w = 1) => {
    const n = Math.max(Math.abs(x1 - x0), Math.abs(y1 - y0), 1);
    for (let i = 0; i <= n; i++) {
      const x = Math.round(x0 + ((x1 - x0) * i) / n);
      const y = Math.round(y0 + ((y1 - y0) * i) / n);
      for (let oy = 0; oy < w; oy++) for (let ox = 0; ox < w; ox++) put(x + ox, y + oy, r, g, b);
    }
  };

  // 所有序列的共同值域
  let xMin = Infinity, xMax = -Infinity, yMin = Infinity, yMax = -Infinity;
  for (const s of series)
    for (let i = 0; i < s.xs.length; i++) {
      if (!Number.isFinite(s.ys[i])) continue;
      if (s.xs[i] < xMin) xMin = s.xs[i];
      if (s.xs[i] > xMax) xMax = s.xs[i];
      if (s.ys[i] < yMin) yMin = s.ys[i];
      if (s.ys[i] > yMax) yMax = s.ys[i];
    }
  if (!Number.isFinite(xMin)) return { width, height, data };
  const padY = (yMax - yMin) * 0.12 || 1;
  yMin -= padY;
  yMax += padY;

  const sx = (x) => pad.l + ((x - xMin) / (xMax - xMin || 1)) * W;
  const sy = (y) => pad.t + H - ((y - yMin) / (yMax - yMin || 1)) * H;

  // 网格
  for (let i = 0; i <= 4; i++) {
    const y = Math.round(pad.t + (H * i) / 4);
    for (let x = pad.l; x < pad.l + W; x++) put(x, y, 226, 228, 234);
  }
  for (let i = 0; i <= 8; i++) {
    const x = Math.round(pad.l + (W * i) / 8);
    for (let y = pad.t; y <= pad.t + H; y++) put(x, y, 226, 228, 234);
  }
  // 坐标轴
  line(pad.l, pad.t + H, pad.l + W, pad.t + H, 90, 96, 110, 1);
  line(pad.l, pad.t, pad.l, pad.t + H, 90, 96, 110, 1);
  // 零线（基线 y=0 若在范围内）
  if (yMin < 0 && yMax > 0) {
    const y0 = Math.round(sy(0));
    for (let x = pad.l; x < pad.l + W; x++) put(x, y0, 200, 205, 215);
  }

  for (const s of series) {
    const c = s.color ?? [40, 70, 140];
    let prev = null;
    for (let i = 0; i < s.xs.length; i++) {
      if (!Number.isFinite(s.ys[i])) { prev = null; continue; }
      const px = sx(s.xs[i]);
      const py = sy(s.ys[i]);
      if (prev) line(prev[0], prev[1], px, py, c[0], c[1], c[2], s.width ?? 1);
      prev = [px, py];
    }
    // 峰值标记
    if (s.markPeak) {
      let bi = -1, bv = -Infinity;
      for (let i = 0; i < s.ys.length; i++) if (Number.isFinite(s.ys[i]) && s.ys[i] > bv) { bv = s.ys[i]; bi = i; }
      if (bi >= 0) fillRect(Math.round(sx(s.xs[bi])) - 3, Math.round(sy(bv)) - 3, Math.round(sx(s.xs[bi])) + 3, Math.round(sy(bv)) + 3, 210, 60, 60);
    }
  }

  return { width, height, data };
}
