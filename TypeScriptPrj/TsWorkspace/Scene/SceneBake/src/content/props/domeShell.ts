/**
 * 内容道具：domeShell（帽形/灯罩/碗）。
 *
 * 剖面由 `domeShellProfile` 从「水平半径 + 顶点高度 + 弧终止极角 + 唇边」算出，
 * 再交给 `bakeLathe` 旋转；所以本 kind 不查统一工厂（参数表与 lathe 不同形）。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeLathe } from "../../bake/adapter.js";
import { domeShellProfile } from "../../bake/shape/cap.js";
import { readNumber, readPlates, readRipple } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createDomeShellProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "domeShell",
    params: [
      { name: "radius", type: "number", default: "0.12", note: "水平半径（米）" },
      { name: "height", type: "number", default: "0.10", note: "顶点高出边缘的高度（米）" },
      { name: "thetaMax", type: "number", default: "92", note: "弧终止极角（度）：90 边缘竖直，>90 内收" },
      { name: "flange", type: "number", default: "0.018", note: "底部沿母线弧长继续下垂的米数（>0 向下扣，不是外扩）" },
      { name: "lip", type: "number", default: "0.014", note: "唇边向下厚度（米）" },
      { name: "samples", type: "number", default: "14", note: "弧采样点数 4–48" },
      { name: "segments", type: "number", default: "48", note: "圆周分段 3–128" },
      { name: "refine", type: "number", default: "1", note: "母线细分 1–6" },
      { name: "thickness", type: "number", default: "0.012", note: "壳厚（米）" },
      { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const radius = readNumber(params, "radius", 0.12, 0.005, 4);
      const height = readNumber(params, "height", 0.1, 0.005, 4);
      const thetaMax = readNumber(params, "thetaMax", 92, 30, 150);
      const flange = readNumber(params, "flange", 0.018, 0, 0.2);
      const lip = readNumber(params, "lip", 0.014, 0, 0.2);
      const samples = Math.round(readNumber(params, "samples", 14, 4, 48));
      const segments = Math.round(readNumber(params, "segments", 48, 3, 128));
      emit(ctx, "domeShell", params, object, () =>
        bakeLathe({
          profile: domeShellProfile({ radius, height, thetaMax, flange, lip, samples }),
          segments,
          refine: Math.round(readNumber(params, "refine", 1, 1, 6)),
          ripple: readRipple(params),
          thickness: readNumber(params, "thickness", 0.012, 0, 0.2),
          plates: readPlates(params),
        }),
      );
    },
  };

  return { schema, builder };
}
