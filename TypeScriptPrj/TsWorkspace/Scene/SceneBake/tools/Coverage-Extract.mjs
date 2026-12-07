/**
 * 覆盖率提取（纯 Node，无 PS 逐像素循环）：把一张渲染图变成 0..1 的覆盖权重场。
 *
 * 三步，全部是模型而不是阈值：
 *   1) 背景场  B(u,v) = Σ_{i+j≤4} c_ij u^i v^j
 *      系数由「块中值」拟合：按短边 1/48 切成块，每块取亮度中值（中值对块内偶然入镜的
 *      人物像素不敏感），再用 IRLS（Tukey 权）剔除被人物污染的块。块中值同时把
 *      参考图那种「边缘暗角 + 柔和光晕」吸收进背景，不再被误判成前景。
 *   2) 噪声尺度 σ = MAD(逐像素残差)，因为人物只占画面少数像素，中位数天然是背景侧的量。
 *   3) 覆盖率 ρ = clamp(±(L − B − med) / (Gain·σ))，符号由残差两端尾部自动判定。
 *
 * 另外剔除「整列/整行几乎全亮」的画框线（覆盖率超过 90% 行数），它们不是人形的一部分。
 */

import { readFileSync } from "node:fs";
import { inflateSync } from "node:zlib";

/** 极简 PNG 解码：8/16 位、非隔行、灰度/RGB/灰度+α/RGBA/调色板。返回 {width,height,lum,alpha}。 */
export function decodePng(path) {
  const buf = readFileSync(path);
  if (buf.readUInt32BE(0) !== 0x89504e47) throw new Error("不是 PNG：" + path);
  let off = 8;
  let ihdr = null;
  let plte = null;
  const idat = [];
  while (off + 8 <= buf.length) {
    const len = buf.readUInt32BE(off);
    const type = buf.toString("ascii", off + 4, off + 8);
    const data = buf.subarray(off + 8, off + 8 + len);
    if (type === "IHDR") {
      ihdr = {
        width: data.readUInt32BE(0),
        height: data.readUInt32BE(4),
        bitDepth: data[8],
        colorType: data[9],
        interlace: data[12],
      };
    } else if (type === "IDAT") idat.push(data);
    else if (type === "PLTE") plte = data;
    else if (type === "IEND") break;
    off += 12 + len;
  }
  if (!ihdr) throw new Error("缺少 IHDR");
  if (ihdr.interlace !== 0) throw new Error("不支持隔行 PNG");
  const { width, height, bitDepth, colorType } = ihdr;
  const channels = colorType === 0 ? 1 : colorType === 2 ? 3 : colorType === 3 ? 1 : colorType === 4 ? 2 : 4;
  const bpc = bitDepth === 16 ? 2 : 1;
  const bpp = channels * bpc;
  const stride = width * bpp;
  const raw = inflateSync(Buffer.concat(idat));
  const out = Buffer.alloc(height * stride);
  let p = 0;
  for (let y = 0; y < height; y++) {
    const filter = raw[p++];
    const line = raw.subarray(p, p + stride);
    p += stride;
    const cur = out.subarray(y * stride, (y + 1) * stride);
    const prev = y > 0 ? out.subarray((y - 1) * stride, y * stride) : null;
    for (let i = 0; i < stride; i++) {
      const a = i >= bpp ? cur[i - bpp] : 0;
      const b = prev ? prev[i] : 0;
      const c = prev && i >= bpp ? prev[i - bpp] : 0;
      let v = line[i];
      if (filter === 1) v += a;
      else if (filter === 2) v += b;
      else if (filter === 3) v += (a + b) >> 1;
      else if (filter === 4) {
        const q = a + b - c;
        const pa = Math.abs(q - a);
        const pb = Math.abs(q - b);
        const pc = Math.abs(q - c);
        v += pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
      } else if (filter !== 0) throw new Error("未知滤波 " + filter);
      cur[i] = v & 0xff;
    }
  }

  const lum = new Float64Array(width * height);
  const alpha = new Uint8Array(width * height);
  const read = (i, ch) => (bpc === 2 ? out[i + ch * 2] : out[i + ch]);
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const i = y * stride + x * bpp;
      const o = y * width + x;
      let r = 0;
      let g = 0;
      let b = 0;
      let al = 255;
      if (colorType === 0 || colorType === 4) {
        r = g = b = read(i, 0);
        if (colorType === 4) al = read(i, 1);
      } else if (colorType === 2 || colorType === 6) {
        r = read(i, 0);
        g = read(i, 1);
        b = read(i, 2);
        if (colorType === 6) al = read(i, 3);
      } else if (colorType === 3) {
        if (!plte) throw new Error("调色板 PNG 缺少 PLTE");
        const k = read(i, 0);
        r = plte[k * 3];
        g = plte[k * 3 + 1];
        b = plte[k * 3 + 2];
      }
      lum[o] = 0.299 * r + 0.587 * g + 0.114 * b;
      alpha[o] = al;
    }
  }
  return { width, height, lum, alpha };
}

/** 解小规模线性方程组（Gauss-Jordan + 部分主元）。 */
function solve(a, b) {
  const n = b.length;
  for (let c = 0; c < n; c++) {
    let piv = c;
    for (let r = c + 1; r < n; r++) if (Math.abs(a[r][c]) > Math.abs(a[piv][c])) piv = r;
    if (Math.abs(a[piv][c]) < 1e-12) throw new Error("背景拟合退化");
    [a[c], a[piv]] = [a[piv], a[c]];
    [b[c], b[piv]] = [b[piv], b[c]];
    const d = a[c][c];
    for (let j = c; j < n; j++) a[c][j] /= d;
    b[c] /= d;
    for (let r = 0; r < n; r++) {
      if (r === c) continue;
      const f = a[r][c];
      if (f === 0) continue;
      for (let j = c; j < n; j++) a[r][j] -= f * a[c][j];
      b[r] -= f * b[c];
    }
  }
  return b;
}

/** 四次二维多项式基（i+j≤4，共 15 项）。 */
const DEG = 8;
const TERMS = [];
for (let i = 0; i <= DEG; i++) for (let j = 0; i + j <= DEG; j++) TERMS.push([i, j]);

function basis(u, v) {
  const out = new Array(TERMS.length);
  for (let k = 0; k < TERMS.length; k++) out[k] = Math.pow(u, TERMS[k][0]) * Math.pow(v, TERMS[k][1]);
  return out;
}

/** 修剪尺度：人物块占比可到 25%，所以用 20% 分位当尺度的锚，比 MAD 更抗污染。 */
function robustSigma(devs) {
  const s = devs.slice().sort((a, b) => a - b);
  const q = s[Math.max(0, Math.floor(s.length * 0.2))];
  return Math.max(q / 0.2533, 0.5);
}

function medianOf(arr) {
  arr.sort((a, b) => a - b);
  const n = arr.length;
  return n % 2 ? arr[(n - 1) / 2] : 0.5 * (arr[n / 2 - 1] + arr[n / 2]);
}

/**
 * 提取覆盖率。x0/x1 用于只取画布的一半（双视图预览）。
 * 返回 {width,height,data,cov(bytes),model}。
 */
export function extractCoverage(path, opts = {}) {
  const gain = opts.gain ?? 3;
  const img = decodePng(path);
  const x0 = Math.max(0, opts.x0 ?? 0);
  const x1 = Math.min(img.width, opts.x1 ?? img.width);
  const w = x1 - x0;
  const h = img.height;
  const lum = new Float64Array(w * h);
  const alpha = new Uint8Array(w * h);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const s = y * img.width + x + x0;
      const d = y * w + x;
      lum[d] = img.lum[s];
      alpha[d] = img.alpha[s];
    }
  }

  // ---- 1) 块中值 + IRLS 拟合背景面
  const bs = Math.max(4, Math.round(Math.min(w, h) / 48));
  const blocks = [];
  for (let by = 0; by + bs <= h; by += bs) {
    for (let bx = 0; bx + bs <= w; bx += bs) {
      const vals = [];
      for (let y = by; y < by + bs; y++) {
        for (let x = bx; x < bx + bs; x++) {
          const d = y * w + x;
          if (alpha[d] >= 16) vals.push(lum[d]);
        }
      }
      if (vals.length < 0.4 * bs * bs) continue;
      const u = 2 * (bx + bs / 2) / w - 1;
      const v = 2 * (by + bs / 2) / h - 1;
      blocks.push({ u, v, m: medianOf(vals), on: true });
    }
  }
  if (blocks.length < TERMS.length * 2) throw new Error("块数太少，无法拟合背景");

  let coef = new Array(TERMS.length).fill(0);
  let sigmaBlock = 8;
  for (let it = 0; it < 5; it++) {
    const nt = TERMS.length;
    const A = Array.from({ length: nt }, () => new Array(nt).fill(0));
    const b = new Array(nt).fill(0);
    for (const blk of blocks) {
      if (!blk.on) continue;
      const phi = basis(blk.u, blk.v);
      for (let i = 0; i < nt; i++) {
        b[i] += phi[i] * blk.m;
        for (let j = 0; j < nt; j++) A[i][j] += phi[i] * phi[j];
      }
    }
    coef = solve(A, b);
    const res = blocks.map((blk) => {
      const phi = basis(blk.u, blk.v);
      let f = 0;
      for (let i = 0; i < TERMS.length; i++) f += coef[i] * phi[i];
      return blk.m - f;
    });
    const med = medianOf(res.slice());
    const dev = res.map((r) => Math.abs(r - med));
    sigmaBlock = robustSigma(dev);
    const cut = 4.685 * sigmaBlock;
    for (let i = 0; i < blocks.length; i++) blocks[i].on = Math.abs(res[i] - med) <= cut;
    if (blocks.filter((x) => x.on).length < TERMS.length * 2) {
      for (const blk of blocks) blk.on = true;
    }
  }

  const bgAt = (x, y) => {
    const u = 2 * (x + 0.5) / w - 1;
    const v = 2 * (y + 0.5) / h - 1;
    const phi = basis(u, v);
    let f = 0;
    for (let i = 0; i < TERMS.length; i++) f += coef[i] * phi[i];
    return f;
  };

  // ---- 2) 残差统计：中位、极性、尾部、以及 Otsu 切点
  const res = [];
  for (let y = 0; y < h; y += 2) {
    for (let x = 0; x < w; x += 2) {
      const d = y * w + x;
      if (alpha[d] < 16) continue;
      res.push(lum[d] - bgAt(x, y));
    }
  }
  const medR = medianOf(res.slice());
  const sigma = Math.max(robustSigma(res.map((r) => Math.abs(r - medR))), 1.0);
  res.sort((a, b) => a - b);
  const p05 = res[Math.floor(res.length * 0.05)] - medR;
  const p95 = res[Math.floor(res.length * 0.95)] - medR;
  const bright = Math.abs(p95) >= Math.abs(p05);

  // Otsu：在残差直方图上求使类间方差最大的切点。前景/背景的分界由数据本身决定，
  // 不再依赖 σ 的倍数（σ 只作为诊断量保留）。
  const lo = res[0] - medR;
  const hi = res[res.length - 1] - medR;
  const bins = 256;
  const hist = new Float64Array(bins);
  for (let i = 0; i < res.length; i++) {
    const b = Math.min(bins - 1, Math.max(0, Math.floor(((res[i] - medR - lo) / (hi - lo || 1)) * bins)));
    hist[b] += 1;
  }
  let total = 0;
  let sumAll = 0;
  for (let b = 0; b < bins; b++) {
    total += hist[b];
    sumAll += hist[b] * b;
  }
  let wB = 0;
  let sumB = 0;
  let best = 0;
  let tBin = Math.floor(bins * 0.5);
  for (let b = 0; b < bins; b++) {
    wB += hist[b];
    sumB += hist[b] * b;
    const wF = total - wB;
    if (wB === 0 || wF === 0) continue;
    const mB = sumB / wB;
    const mF = (sumAll - sumB) / wF;
    const between = wB * wF * (mB - mF) * (mB - mF);
    if (between > best) {
      best = between;
      tBin = b;
    }
  }
  const tRes = lo + ((tBin + 0.5) / bins) * (hi - lo);

  // ---- 3) 覆盖率：切点是 Otsu，饱和点是余下那段分布的 95% 分位
  const data = new Float64Array(w * h);
  const saturate = bright ? p95 : -p05;
  const denom = Math.max(saturate - (bright ? tRes : -tRes), 1e-6);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const d = y * w + x;
      if (alpha[d] < 16) continue;
      const r = lum[d] - bgAt(x, y) - medR;
      const s = bright ? r : -r;
      const c = (s - (bright ? tRes : -tRes)) / denom;
      data[d] = Math.min(1, Math.max(0, c)) * (alpha[d] / 255);
    }
  }

  // ---- 4) 画框线剔除：整列/整行几乎全亮
  const cols = new Float64Array(w);
  const rows = new Float64Array(h);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const v = data[y * w + x] > 0.5 ? 1 : 0;
      cols[x] += v;
      rows[y] += v;
    }
  }
  let dropped = 0;
  for (let x = 0; x < w; x++) {
    if (cols[x] / h >= 0.6) {
      for (let y = 0; y < h; y++) data[y * w + x] = 0;
      dropped++;
    }
  }
  for (let y = 0; y < h; y++) {
    if (rows[y] / w >= 0.6) {
      for (let x = 0; x < w; x++) data[y * w + x] = 0;
      dropped++;
    }
  }

  const cov = Buffer.alloc(w * h);
  for (let i = 0; i < data.length; i++) cov[i] = Math.round(data[i] * 255);

  return {
    width: w,
    height: h,
    data,
    cov,
    model: {
      background: "blockMedian-poly4-IRLS",
      blockPx: bs,
      terms: TERMS.length,
      coef: coef.map((c) => Math.round(c * 1000) / 1000),
      sigmaPixel: Math.round(sigma * 100) / 100,
      sigmaBlock: Math.round(sigmaBlock * 100) / 100,
      medianR: Math.round(medR * 100) / 100,
      p05: Math.round(p05 * 100) / 100,
      p95: Math.round(p95 * 100) / 100,
      polarity: bright ? "bright" : "dark",
      gain,
      otsuResidual: Math.round(tRes * 100) / 100,
      saturation: Math.round(saturate * 100) / 100,
      droppedFrameLines: dropped,
    },
  };
}

/** 落盘成与旧版兼容的 JSON（cov 为 base64）。 */
export function coverageJson(cov, source) {
  return JSON.stringify({ width: cov.width, height: cov.height, bits: 8, cov: cov.cov.toString("base64"), model: cov.model, source });
}
