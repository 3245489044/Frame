/**
 * 内容道具：crate（圆角箱）。
 *
 * 该 kind 的几何来自烘焙适配入口 `bakeBox`（先查统一几何工厂、未命中回落本地圆角盒）；
 * 本模块只负责参数表、schema 与「落到批次」的发射，不持有几何缓存。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeBox } from "../../bake/adapter.js";
import { readBevel, readBulge, readSegments, readSize } from "../../bake/params/readers/index.js";
import { deformByParams } from "./shared.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createCrateProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "crate",
    params: [
      { name: "size", type: "number | [x,y,z]", default: "1", note: "箱体尺寸（米）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
      { name: "bevel", type: "number", default: "0.02", note: "棱边圆角半径（米）；0 = 直角盒" },
      { name: "bevelSegments", type: "number", default: "2", note: "圆角弧度细分 1–8（越大越圆；默认 2 与旧库面数持平）" },
      { name: "bulge", type: "number", default: "0", note: "主面外凸量（米）；0 = 关闭" },
      { name: "warp", type: "object", default: "null", note: "曲面修饰：{axis, f:[[t,k]…], tip?} 沿轴半径函数，只动顶点不动拓扑" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const size = readSize(params, "size", [1, 1, 1]);
      emit(ctx, "crate", params, object, () =>
        // 先圆角后曲面：warp 只按顶点位移，必须在几何定型之后（见 deformByParams）
        deformByParams(
          bakeBox("crate", {
            width: size[0],
            height: size[1],
            depth: size[2],
            radius: readBevel(params, size),
            segments: readSegments(params),
            bulge: readBulge(params, size),
          }),
          params,
        ),
      );
    },
  };

  return { schema, builder };
}
