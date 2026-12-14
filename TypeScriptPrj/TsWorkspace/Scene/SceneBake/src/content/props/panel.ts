/**
 * 内容道具：panel（布板：外套、裙、披风、垂布）。
 *
 * 与 `lathe` 的分工：`lathe` 只做**闭合回转体**（底座、腰带、领口）；
 * 凡是要「前襟随高度张开 + 下摆外扩 + 褶」的，一律走 `panel`。
 * 三片布（左前/右前/后）用同一份参数、不同 `arc` 拼成一件开襟外套。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakePanel } from "../../bake/adapter.js";
import { readNumber, readRipple, readSpine, readPleats, readPanel, readPanelOutline, readRingSpacing, ringSegments } from "../../bake/params/readers/index.js";
import { SceneBakeError } from "../../errors.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createPanelProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "panel",
    params: [
      { name: "spine", type: "[x,y,z][]", default: "必填", note: "脊线（≥2 点）：站按这条折线的弧长取样" },
      {
        name: "sections",
        type: "{t,r,arc}[]",
        default: "必填",
        note: "逐站剖面：t 0..1 覆盖首末、r 为弧半径（米）、arc 为 [起始,跨度] 度",
      },
      { name: "sides", type: "number", default: "32", note: "方位向分段 3–128" },
      { name: "pleats", type: "{count,depth}", default: "关", note: "褶：沿方位角加减半径，改变截面形状" },
      { name: "hem", type: "{flare,start,power,waveCycles,waveAmplitude}", default: "关", note: "下摆外扩与波浪边" },
      {
        name: "outline",
        type: "{power,side,front,back}",
        default: "关（圆弧）",
        note: "截面轮廓：超椭圆指数 power 2–6、侧向/前/后半径倍数 0.3–3；拼成一件外套的各片必须给同一组值，否则侧缝会开口",
      },
      { name: "ringSpacing", type: "\"angle\"|\"arc\"", default: "angle（带 outline 自动 arc）", note: "弧上取点：angle 参数角 / arc 弧长均分；弧长模式下褶与 UV 都按弧长比例走" },
      { name: "thickness", type: "number", default: "0.008", note: "布厚（米）：成壳加布边" },
      { name: "wrinkle", type: "{amplitude,cycles,phase}", default: "关", note: "布面起伏：沿法线的正弦位移（不是褶）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const spacing = readRingSpacing(params);
      if (spacing === "chord") {
        // 显式拒绝而不是静默降级成 arc：布板的褶相位挂在 `u`（弧长比例）上，取点表要量的轮廓
        // 因此依赖取点本身，弦长均分在这里是个不动点问题。`lathe` / `sweep` 的径向是纯角度函数。
        throw new SceneBakeError(
          "props/param-invalid",
          "panel 不支持 ringSpacing:\"chord\"（褶相位与弧长比例 u 耦合）；改用 lathe/sweep，或退回 \"arc\"",
          { kind: "panel" },
        );
      }
      emit(ctx, "panel", params, object, () =>
        bakePanel({
          spine: readSpine(params),
          sections: readPanel(params),
          sides: ringSegments("panel", params),
          pleats: readPleats(params),
          hem: readPanelHem(params),
          outline: readPanelOutline(params),
          ringSpacing: spacing,
          wrinkle: readRipple(params),
          thickness: readNumber(params, "thickness", 0.008, 0, 0.2),
        }),
      );
    },
  };

  return { schema, builder };
}

/** `hem` 逐字段读，缺省 0（不外扩）；越界直接抛，不静默兜底。 */
function readPanelHem(params: Readonly<Record<string, unknown>>): { flare?: number; start?: number; power?: number; waveCycles?: number; waveAmplitude?: number } | undefined {
  const value = params["hem"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new Error(`panel.hem 必须是 {flare,start,power,waveCycles,waveAmplitude} 对象，实际: ${String(value)}`);
  }
  const record = value as Record<string, unknown>;
  const number = (key: string, fallback: number, min: number, max: number): number => {
    const raw = record[key];
    if (raw === undefined) return fallback;
    if (typeof raw !== "number" || !Number.isFinite(raw) || raw < min || raw > max) {
      throw new Error(`panel.hem.${key} 必须在 ${min}..${max}，实际: ${String(raw)}`);
    }
    return raw;
  };
  return {
    flare: number("flare", 0, 0, 3),
    start: number("start", 0.5, 0, 0.95),
    power: number("power", 2, 0.2, 6),
    waveCycles: Math.round(number("waveCycles", 0, 0, 24)),
    waveAmplitude: number("waveAmplitude", 0, 0, 0.2),
  };
}
