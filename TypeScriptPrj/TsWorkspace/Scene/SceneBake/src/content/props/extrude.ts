/**
 * 内容道具：extrude（2D 外环沿 +Z 挤出；带 `path` 时升级为任意截面沿路径扫掠 = profileSweep，P1-1）。
 *
 * 轮廓校验与几何在 `bake/shape/extrude.ts`（坐标系/自交/退化/桥接），本模块只做参数表与发射；
 * 倒角 `bevel` 非 0 仍被显式拒绝；`holes`（孔环）只随 `path` 支持。
 */

import type { PropBuilder } from "scene-framework-three";
import { extrudeGeometry } from "../../bake/shape/extrude.js";
import { readNumber, readOutline } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createExtrudeProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "extrude",
    params: [
      { name: "outline", type: "[x,y][]", default: "必填", note: "XY 平面外环点列，≥3 点；带 path 时为截面外环（局部 uv 平面）" },
      { name: "depth", type: "number", default: "0.1", note: "沿 +Z 挤出厚度（米）；带 path 时槽位保留但不参与几何" },
      { name: "bevel", type: "number", default: "0", note: "端部倒角半径（米）；v1 暂不支持，须为 0" },
      { name: "path", type: "[x,y,z][]", default: "关", note: "扫掠路径站点（局部坐标，≥2 站）；给 = profileSweep，截面沿路径逐站铺开" },
      { name: "scale", type: "[t,s][]", default: "1", note: "沿归一化弧长 t∈[0,1] 的截面缩放表（分段线性）" },
      { name: "twist", type: "[t,deg][]", default: "0", note: "沿归一化弧长绕切向的扭转表（度）" },
      { name: "pathResample", type: "\"none\"|\"smooth\"", default: "none", note: "路径重采样：smooth = 向心 CR ×4 增站（站数 S=(原站点−1)×4+1，triOf 同源）" },
      { name: "holes", type: "[x,y][][]", default: "关", note: "孔环点列表（与 outline 同平面；仅带 path 时支持）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const outline = readOutline(params);
      // depth 仍在装配期即时校验（与旧实现同口径，报错时机不变）。
      readNumber(params, "depth", 0.1, 1e-4, 400);
      emit(ctx, "extrude", params, object, () => extrudeGeometry(params));
    },
  };

  return { schema, builder };
}