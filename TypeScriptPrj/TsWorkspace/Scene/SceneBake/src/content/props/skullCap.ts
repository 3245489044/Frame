/**
 * 内容道具：skullCap（贴颅骨的发盖）。
 *
 * `radii` 是半轴而不是直径；`ripple.cycles` 在这里等于「一圈几道发绺」——
 * `skullCapGeometry` 的 uv.x 是方位角，褶皱天然沿身体纵向走。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeSkullCap } from "../../bake/adapter.js";
import { readNumber, readRipple, readSize } from "../../bake/kindParams.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createSkullCapProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "skullCap",
    params: [
      { name: "radii", type: "[rx,ry,rz]", default: "[0.08,0.11,0.09]", note: "颅骨半轴（米）：不是直径，不要和 ellipsoid 的 size 混用" },
      { name: "front", type: "number", default: "62", note: "前额方向的极角（度）：越小越露额头" },
      { name: "back", type: "number", default: "132", note: "后脑方向的极角（度）：越大越披到颈后" },
      { name: "segments", type: "number", default: "32", note: "方位分段 8–128" },
      { name: "rings", type: "number", default: "14", note: "纵向分段 2–96" },
      { name: "volume", type: "number", default: "0", note: "发量：半轴整体放大 1+volume；0.05–0.12 才有发型体积" },
      { name: "sidePart", type: "number", default: "0", note: "侧分角（度）−30–30：发际线在 +X 侧压低，形成斜向分线" },
      { name: "thickness", type: "number", default: "0.012", note: "壳厚（米）：只加底口唇边" },
      { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线位移；cycles 在这里等于「一圈几道发绺」" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const radii = readSize(params, "radii", [0.08, 0.11, 0.09]);
      const front = readNumber(params, "front", 62, 10, 170);
      const back = readNumber(params, "back", 132, 12, 178);
      const segments = Math.round(readNumber(params, "segments", 32, 8, 128));
      const rings = Math.round(readNumber(params, "rings", 14, 2, 96));
      emit(ctx, "skullCap", params, object, () =>
        bakeSkullCap({
          radii: [radii[0], radii[1], radii[2]],
          front,
          back,
          segments,
          rings,
          volume: readNumber(params, "volume", 0, -0.2, 0.4),
          sidePart: readNumber(params, "sidePart", 0, -30, 30),
          ripple: readRipple(params),
          thickness: readNumber(params, "thickness", 0.012, 0, 0.2),
        }),
      );
    },
  };

  return { schema, builder };
}
