/** 动作：kinds —— Agent 的能力发现面（可用 kind / 材质预设 / loc 规则 / 预算默认值）。 */

import { createBuiltinProps } from "../bake/assemble/props.js";
import { SURFACE_PRESET_NAMES } from "../recipe/materials.js";
import { DEFAULT_BUDGET } from "../recipe/budget.js";
import { type ActionResult, success } from "./types.js";

const LOC_RULE_TYPES = [
  { type: "line", note: "沿线段均匀/居中布置；paramsByIndex 可逐点覆盖参数" },
  { type: "series", note: "从 origin 按 step 递增排布" },
  { type: "scatter", note: "在 xz 矩形内按 seed 散布，可给 yaw 区间" },
  { type: "custom", note: "引用代码侧注册的 ruleId；JSON 不携带实现" },
];

const PREVIEW_VIEWS = ["iso", "front", "top", "back", "bottom"];

export interface KindsParams {
  readonly outPath?: string;
}

export function runKinds(_params: KindsParams): ActionResult {
  const props = createBuiltinProps();
  try {
    const data = {
      kinds: props.kinds,
      kindSchemas: props.schemas,
      surfacePresets: SURFACE_PRESET_NAMES,
      locRuleTypes: LOC_RULE_TYPES,
      previewViews: PREVIEW_VIEWS,
      defaultBudget: { ...DEFAULT_BUDGET, preview: { ...DEFAULT_BUDGET.preview } },
      profiles: ["props", "hero", "collision"],
      actions: ["plan", "bake", "preview", "check", "catalog", "batch", "kinds"],
    };
    return success(`可用 kind ${props.kinds.length} 个，表面预设 ${SURFACE_PRESET_NAMES.length} 个`, data);
  } finally {
    props.dispose();
  }
}
