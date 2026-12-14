/**
 * 内容道具：strandAlong（垂布 / 长发板条）。
 *
 * N 条窄片从一点下垂，宽度递减、末端外飘；每片独立成壳，所以两条并排不会共面。
 */

import type { PropBuilder } from "scene-framework-three";
import { strandAlongGeometry } from "../../bake/shape/strand.js";
import { readNumber, readPoint } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createStrandAlongProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "strandAlong",
    params: [
      { name: "from", type: "[x,y,z]", default: "[0,0,0]", note: "起始点（局部坐标，米）" },
      { name: "count", type: "number", default: "3", note: "条数 1–20" },
      { name: "length", type: "number", default: "0.4", note: "下垂长度（米）" },
      { name: "spread", type: "number", default: "0.1", note: "横向总跨距（米）" },
      { name: "depth", type: "number", default: "0.02", note: "沿 +Z 的推进（米）" },
      { name: "width", type: "number", default: "0.06", note: "起始宽（全额，米）" },
      { name: "widthEnd", type: "number", default: "0.04", note: "末端宽（全额，米）" },
      { name: "thickness", type: "number", default: "0.006", note: "片厚（米）" },
      { name: "bend", type: "number", default: "0", note: "末端额外漂移（米，+Z 向后）" },
      { name: "waveCycles", type: "number", default: "0", note: "纵向波浪数 0–6" },
      { name: "waveAmplitude", type: "number", default: "0", note: "波浪振幅（米）0–0.05" },
      { name: "sides", type: "number", default: "6", note: "每片截面边数 4–16" },
      { name: "stations", type: "number", default: "8", note: "纵向站数 3–24" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const from = readPoint(params, "from", [0, 0, 0]);
      emit(ctx, "strandAlong", params, object, () =>
        strandAlongGeometry({
          origin: [from[0], from[1], from[2]],
          count: Math.round(readNumber(params, "count", 3, 1, 20)),
          length: readNumber(params, "length", 0.4, 0.02, 2),
          spread: readNumber(params, "spread", 0.1, 0, 1),
          depth: readNumber(params, "depth", 0.02, -0.5, 0.5),
          width: readNumber(params, "width", 0.06, 0.002, 0.5),
          widthEnd: readNumber(params, "widthEnd", 0.04, 0.001, 0.5),
          thickness: readNumber(params, "thickness", 0.006, 0.0005, 0.05),
          bend: readNumber(params, "bend", 0, -0.3, 0.3),
          waveCycles: readNumber(params, "waveCycles", 0, 0, 6),
          waveAmplitude: readNumber(params, "waveAmplitude", 0, 0, 0.05),
          sides: Math.round(readNumber(params, "sides", 6, 4, 16)),
          stations: Math.round(readNumber(params, "stations", 8, 3, 24)),
        }),
      );
    },
  };

  return { schema, builder };
}
