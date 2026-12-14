/**
 * 内容道具：ellipsoid（解析法线椭球）。
 *
 * `size` 是三轴直径，`bakeEllipsoid` 收的是半轴，所以这里除以 2；
 * 与统一工厂的 `ellipsoid`（同样吃直径三元组）口径不同，不要混用参数。
 *
 * 脸型不靠「多摆几个椭球」：一条 `warp` 分段半径函数就能收下颌/收颧骨，
 * 见 `bake/warp.ts`。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeEllipsoid } from "../../bake/adapter.js";
import { readNumber, readSize, readWarp } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createEllipsoidProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "ellipsoid",
    params: [
      { name: "size", type: "number | [rx,ry,rz]", default: "0.2", note: "三轴**直径**（米）：内部除以 2 得到半轴" },
      { name: "segments", type: "number", default: "24", note: "经度分段 6–128" },
      { name: "rings", type: "number", default: "16", note: "纬度分段 3–128" },
      {
        name: "warp",
        type: "{axis,f,tip}",
        default: "关",
        note: "通用变形：沿轴的半径函数 f=[t,k] 与局部推心 tip（下颌收窄、下巴前凸）",
      },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const radii = readSize(params, "size", [0.2, 0.2, 0.2]);
      const segments = Math.round(readNumber(params, "segments", 24, 6, 128));
      const rings = Math.round(readNumber(params, "rings", 16, 3, 128));
      emit(ctx, "ellipsoid", params, object, () =>
        bakeEllipsoid({
          radii: [radii[0] / 2, radii[1] / 2, radii[2] / 2],
          segments,
          rings,
          warp: readWarp(params),
        }),
      );
    },
  };

  return { schema, builder };
}
