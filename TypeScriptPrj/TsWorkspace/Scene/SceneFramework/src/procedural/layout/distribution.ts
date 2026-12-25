/**
 * 分布族（`DistributionSpec`）：连续 / 离散量的声明式抽样（逆 CDF，单次 `rng.next()` 可回放）。
 *
 * - `uniform / powerLaw / lognormal`：有限支撑 `[min, max]`（强制截断，禁止无界幂律）；
 * - `mixture`：先按权重选分量（消耗一次随机数），再在分量内抽样；
 * - `discrete`：按权重轮盘抽字符串值。
 *
 * `validateDistribution` 在编译期 fail-closed 报告非法声明。
 */

import type { Rng } from "../rng.js";
import type { DistributionSample, DistributionSpec } from "./types.js";

function finite(v: number): boolean {
  return typeof v === "number" && Number.isFinite(v);
}

/** 声明校验：返回问题列表（空数组 = 合法）。 */
export function validateDistribution(spec: DistributionSpec): string[] {
  const issues: string[] = [];
  const name = spec.kind;
  switch (spec.kind) {
    case "uniform":
      if (!finite(spec.min) || !finite(spec.max) || spec.max < spec.min) issues.push(`${name}: 区间非法`);
      break;
    case "powerLaw":
      if (!finite(spec.min) || !finite(spec.max) || spec.min <= 0 || spec.max < spec.min) issues.push(`${name}: 支撑非法`);
      if (!finite(spec.alpha) || spec.alpha <= 0) issues.push(`${name}: alpha 必须为正`);
      break;
    case "lognormal":
      if (!finite(spec.mu) || !finite(spec.sigma) || spec.sigma < 0) issues.push(`${name}: mu/sigma 非法`);
      if (!finite(spec.min) || !finite(spec.max) || spec.max < spec.min) issues.push(`${name}: 截断区间非法`);
      break;
    case "mixture": {
      if (spec.parts.length === 0) issues.push(`${name}: 分量不能为空`);
      let total = 0;
      for (const part of spec.parts) {
        if (!finite(part.weight) || part.weight < 0) issues.push(`${name}: 分量权重非法`);
        else total += part.weight;
        for (const issue of validateDistribution(part.spec)) issues.push(`${name} → ${issue}`);
      }
      if (spec.parts.length > 0 && !(total > 0)) issues.push(`${name}: 分量权重之和必须为正`);
      break;
    }
    case "discrete": {
      if (spec.values.length === 0) issues.push(`${name}: 取值不能为空`);
      let total = 0;
      for (const entry of spec.values) {
        if (!finite(entry.weight) || entry.weight < 0) issues.push(`${name}: 取值权重非法`);
        else total += entry.weight;
      }
      if (spec.values.length > 0 && !(total > 0)) issues.push(`${name}: 取值权重之和必须为正`);
      break;
    }
    default: {
      const never: never = spec;
      issues.push(`未知分布：${String((never as { kind?: unknown }).kind)}`);
    }
  }
  return issues;
}

function clamp(v: number, lo: number, hi: number): number {
  return v < lo ? lo : v > hi ? hi : v;
}

/** 截断幂律逆 CDF：x = [xmin^(1−α) + u·(xmax^(1−α) − xmin^(1−α))]^(1/(1−α))；α = 1 退化为对数均匀。 */
function samplePowerLaw(min: number, max: number, alpha: number, u: number): number {
  if (max <= min) return min;
  if (Math.abs(alpha - 1) < 1e-9) return min * Math.pow(max / min, u);
  const exp = 1 - alpha;
  const lo = Math.pow(min, exp);
  const hi = Math.pow(max, exp);
  const x = Math.pow(lo + u * (hi - lo), 1 / exp);
  return clamp(x, min, max);
}

function sampleNumber(spec: Exclude<DistributionSpec, { kind: "discrete" }>, rng: Rng): DistributionSample<number> {
  switch (spec.kind) {
    case "uniform": {
      const u = rng.next();
      return { value: spec.min + u * (spec.max - spec.min), u };
    }
    case "powerLaw": {
      const u = rng.next();
      return { value: samplePowerLaw(spec.min, spec.max, spec.alpha, u), u };
    }
    case "lognormal": {
      // Box–Muller：两次随机数。
      const u1 = Math.max(1e-12, rng.next());
      const u2 = rng.next();
      const z = Math.sqrt(-2 * Math.log(u1)) * Math.cos(2 * Math.PI * u2);
      const raw = Math.exp(spec.mu + spec.sigma * z);
      return { value: clamp(raw, spec.min, spec.max), u: u1 };
    }
    case "mixture": {
      const u = rng.next();
      let total = 0;
      for (const part of spec.parts) total += Math.max(0, part.weight);
      let acc = 0;
      let chosen = spec.parts[spec.parts.length - 1]!.spec;
      for (const part of spec.parts) {
        acc += Math.max(0, part.weight);
        if (u * total < acc) {
          chosen = part.spec;
          break;
        }
      }
      if (chosen.kind === "discrete") {
        const inner = sampleDiscrete(chosen.values, rng);
        return { value: 0, u: inner.u };
      }
      const inner = sampleNumber(chosen, rng);
      return { value: inner.value, u };
    }
    default: {
      const never: never = spec;
      throw new Error(`未知数值分布：${String((never as { kind?: unknown }).kind)}`);
    }
  }
}

function sampleDiscrete(
  values: readonly { readonly value: string; readonly weight: number }[],
  rng: Rng,
): DistributionSample<string> {
  let total = 0;
  for (const entry of values) total += Math.max(0, entry.weight);
  const u = rng.next();
  if (!(total > 0)) return { value: values[0]!.value, u };
  let acc = 0;
  for (const entry of values) {
    acc += Math.max(0, entry.weight);
    if (u * total < acc) return { value: entry.value, u };
  }
  return { value: values[values.length - 1]!.value, u };
}

/**
 * 按分布抽样。空 / 非法声明直接抛错（调用方必须先在编译期过 `validateDistribution`）。
 */
export function sampleDistribution(spec: DistributionSpec, rng: Rng): DistributionSample<number | string> {
  const issues = validateDistribution(spec);
  if (issues.length > 0) throw new Error(`分布声明非法：${issues.join('；')}`);
  if (spec.kind === "discrete") return sampleDiscrete(spec.values, rng);
  return sampleNumber(spec, rng);
}

/** 数值分布的解析均值（读数 / 目标用；discrete 抛错）。 */
export function distributionMean(spec: Exclude<DistributionSpec, { kind: "discrete" }>): number {
  switch (spec.kind) {
    case "uniform":
      return (spec.min + spec.max) / 2;
    case "powerLaw": {
      if (Math.abs(spec.alpha - 1) < 1e-9) return (spec.max - spec.min) / Math.log(spec.max / spec.min);
      if (Math.abs(spec.alpha - 2) < 1e-9) return (spec.min * spec.max * Math.log(spec.max / spec.min)) / (spec.max - spec.min);
      const a = 1 - spec.alpha;
      const b = 2 - spec.alpha;
      const num = Math.pow(spec.max, b) - Math.pow(spec.min, b);
      const den = Math.pow(spec.max, a) - Math.pow(spec.min, a);
      return (a / b) * (num / den);
    }
    case "lognormal": {
      const mean = Math.exp(spec.mu + (spec.sigma * spec.sigma) / 2);
      return clamp(mean, spec.min, spec.max);
    }
    case "mixture": {
      let total = 0;
      let sum = 0;
      for (const part of spec.parts) {
        if (part.spec.kind === "discrete") continue;
        total += Math.max(0, part.weight);
        sum += Math.max(0, part.weight) * distributionMean(part.spec);
      }
      return total > 0 ? sum / total : 0;
    }
    default: {
      const never: never = spec;
      throw new Error(`未知数值分布：${String((never as { kind?: unknown }).kind)}`);
    }
  }
}

/** 确定性分位数（u ∈ [0,1) → 值）；用于读数/逆 CDF 测试，不消耗 Rng。 */
export function distributionQuantile(spec: Exclude<DistributionSpec, { kind: "discrete" }>, u: number): number {
  const clamped = clamp(u, 0, 1 - 1e-12);
  switch (spec.kind) {
    case "uniform":
      return spec.min + clamped * (spec.max - spec.min);
    case "powerLaw":
      return samplePowerLaw(spec.min, spec.max, spec.alpha, clamped);
    case "lognormal": {
      // 近似逆 CDF（Acklam 有理逼近），仅用于读数；抽样仍走 Box–Muller。
      const z = inverseNormalCdf(clamped);
      return clamp(Math.exp(spec.mu + spec.sigma * z), spec.min, spec.max);
    }
    case "mixture": {
      let total = 0;
      for (const part of spec.parts) total += Math.max(0, part.weight);
      let acc = 0;
      for (const part of spec.parts) {
        const w = Math.max(0, part.weight);
        if (clamped * total <= acc + w) {
          const inner = w > 0 ? (clamped * total - acc) / w : 0;
          if (part.spec.kind === "discrete") return 0;
          const v = distributionQuantile(part.spec, inner);
          // 混合分位不是分量的简单拼接（权重跨分布）；读数近似取选中分量分位。
          return v;
        }
        acc += w;
      }
      return distributionMean(spec);
    }
    default: {
      const never: never = spec;
      throw new Error(`未知数值分布：${String((never as { kind?: unknown }).kind)}`);
    }
  }
}

/** 标准正态逆 CDF（Acklam 逼近，误差 < 1.2e-9）。 */
function inverseNormalCdf(p: number): number {
  const a = [-3.969683028665376e1, 2.209460984245205e2, -2.759285104469687e2, 1.38357751867269e2, -3.066479806614716e1, 2.506628277459239];
  const b = [-5.447609879822406e1, 1.615858368580409e2, -1.556989798598866e2, 6.680131188771972e1, -1.328068155288572e1];
  const c = [-7.784894002430293e-3, -3.223964580411365e-1, -2.400758277161838, -2.549732539343734, 4.374664141464968, 2.938163982698783];
  const d = [7.784695709041462e-3, 3.224671290700398e-1, 2.445134137142996, 3.754408661907416];
  const plow = 0.02425;
  const phigh = 1 - plow;
  let q: number;
  let r: number;
  if (p < plow) {
    q = Math.sqrt(-2 * Math.log(p));
    return (((((c[0]! * q + c[1]!) * q + c[2]!) * q + c[3]!) * q + c[4]!) * q + c[5]!) / ((((d[0]! * q + d[1]!) * q + d[2]!) * q + d[3]!) * q + 1);
  }
  if (p <= phigh) {
    q = p - 0.5;
    r = q * q;
    return (((((a[0]! * r + a[1]!) * r + a[2]!) * r + a[3]!) * r + a[4]!) * r + a[5]!) * q / (((((b[0]! * r + b[1]!) * r + b[2]!) * r + b[3]!) * r + b[4]!) * r + 1);
  }
  q = Math.sqrt(-2 * Math.log(1 - p));
  return -(((((c[0]! * q + c[1]!) * q + c[2]!) * q + c[3]!) * q + c[4]!) * q + c[5]!) / ((((d[0]! * q + d[1]!) * q + d[2]!) * q + d[3]!) * q + 1);
}