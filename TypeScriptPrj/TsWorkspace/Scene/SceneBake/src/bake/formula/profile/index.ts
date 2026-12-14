/**
 * 剖面公式层（profile formula）统一出口。
 *
 * 子模块分工：
 * - `schema.ts`：类型定义 + `Record<string, unknown>` 校验读取；
 * - `sampler.ts`：控制点/段写法 → 采样站表；
 * - `sweep.ts`：采样站表 → 显式 spine + radii；
 * - `lathe.ts`：采样站表 → 显式 `[[r, y], ...]`。
 *
 * 插值内核在 `math/`，本层不重写数学；只做参数归一化，不产几何。
 */

export {
  readProfileFormula,
  MAX_PROFILE_SAMPLES,
  type ProfileFormula,
  type ProfileRow,
} from "./schema.js";
export {
  sampleProfileObject,
  type ProfileSamples,
} from "./sampler.js";
export { expandSweepProfile } from "./sweep.js";
export { expandLatheProfile } from "./lathe.js";
