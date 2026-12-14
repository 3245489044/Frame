/**
 * 表面高度采样器注册表（SceneBake 侧内置表）。
 *
 * 背景：`applySurface` 原先直接查一个字面量对象 `DISPLACE_PRESETS`，「新增一种高度场」
 * 就等于「改算子文件」。统一采样器注册表落地后，内置三种预设改为**登记**进来的工厂，
 * 配方只携带 `{ type, params }` 描述符（可 JSON 往返），位图这类数据驱动的高度场
 * 也不需要再写新的代码路径。
 *
 * 纪律：
 * - 既有预设的数学表达式逐字保留——注册只是换了取得方式，采样值必须逐位不变。
 * - 参数非法抛 `sampler/invalid-params`，类型未注册抛 `sampler/unknown-type`，不静默兜底。
 */

import { SamplerError, SamplerRegistry, type HeightSampler } from "scene-framework";

/** 采样器描述符里 `wrap` 的取值：UV 越界如何回退。 */
export type WrapMode = "clamp" | "repeat" | "mirror";

const WRAP_MODES: readonly WrapMode[] = ["clamp", "repeat", "mirror"];

/** 位图高度场参数：`pixels` 是按行主序展平的 0..1 灰度。 */
export interface BitmapSamplerParams {
  readonly pixels: readonly number[];
  readonly width: number;
  readonly height: number;
  readonly wrap?: WrapMode;
}

function invalid(message: string, detail?: unknown): never {
  throw new SamplerError("sampler/invalid-params", message, detail);
}

function positiveInt(value: unknown, name: string): number {
  if (!(typeof value === "number" && Number.isInteger(value) && value > 0)) {
    invalid(`bitmap.${name} 必须是正整数，实际: ${String(value)}`, { name, value });
  }
  return value as number;
}

/** 把 UV 归一化到整数像素下标；越界按 wrap 策略回退（不做隐式镜像/重复混用）。 */
function pixelIndex(value: number, size: number, wrap: WrapMode): number {
  if (!Number.isFinite(value)) invalid(`UV 分量必须是有限数，实际: ${String(value)}`, { value });
  if (wrap === "clamp") {
    const clamped = Math.min(1, Math.max(0, value));
    return Math.min(size - 1, Math.floor(clamped * size));
  }
  if (wrap === "repeat") {
    const wrapped = value - Math.floor(value);
    return Math.min(size - 1, Math.floor(wrapped * size));
  }
  // mirror：按 2 为周期折返，负方向同样折返。
  const period = Math.abs(value) % 2;
  const mirrored = period > 1 ? 2 - period : period;
  return Math.min(size - 1, Math.floor(mirrored * size));
}

/** 位图高度场：按 UV 取最近邻灰度，越界按 wrap 策略回退。 */
export function createBitmapSampler(params: Record<string, unknown>): HeightSampler {
  const value = params as Partial<BitmapSamplerParams>;
  const width = positiveInt(value.width, "width");
  const height = positiveInt(value.height, "height");
  if (!Array.isArray(value.pixels)) invalid("bitmap.pixels 必须是数字数组", { pixels: value.pixels });
  const pixels = value.pixels as readonly number[];
  if (pixels.length !== width * height) {
    invalid(`bitmap.pixels 长度 ${pixels.length} 与 ${width}×${height} 不一致`, {
      expected: width * height,
      actual: pixels.length,
    });
  }
  for (const item of pixels) {
    if (typeof item !== "number" || !Number.isFinite(item) || item < 0 || item > 1) {
      invalid(`bitmap.pixels 分量必须是 [0,1] 内的有限数，实际: ${String(item)}`, { item });
    }
  }
  const wrap = (value.wrap ?? "clamp") as WrapMode;
  if (!WRAP_MODES.includes(wrap)) {
    invalid(`bitmap.wrap 非法: ${String(wrap)}（可用: ${WRAP_MODES.join(" / ")}）`, { wrap });
  }

  return (u, v) => {
    const x = pixelIndex(u, width, wrap);
    const y = pixelIndex(v, height, wrap);
    return pixels[y * width + x] as number;
  };
}

/** 内置采样器注册表：预设名即采样器类型名。 */
export const SURFACE_SAMPLERS = new SamplerRegistry();

SURFACE_SAMPLERS.register("corrugation", () => {
  /** 瓦楞：沿 U 的余弦肋条。 */
  return (u: number) => 0.5 + 0.5 * Math.cos(u * Math.PI * 2 * 8);
});

SURFACE_SAMPLERS.register("grille", () => {
  /** 格栅：U/V 双向窄脊，交叉处略高。 */
  return (u: number, v: number) => {
    const su = Math.pow(0.5 + 0.5 * Math.cos(u * Math.PI * 2 * 6), 8);
    const sv = Math.pow(0.5 + 0.5 * Math.cos(v * Math.PI * 2 * 6), 8);
    return Math.min(1, su + sv);
  };
});

SURFACE_SAMPLERS.register("dimple", () => {
  /** 压痕：低频块状起伏。 */
  return (u: number, v: number) => {
    const r = Math.hypot(u - 0.5, v - 0.5);
    return 0.5 + 0.5 * Math.cos(r * Math.PI * 4);
  };
});

SURFACE_SAMPLERS.register("bitmap", (params) => createBitmapSampler(params));

/** 内置预设名（不含数据驱动的 `bitmap`）。 */
export const BUILTIN_SURFACE_PRESETS: readonly string[] = ["corrugation", "grille", "dimple"];

/**
 * 既有调用面的预设表：仍导出同一批可直接调用的采样器。
 *
 * 由注册表工厂以空参数构造，所以新增/覆写注册表条目会同步反映到这里，
 * 不再出现「算子表与注册表两份实现」。
 */
export const DISPLACE_PRESETS: Readonly<Record<string, HeightSampler>> = Object.fromEntries(
  BUILTIN_SURFACE_PRESETS.map((type) => [type, SURFACE_SAMPLERS.require({ type })]),
) as Readonly<Record<string, HeightSampler>>;

/** 按类型名 + 参数表取采样器；未注册抛 `sampler/unknown-type`。 */
export function resolveSurfaceSampler(type: string, params?: Record<string, unknown>): HeightSampler {
  return SURFACE_SAMPLERS.require(params === undefined ? { type } : { type, params });
}
