/**
 * 内容道具：pipe（水平铺管）。
 *
 * 圆柱默认沿 +Y，装配时旋转到 +Z，所以「长度」落在 Z 轴，便于沿墙水平铺管。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeRoundedCylinder } from "../../bake/adapter.js";
import { readNumber } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createPipeProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "pipe",
    params: [
      { name: "radius", type: "number", default: "0.12", note: "半径" },
      { name: "length", type: "number", default: "1.5", note: "长度" },
      { name: "segments", type: "number", default: "14", note: "圆周分段" },
      { name: "fillet", type: "number", default: "0", note: "端部圆角半径（米）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const radius = readNumber(params, "radius", 0.12, 0.001, 10);
      const length = readNumber(params, "length", 1.5, 0.001, 40);
      const segments = Math.round(readNumber(params, "segments", 14, 3, 64));
      const fillet = readNumber(params, "fillet", 0, 0, Math.min(radius, length / 2) * 0.9);
      emit(ctx, "pipe", params, object, () => {
        // 圆柱默认沿 +Y；旋转到 +Z，便于水平铺管。
        const cylinder = bakeRoundedCylinder({ radius, height: length, segments, fillet });
        cylinder.rotateX(Math.PI / 2);
        return cylinder;
      });
    },
  };

  return { schema, builder };
}
