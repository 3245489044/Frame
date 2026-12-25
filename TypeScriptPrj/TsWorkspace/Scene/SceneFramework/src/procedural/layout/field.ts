/**
 * 统一空间场（SiteField 协议）· 纯函数组合算子。
 *
 * `composeField(base, ops)` 在不改动基础采样器的前提下派生具名通道（`mul / add / scale / clamp / ramp / product`），
 * 后一个算子可以引用前一个算子的产出通道 —— 对应"场 → λ(p)"的声明式推导链。
 */

import type { FieldChannel, FieldOp, FieldValues, SpatialField, Vec2 } from "./types.js";

function clampFinite(v: number, lo: number, hi: number): number {
  if (!Number.isFinite(v)) return lo;
  return v < lo ? lo : v > hi ? hi : v;
}

function smoothstep(lo: number, hi: number, v: number): number {
  if (hi <= lo) return v >= hi ? 1 : 0;
  const t = clampFinite((v - lo) / (hi - lo), 0, 1);
  return t * t * (3 - 2 * t);
}

function readChannel(values: FieldValues, channel: FieldChannel | undefined, fallback: number): number {
  if (channel === undefined) return fallback;
  const v = values[channel];
  return typeof v === "number" && Number.isFinite(v) ? v : fallback;
}

/** 应用单个算子：输入取自当前已求值通道，产出 `op.name`。 */
export function applyFieldOp(op: FieldOp, values: FieldValues): number {
  const first = readChannel(values, op.input ?? op.inputs?.[0], 1);
  switch (op.op) {
    case "scale":
      return first * (op.w ?? 1);
    case "add": {
      const second = op.inputs && op.inputs.length > 1 ? readChannel(values, op.inputs[1], 0) : (op.w ?? 0);
      return first + second;
    }
    case "mul": {
      const second = op.inputs && op.inputs.length > 1 ? readChannel(values, op.inputs[1], 1) : (op.w ?? 1);
      return first * second;
    }
    case "clamp":
      return clampFinite(first, op.a ?? Number.NEGATIVE_INFINITY, op.b ?? Number.POSITIVE_INFINITY);
    case "ramp":
      return smoothstep(op.a ?? 0, op.b ?? 1, first);
    case "product": {
      const inputs = op.inputs ?? (op.input ? [op.input] : []);
      if (inputs.length === 0) return 1;
      let product = 1;
      for (const channel of inputs) {
        const v = readChannel(values, channel, 0);
        product *= v > 0 ? v : 0;
      }
      return product;
    }
    default: {
      const never: never = op.op;
      throw new Error(`未知场算子：${String(never)}`);
    }
  }
}

/** 由基础场 + 派生算子构成新场（纯函数；不修改基础场）。 */
export function composeField<Ctx = unknown>(base: SpatialField<Ctx>, ops: readonly FieldOp[]): SpatialField<Ctx> {
  const channels: FieldChannel[] = [...base.channels];
  for (const op of ops) {
    if (!channels.includes(op.name)) channels.push(op.name);
  }
  return {
    channels,
    sample(p: Vec2, ctx: Ctx): FieldValues {
      const baseValues = base.sample(p, ctx);
      if (ops.length === 0) return baseValues;
      const out: Record<FieldChannel, number> = { ...baseValues };
      for (const op of ops) out[op.name] = applyFieldOp(op, out);
      return out;
    },
  };
}

/** 读取某通道在某点的标量值（缺通道 / 非有限值返回 `fallback`）。 */
export function sampleChannel<Ctx = unknown>(
  field: SpatialField<Ctx>,
  channel: FieldChannel,
  p: Vec2,
  ctx: Ctx,
  fallback = 0,
): number {
  const values = field.sample(p, ctx);
  const v = values[channel];
  return typeof v === "number" && Number.isFinite(v) ? v : fallback;
}

/** 由通道采样函数直接定义一个场（产品侧薄适配入口）。 */
export function defineField<Ctx = unknown>(
  channels: readonly FieldChannel[],
  sampler: (p: Vec2, ctx: Ctx) => FieldValues,
): SpatialField<Ctx> {
  return { channels: [...channels], sample: sampler };
}