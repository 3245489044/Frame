/**
 * 剪影的函数模型：不做「数格子」，把轮廓写成关于归一化高度的连续函数，再用积分与级数算指标。
 *
 * 记号（都与像素无关）：
 *   t ∈ [0,1]      归一化高度（头顶 0，脚底 1）
 *   w(t)           行跨度，单位取「身高」—— 即 w = (该行左右边界跨度) / H
 *   c(t)           行中心，同一单位
 *   L(t)=c-w/2     R(t)=c+w/2      单区间模型下的左右边
 *
 * 左右边界不是「第一个非零像素」，而是覆盖量的分位点：
 *   L(q) = inf{ x : ∫_0^x ρ dx' ≥ q·A }，R(q) 对称，q 固定为 2%
 * 这样对实心渲染几乎就是几何边界（2% 面积只在边缘两三个像素内），
 * 对线框参考图也稳定：2% 亮度一定还落在最外那条轮廓线上，内部的密集线条不会影响包络。
 * 这也让「线框的填充率」成为一个可报告的诊断量：fill = A / span，实心≈1，线框≈0.2–0.4。
 *
 * 由此得到的都是闭式量：
 *   面积      A = ∫ w dt
 *   对称差    DS = ∫ (max(R1,R2) - min(L1,L2)) dt
 *   交并比    IoU = ∫[L,R]∩[L',R'] / ∫[L,R]∪[L',R']
 *   宽度差    ‖w1-w2‖²₂ = (Δâ0)² + ½Σ(Δâk²+Δb̂k²)   （Parseval，级数截断后严格成立）
 *   周长      P = ∫ (√(1+L'²) + √(1+R'²)) dt
 */

/** 覆盖率图：每像素 0..1 的覆盖权重（由亮度与二次曲面背景模型得到，不是布尔掩码）。 */
export interface Coverage {
  readonly width: number;
  readonly height: number;
  readonly data: Float64Array;
}

/** 逐行的包络与质量：分位边界、跨度、中心、填充率。 */
export interface SilhouetteModel {
  /** 采样行数（图的像素行数）。 */
  readonly rows: number;
  /** sum[i] = 第 i 行的覆盖率积分（像素），不是宽度，是「这一行有多少墨」。 */
  readonly sum: Float64Array;
  /** lo/hi = 覆盖率 q 分位处的左右边界（像素，相对裁剪区左缘）。 */
  readonly lo: Float64Array;
  readonly hi: Float64Array;
  /** span = hi - lo：该行的横向跨度（像素）。 */
  readonly span: Float64Array;
  /** center = (lo + hi) / 2。 */
  readonly center: Float64Array;
  /** fill = sum / span：实心渲染≈1，线框≈0.2–0.4。 */
  readonly fill: Float64Array;
  /** 有效行范围（覆盖量超过整幅最大行 1% 的首末行）。 */
  readonly top: number;
  readonly bottom: number;
}

/** 归一化之后的连续轮廓：t 均匀网格 + w、c 两条曲线（单位都是身高）。 */
export interface Profile {
  readonly n: number;
  readonly w: Float64Array;
  readonly c: Float64Array;
  /** 抬到「身高」的像素尺度，仅用于把像素量还原成物理量。 */
  readonly pxPerUnit: number;
}

/** 宽度曲线的傅里叶系数（t 周期 1）。 */
export interface Spectrum {
  readonly kMax: number;
  /** 直流项 = 平均宽度 = 面积。 */
  readonly mean: number;
  readonly cos: Float64Array;
  readonly sin: Float64Array;
}

const EPS = 1e-12;
/** 一行算「实心」的最低填充率：参考图实心行≥0.4，边缘光带<0.1，几何投影恒为 1。 */
const SOLID_MIN = 0.2;

/** 覆盖率 → 逐行模型。q 是覆盖量分位（默认 2%），不是像素阈值。 */
export function buildModel(cov: Coverage, q = 0.02): SilhouetteModel {
  const { width, height, data } = cov;
  const sum = new Float64Array(height);
  const lo = new Float64Array(height);
  const hi = new Float64Array(height);
  const span = new Float64Array(height);
  const center = new Float64Array(height);
  const fill = new Float64Array(height);
  let maxSum = 0;

  for (let y = 0; y < height; y++) {
    const base = y * width;
    let total = 0;
    for (let x = 0; x < width; x++) total += data[base + x];
    sum[y] = total;
    if (total > maxSum) maxSum = total;

    if (total <= EPS) {
      lo[y] = 0;
      hi[y] = 0;
    } else {
      const target = q * total;
      let cum = 0;
      let l = 0;
      for (let x = 0; x < width; x++) {
        const v = data[base + x];
        if (cum + v >= target && v > EPS) {
          l = x + (target - cum) / v;
          break;
        }
        cum += v;
        l = x + 1;
      }
      cum = 0;
      let r = width;
      for (let x = width - 1; x >= 0; x--) {
        const v = data[base + x];
        if (cum + v >= target && v > EPS) {
          r = x + 1 - (target - cum) / v;
          break;
        }
        cum += v;
        r = x;
      }
      lo[y] = l;
      hi[y] = r;
    }
    span[y] = Math.max(0, hi[y] - lo[y]);
    center[y] = (lo[y] + hi[y]) / 2;
    fill[y] = span[y] > EPS ? Math.min(1, sum[y] / span[y]) : 0;
  }

  const thr = 0.01 * maxSum;
  let top = -1;
  let bottom = -1;
  for (let y = 0; y < height; y++) {
    // 实心行判定：既要有量，也要够「实」。参考图顶部的边缘光带 sum 很小、fill<0.1，会被排除。
    if (sum[y] >= thr && fill[y] >= SOLID_MIN) {
      if (top < 0) top = y;
      bottom = y;
    }
  }
  return { rows: height, sum, lo, hi, span, center, fill, top, bottom };
}

/**
 * 底座切除：从下往上找「跨度突然外扩」的那一行。
 * 判据是跨度的导数与其稳健尺度之比（MAD 估 σ），不写死像素数。
 */
export function groundCut(model: SilhouetteModel, windowRatio = 0.25): number {
  const { span, top, bottom } = model;
  const rows = bottom - top + 1;
  if (rows < 8) return bottom;

  const diffs: number[] = [];
  for (let y = top + 1; y <= bottom; y++) diffs.push(Math.abs(span[y] - span[y - 1]));
  diffs.sort((a, b) => a - b);
  const median = diffs[Math.floor(diffs.length / 2)];
  const sigma = 1.4826 * (median === 0 ? 1 : median);
  const jump = Math.max(4 * sigma, 0.02 * rows);

  const from = Math.max(top + 4, bottom - Math.floor(rows * windowRatio));
  for (let y = bottom - 1; y >= from; y--) {
    // 往下走跨度变大 → 这是底盘的上沿
    if (span[y + 1] - span[y] > jump) return y + 1;
  }
  return bottom;
}

/**
 * 归一化成连续轮廓：纵向按「头顶→底座上沿」线性缩放，横向按同一尺度换成身高单位。
 * 返回的 Profile 已经是无因次的形状，可直接比较。
 */
export function toProfile(model: SilhouetteModel, cutY: number, n = 2048): Profile {
  const { top, bottom } = model;
  const last = Math.max(top, Math.min(cutY - 1, bottom));
  const H = Math.max(1, last - top + 1);
  const w = new Float64Array(n);
  const c = new Float64Array(n);
  for (let i = 0; i < n; i++) {
    const t = (i + 0.5) / n;
    const yf = top + t * H - 0.5;
    const y0 = Math.max(top, Math.min(last, Math.floor(yf)));
    const y1 = Math.min(last, y0 + 1);
    const f = Math.max(0, Math.min(1, yf - y0));
    w[i] = (model.span[y0] * (1 - f) + model.span[y1] * f) / H;
    c[i] = (model.center[y0] * (1 - f) + model.center[y1] * f) / H;
  }
  return { n, w, c, pxPerUnit: H };
}

/** 平移对齐：用「加权中位数」找躯干中心，对剑、外伸手臂这类单侧质量稳健。 */
export function medianCenter(profile: Profile, t0 = 0.1, t1 = 0.9): number {
  const { n, w, c } = profile;
  const i0 = Math.max(0, Math.floor(t0 * n));
  const i1 = Math.min(n - 1, Math.floor(t1 * n));
  let total = 0;
  for (let i = i0; i <= i1; i++) total += w[i];
  if (total <= EPS) return 0;
  let cum = 0;
  for (let i = i0; i <= i1; i++) {
    cum += w[i];
    if (cum >= total / 2) return c[i];
  }
  return c[i1];
}

/** 把 our 平移到 ref 的中心上（只做平移，不做缩放——缩放已由身高归一化吸收）。 */
export function alignTo(ref: Profile, our: Profile): Profile {
  const shift = medianCenter(ref) - medianCenter(our);
  const c = new Float64Array(our.n);
  for (let i = 0; i < our.n; i++) c[i] = our.c[i] + shift;
  return { n: our.n, w: our.w, c, pxPerUnit: our.pxPerUnit };
}

/** 宽度曲线的傅里叶系数（直接求和，n 固定、kMax 很小，比 FFT 更省事且无长度约束）。 */
export function spectrum(profile: Profile, kMax = 12): Spectrum {
  const { n, w } = profile;
  let mean = 0;
  for (let i = 0; i < n; i++) mean += w[i];
  mean /= n;
  const cos = new Float64Array(kMax);
  const sin = new Float64Array(kMax);
  for (let k = 1; k <= kMax; k++) {
    let ac = 0;
    let bs = 0;
    for (let i = 0; i < n; i++) {
      const phase = (2 * Math.PI * k * (i + 0.5)) / n;
      ac += w[i] * Math.cos(phase);
      bs += w[i] * Math.sin(phase);
    }
    cos[k - 1] = (2 * ac) / n;
    sin[k - 1] = (2 * bs) / n;
  }
  return { kMax, mean, cos, sin };
}

/** Parseval：‖w1-w2‖²₂ 由系数差直接给出，与采样密度无关。 */
export function l2FromSpectra(a: Spectrum, b: Spectrum): number {
  const k = Math.min(a.kMax, b.kMax);
  const d0 = a.mean - b.mean;
  let acc = d0 * d0;
  for (let i = 0; i < k; i++) {
    const dc = a.cos[i] - b.cos[i];
    const ds = a.sin[i] - b.sin[i];
    acc += 0.5 * (dc * dc + ds * ds);
  }
  return Math.sqrt(Math.max(0, acc));
}

/** 直接积分的 L2（用于校核 Parseval，两者差应 < 1e-3）。 */
export function l2Direct(a: Profile, b: Profile): number {
  const n = Math.min(a.n, b.n);
  let acc = 0;
  for (let i = 0; i < n; i++) {
    const d = a.w[i] - b.w[i];
    acc += d * d;
  }
  return Math.sqrt(acc / n);
}

export interface IntervalMetrics {
  /** 单区间模型下的交并比。 */
  readonly iou: number;
  /** 面积误差 |A1-A2| / max(A1,A2)。 */
  readonly areaErr: number;
  /** 对称差面积（单位：身高的平方）。 */
  readonly symDiff: number;
  /** 中心漂移的 L1（单位：身高）。 */
  readonly centerDrift: number;
  /** 周长相对误差。 */
  readonly perimeterErr: number;
}

/** 把两条轮廓按行区间算面积量：全部是黎曼和，误差 O(1/n²)，n=2048 时可忽略。 */
export function intervalMetrics(ref: Profile, our: Profile): IntervalMetrics {
  const n = Math.min(ref.n, our.n);
  let inter = 0;
  let union = 0;
  let a1 = 0;
  let a2 = 0;
  let drift = 0;
  for (let i = 0; i < n; i++) {
    const l1 = ref.c[i] - ref.w[i] / 2;
    const r1 = ref.c[i] + ref.w[i] / 2;
    const l2 = our.c[i] - our.w[i] / 2;
    const r2 = our.c[i] + our.w[i] / 2;
    const ol = Math.max(l1, l2);
    const or_ = Math.min(r1, r2);
    if (or_ > ol) inter += or_ - ol;
    union += Math.max(r1, r2) - Math.min(l1, l2);
    a1 += ref.w[i];
    a2 += our.w[i];
    drift += Math.abs(ref.c[i] - our.c[i]);
  }
  const area1 = a1 / n;
  const area2 = a2 / n;
  const u = union / n;
  return {
    iou: u > EPS ? inter / union : 1,
    areaErr: Math.max(area1, area2) > EPS ? Math.abs(area1 - area2) / Math.max(area1, area2) : 0,
    symDiff: u - inter / n,
    centerDrift: drift / n,
    perimeterErr: perimeter(ref) > EPS ? Math.abs(perimeter(ref) - perimeter(our)) / Math.max(perimeter(ref), perimeter(our)) : 0,
  };
}

/** 周长：两条边界各自的弧长积分（t 网格等距，梯度和弦长即可）。 */
export function perimeter(profile: Profile): number {
  const { n, w, c } = profile;
  const dt = 1 / n;
  let p = 0;
  for (let i = 1; i < n; i++) {
    const lt0 = c[i - 1] - w[i - 1] / 2;
    const lt1 = c[i] - w[i] / 2;
    const rt0 = c[i - 1] + w[i - 1] / 2;
    const rt1 = c[i] + w[i] / 2;
    p += Math.hypot(dt, lt1 - lt0) + Math.hypot(dt, rt1 - rt0);
  }
  return p;
}

export interface BandDelta {
  /** 该段中点（归一化高度）。 */
  readonly t: number;
  /** 参考宽度（身高单位）。 */
  readonly ref: number;
  /** 我们的宽度。 */
  readonly our: number;
  readonly delta: number;
  /** 该段需要的「每侧位移」：把我们的轮廓推到参考上要动的距离。 */
  readonly shiftPerSide: number;
}

/** 逐段差值：不是给人读的数字表，而是生成器要吃的目标曲线采样。 */
export function bandDeltas(ref: Profile, our: Profile, bins = 20): readonly BandDelta[] {
  const out: BandDelta[] = [];
  const n = Math.min(ref.n, our.n);
  const per = Math.floor(n / bins);
  for (const b of Array.from({ length: bins }, (_, i) => i)) {
    let wr = 0;
    let wo = 0;
    let count = 0;
    for (let i = b * per; i < (b + 1) * per && i < n; i++) {
      wr += ref.w[i];
      wo += our.w[i];
      count++;
    }
    if (count === 0) continue;
    const r = wr / count;
    const o = wo / count;
    out.push({ t: (b + 0.5) / bins, ref: r, our: o, delta: o - r, shiftPerSide: (r - o) / 2 });
  }
  return out;
}

/** 有效高度内的平均填充率（实心≈1，线框明显小于 1）。 */
function meanFill(model: SilhouetteModel, cutY: number): number {
  const last = Math.max(model.top, Math.min(cutY - 1, model.bottom));
  const { top } = model;
  let acc = 0;
  let cnt = 0;
  for (let y = top; y <= last; y++) {
    acc += model.fill[y];
    cnt++;
  }
  return cnt > 0 ? acc / cnt : 0;
}

export interface SilhouetteReport extends IntervalMetrics {
  readonly l2: number;
  readonly l2Check: number;
  readonly spectrum: { readonly ref: Spectrum; readonly our: Spectrum };
  /** Δw 的各谐波幅值，用来定位「差在哪个频率」：k=1 上宽下窄、k=2 腰胯、k≥5 褶皱。 */
  readonly harmonics: readonly number[];
  readonly bands: readonly BandDelta[];
  /** 切除后的有效高度比例（底座被剔掉多少）。 */
  readonly bodyFraction: number;
  /** 两个来源的平均填充率：用来确认「宽度的口径是否可比」。 */
  readonly fillRef: number;
  readonly fillOur: number;
}

/** 一次算齐所有指标。入参是两张覆盖率图，出参全是函数量。 */
export function silhouetteReport(
  refCov: Coverage,
  ourCov: Coverage,
  options: {
    readonly bands?: number;
    readonly kMax?: number;
    readonly samples?: number;
    /** 覆盖底座切除的显式行号（参考图是线框，自动判定可能落在底座内部）。 */
    readonly refCut?: number;
    readonly ourCut?: number;
  } = {},
): SilhouetteReport {
  const bands = options.bands ?? 20;
  const kMax = options.kMax ?? 12;
  const samples = options.samples ?? 2048;

  const refModel = buildModel(refCov);
  const ourModel = buildModel(ourCov);
  const refCut = options.refCut ?? groundCut(refModel);
  const ourCut = options.ourCut ?? groundCut(ourModel);

  const refProfile = toProfile(refModel, refCut, samples);
  const ourProfileRaw = toProfile(ourModel, ourCut, samples);
  const ourProfile = alignTo(refProfile, ourProfileRaw);

  const m = intervalMetrics(refProfile, ourProfile);
  // L2 用近全带（到 Nyquist 的 1/4）算，否则截断误差会冒充「形状差」；
  // 谐波幅值只用前 kMax 个，供人解读。
  const fullK = Math.min(Math.floor(samples / 4), 512);
  const srFull = spectrum(refProfile, fullK);
  const soFull = spectrum(ourProfile, fullK);
  const sr = spectrum(refProfile, kMax);
  const so = spectrum(ourProfile, kMax);

  const harmonics: number[] = [];
  for (let i = 0; i < kMax; i++) {
    harmonics.push(Math.hypot(sr.cos[i] - so.cos[i], sr.sin[i] - so.sin[i]));
  }

  return {
    ...m,
    l2: l2FromSpectra(srFull, soFull),
    l2Check: l2Direct(refProfile, ourProfile),
    spectrum: { ref: sr, our: so },
    harmonics,
    bands: bandDeltas(refProfile, ourProfile, bands),
    bodyFraction: (refModel.bottom - refModel.top + 1) > 0
      ? (refCut - refModel.top) / (refModel.bottom - refModel.top + 1)
      : 1,
    fillRef: meanFill(refModel, refCut),
    fillOur: meanFill(ourModel, ourCut),
  };
}
