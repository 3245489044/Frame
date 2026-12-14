/**
 * 内容道具：pillar（端部可圆角立柱）。
 *
 * 几何走烘焙专用的 `bakeRoundedCylinder`（直切口柱由统一工厂的 `cylinder` 承担）；
 * `fillet` 上限按「半径 / 半高」钳到 0.9 倍，避免端部圆角吃掉柱体。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeRoundedCylinder } from "../../bake/adapter.js";
import { readNumber } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createPillarProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "pillar",
    params: [
      { name: "radius", type: "number", default: "0.25", note: "半径" },
      { name: "height", type: "number", default: "2.4", note: "高度" },
      { name: "segments", type: "number", default: "20", note: "圆周分段（影响三角数）" },
      { name: "fillet", type: "number", default: "0", note: "端部圆角半径（米）；0 = 直角切口" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const radius = readNumber(params, "radius", 0.25, 0.001, 20);
      const height = readNumber(params, "height", 2.4, 0.001, 40);
      const segments = Math.round(readNumber(params, "segments", 20, 3, 64));
      const fillet = readNumber(params, "fillet", 0, 0, Math.min(radius, height / 2) * 0.9);
      emit(ctx, "pillar", params, object, () => bakeRoundedCylinder({ radius, height, segments, fillet }));
    },
  };

  return { schema, builder };
}
