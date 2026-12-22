/**
 * 木质类配方：原木、风化木、拼板木板。
 *
 * 三者都只是 `fields/grainField.ts`（方向性木纹场）的薄封装：
 * 算法、坐标口径、对比度上限、平铺各向异性噪声只有那一份；
 * 这里只声明「默认树种 + 拼板默认条数」，参数键仍走 `surface.params`。
 */

import { woodField } from "../fields/grainField.js";
import type { PresetFactory } from "./types.js";

/** 原木（直纹细密）：默认树种 hinoki。 */
const wood: PresetFactory = (params) => woodField("hinoki", params);

/** 风化木：默认树种 cedar_weathered（灰化重、纹距略宽）。 */
const weatheredWood: PresetFactory = (params) => woodField("cedar_weathered", params);

/** 拼板木板：默认树种 oak，横向拼 4 块板（`boards` 可覆盖）。 */
const woodBoards: PresetFactory = (params) => woodField("oak", params, { boards: 4 });

export const WOOD_PRESETS: Readonly<Record<string, PresetFactory>> = {
  wood,
  weathered_wood: weatheredWood,
  wood_boards: woodBoards,
};