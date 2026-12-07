/**
 * 内容道具：floor（圆角地板）。几何经 `bakeBox` 取统一工厂/本地圆角盒。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeBox } from "../../bake/adapter.js";
import { readBevel, readBulge, readSegments, readSize } from "../../bake/kindParams.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createFloorProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "floor",
    params: [
      { name: "size", type: "[width,thickness,depth]", default: "[4,0.15,4]", note: "地板尺寸" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
      { name: "bevel", type: "number", default: "0.02", note: "棱边圆角半径（米）；0 = 直角盒" },
      { name: "bevelSegments", type: "number", default: "2", note: "圆角弧度细分 1–8（越大越圆；默认 2 与旧库面数持平）" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const size = readSize(params, "size", [4, 0.15, 4]);
      emit(ctx, "floor", params, object, () =>
        bakeBox("floor", {
          width: size[0],
          height: size[1],
          depth: size[2],
          radius: readBevel(params, size),
          segments: readSegments(params),
          bulge: readBulge(params, size),
        }),
      );
    },
  };

  return { schema, builder };
}
