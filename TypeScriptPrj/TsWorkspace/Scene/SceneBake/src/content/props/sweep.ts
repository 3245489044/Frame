/**
 * 内容道具：sweep（脊线扫掠，布片/管道/装饰条）。
 *
 * 几何优先取统一几何工厂登记的 `sweep` 扩展工厂（05-C 接线）；未命中回落本地 `bakeSweep`。
 * `widthAxis` 显式声明后，截面宽/厚不会随脊线首切向翻转。
 */

import type { PropBuilder } from "scene-framework-three";
import { SWEEP_KIND, bakeSweep, geometryFactory } from "../../bake/adapter.js";
import { expandSweepProfile } from "../../bake/profileFormula.js";
import {
  readNumber,
  readPlates,
  readRipple,
  readSpine,
  readSweepRadii,
  readWarp,
  readWidthAxis,
} from "../../bake/kindParams.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createSweepProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: SWEEP_KIND,
    params: [
      { name: "spine", type: "[x,y,z][]", default: "必填", note: "脊线控制点，≥2 点（几何在局部坐标里直接成型）" },
      { name: "radii", type: "number | number[] | [rx,ry][]", default: "0.1", note: "截面半径，长度须等于脊线点数" },
      { name: "sides", type: "number", default: "16", note: "截面圆周分段 3–64" },
      { name: "refine", type: "number", default: "2", note: "脊线与半径细分倍数 1–6（抹圆折角）" },
      { name: "capStart/capEnd", type: "boolean", default: "true", note: "两端是否封口（做壳时要关掉）" },
      { name: "thickness", type: "number", default: "0", note: "壳厚（米）：>0 时生成有边缘厚度的闭合壳" },
      { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线的正弦位移：布褶/瓦楞" },
      { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲：沿脊线切 N 片、每片独立成壳（叠甲的读法）" },
      { name: "widthAxis", type: "\"auto\"|\"x\"|\"y\"|\"z\"", default: "auto", note: "截面第二半径 radii[1] 的定向轴：显式声明后宽/厚不随脊线方向翻转" },
      { name: "clampToSpine", type: "boolean", default: "false", note: "端点截面压平到该站 Y：保证几何端点=脊线端点（薄片用，管道别开）" },
      { name: "adaptive", type: "boolean", default: "false", note: "自适应细分：按脊线转折角分配站数，平直段降站、折角段加密" },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形：沿轴的半径函数 f=[t,k] 与局部推心 tip（发片收梢/布板束腰）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      // 剖面公式先展开成显式 spine/radii：几何工厂、缓存键、门禁看到的都是同一份参数。
      const expanded = expandSweepProfile(params);
      // 与旧实现同口径：spine/radii/sides 装配期即时校验，其余参数在几何首次成型时校验。
      const spine = readSpine(expanded);
      const radii = readSweepRadii(expanded, spine.length);
      const sides = Math.round(readNumber(expanded, "sides", 16, 3, 64));
      emit(ctx, SWEEP_KIND, expanded, object, () =>
        geometryFactory.build(SWEEP_KIND, expanded) ??
        bakeSweep({
          refine: Math.round(readNumber(expanded, "refine", 2, 1, 6)),
          spine,
          radii,
          sides,
          capStart: expanded["capStart"] !== false,
          capEnd: expanded["capEnd"] !== false,
          ripple: readRipple(expanded),
          thickness: readNumber(expanded, "thickness", 0, 0, 0.2),
          plates: readPlates(expanded),
          widthAxis: readWidthAxis(expanded),
          clampToSpine: expanded["clampToSpine"] === true,
          adaptive: expanded["adaptive"] === true,
          warp: readWarp(expanded),
        }),
      );
    },
  };

  return { schema, builder };
}
