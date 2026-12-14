/**
 * 内容道具：extrude（2D 外环沿 +Z 挤出）。
 *
 * 轮廓校验在 `bake/extrude.ts`（坐标系/自交/退化），本模块只做参数表与发射；
 * 孔环与倒角属于第二版，`bevel` 非 0 会被显式拒绝。
 */

import type { PropBuilder } from "scene-framework-three";
import { extrudeGeometry } from "../../bake/shape/extrude.js";
import { readNumber, readOutline } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createExtrudeProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "extrude",
    params: [
      { name: "outline", type: "[x,y][]", default: "必填", note: "XY 平面外环点列，≥3 点；孔环留待第二版" },
      { name: "depth", type: "number", default: "0.1", note: "沿 +Z 挤出厚度（米）" },
      { name: "bevel", type: "number", default: "0", note: "端部倒角半径（米）；v1 暂不支持，须为 0" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const outline = readOutline(params);
      const depth = readNumber(params, "depth", 0.1, 1e-4, 400);
      emit(ctx, "extrude", params, object, () =>
        extrudeGeometry({ outline, depth, bevel: readNumber(params, "bevel", 0, 0, 0.2) }),
      );
    },
  };

  return { schema, builder };
}

