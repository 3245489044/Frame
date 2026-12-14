/**
 * 内容道具：boot（鞋楦/靴子）。
 *
 * 底线（heel pitch / toe spring）+ 宽度包络 → 靴面、鞋底板、后跟块，
 * 全部在 `bootGeometry` 里一次成型；本模块只做参数表与范围校验。
 */

import type { PropBuilder } from "scene-framework-three";
import { bootGeometry } from "../../bake/shape/boot.js";
import { readNumber } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createBootProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "boot",
    params: [
      { name: "length", type: "number", default: "0.26", note: "脚长（米）0.06–0.5" },
      { name: "heelPitch", type: "number", default: "0.030", note: "后跟座离地高（米）0–0.15：0 = 平底" },
      { name: "toeSpring", type: "number", default: "0.010", note: "脚尖离地高（米）0–0.05：越大越像翘头靴" },
      { name: "ballWidth", type: "number", default: "0.105", note: "前掌最宽（全额宽，米）" },
      { name: "waistWidth", type: "number", default: "0.078", note: "腰档（足弓）宽（米）" },
      { name: "heelWidth", type: "number", default: "0.070", note: "后跟宽（米）" },
      { name: "toeWidth", type: "number", default: "0.052", note: "脚尖宽（米）：尖头 0.04–0.06、方头 0.07 以上" },
      { name: "toeOutDeg", type: "number", default: "0", note: "脚尖外张角（度）−20–20" },
      { name: "soleThickness", type: "number", default: "0.012", note: "鞋底板厚（米）0–0.05" },
      { name: "sections", type: "number", default: "16", note: "截面边数 6–40" },
      { name: "refine", type: "number", default: "2", note: "纵向细分 1–6" },
      { name: "shaftHeight", type: "number", default: "0", note: "靴筒高（米）0–0.5：0 = 只有鞋；铁靴到小腿中部约 0.30H" },
      { name: "shaftTopWidth", type: "number", default: "0.10", note: "筒口横向宽（全额宽，米）" },
      { name: "shaftDepth", type: "number", default: "0.11", note: "筒口前后深（米）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      emit(ctx, "boot", params, object, () =>
        bootGeometry({
          length: readNumber(params, "length", 0.26, 0.06, 0.5),
          heelPitch: readNumber(params, "heelPitch", 0.030, 0, 0.15),
          toeSpring: readNumber(params, "toeSpring", 0.010, 0, 0.05),
          ballWidth: readNumber(params, "ballWidth", 0.105, 0.02, 0.3),
          waistWidth: readNumber(params, "waistWidth", 0.078, 0.02, 0.3),
          heelWidth: readNumber(params, "heelWidth", 0.070, 0.02, 0.3),
          toeWidth: readNumber(params, "toeWidth", 0.052, 0.01, 0.3),
          toeOutDeg: readNumber(params, "toeOutDeg", 0, -20, 20),
          soleThickness: readNumber(params, "soleThickness", 0.012, 0, 0.05),
          sections: Math.round(readNumber(params, "sections", 16, 6, 40)),
          refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
          shaftHeight: readNumber(params, "shaftHeight", 0, 0, 0.5),
          shaftTopWidth: readNumber(params, "shaftTopWidth", 0.10, 0.02, 0.3),
          shaftDepth: readNumber(params, "shaftDepth", 0.11, 0.02, 0.3),
        }),
      );
    },
  };

  return { schema, builder };
}
