/**
 * 内容道具：lathe（剖面旋转体，裙摆/桶/瓦楞都走这里）。
 *
 * 几何优先取统一几何工厂登记的 `lathe` 扩展工厂（05-C 接线，由 `bake/adapter.ts` 注入）；
 * 未命中时回落本地 `bakeLathe`。两条分支共用同一份参数表，产物逐位一致。
 */

import type { PropBuilder } from "scene-framework-three";
import { LATHE_KIND, bakeLathe, geometryFactory } from "../../bake/adapter.js";
import { expandLatheProfile } from "../../bake/formula/profile/index.js";
import { readNumber, readPlates, readPleats, readProfile, readRipple, readRingSpacing, readWarp } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createLatheProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: LATHE_KIND,
    params: [
      { name: "profile", type: "[radius,height][]", default: "必填", note: "剖面点序列，≥2 点；半径 ≥ 0" },
      { name: "segments", type: "number", default: "28", note: "圆周分段 3–128" },
      { name: "refine", type: "number", default: "2", note: "母线细分倍数 1–6（抹圆折角，曲面更连续）" },
      { name: "adaptive", type: "boolean", default: "false", note: "自适应母线细分：按转折角分配站数，方案写入 userData.refinement" },
      { name: "stationBudget", type: "number", default: "不限", note: "自适应总站数上限；超限显式拒绝（geometry/refine-budget）" },
      { name: "arcStartDeg", type: "number", default: "0", note: "起始方位角（度，0 指向 +Z）" },
      { name: "arcLengthDeg", type: "number", default: "360", note: "方位角跨度 5–360；<360 得到带侧边界的开壳（开襟/半裙）" },
      { name: "arcStartEndDeg", type: "number", default: "同 arcStartDeg", note: "剖面末点的起始方位角：与顶部插值，用于上合下开的开襟" },
      { name: "arcLengthEndDeg", type: "number", default: "同 arcLengthDeg", note: "剖面末点的跨度：与顶部插值，让开襟越往下越开" },
      { name: "thickness", type: "number", default: "0", note: "壳厚（米）：>0 时生成有边缘厚度的闭合壳（需剖面开口）" },
      { name: "pleats", type: "{count,depth}", default: "关", note: "褶：沿方位角加减**截面半径**（改轮廓），一圈 count 道、depth 米深；生成期求值" },
      { name: "ringSpacing", type: "\"angle\"|\"arc\"|\"chord\"", default: "angle（带褶自动 arc）", note: "环上取点：arc 按**含褶**轮廓做弧长均分 / chord 弦长均分（褶周期顶点少时弧长仍不匀，实测 1.18×）；带褶缺省 arc" },
      { name: "pitch", type: "number", default: "0", note: "螺旋节距（米 / 每整圈沿 +Y 升高量）：>0 得到螺旋（弹簧/螺纹环）；只改 y 偏移，三角数不变" },
      { name: "refineSagitta", type: "number", default: "关", note: "曲率自适应站距（米，(0,0.05]）：给出时不看 refine 倍数，按弦高容限在母线上挑站" },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形：沿轴的半径函数 f=[t,k] 与局部推心 tip（收腰/收踝/下颌）" },
      { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线的正弦位移：裙摆/瓦楞/褶皱" },
      { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲：沿母线切 N 片、每片独立成壳（叠甲的读法）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      // 母线公式先展开成显式 [[r,y],...]，下游（工厂/缓存/门禁）看到的手写形态。
      const expanded = expandLatheProfile(params);
      // 与旧实现同口径：profile/segments 装配期即时校验，其余参数在几何首次成型时校验。
      const profile = readProfile(expanded);
      const segments = Math.round(readNumber(expanded, "segments", 28, 3, 128));
      emit(ctx, LATHE_KIND, expanded, object, () =>
        geometryFactory.build(LATHE_KIND, expanded) ??
        bakeLathe({
          profile,
          segments,
          refine: Math.round(readNumber(expanded, "refine", 2, 1, 6)),
          adaptive: expanded["adaptive"] === true,
          ...(typeof expanded["stationBudget"] === "number" ? { stationBudget: expanded["stationBudget"] } : {}),
          arcStartDeg: readNumber(expanded, "arcStartDeg", 0, -360, 360),
          arcLengthDeg: readNumber(expanded, "arcLengthDeg", 360, 5, 360),
          arcStartEndDeg: readNumber(expanded, "arcStartEndDeg", readNumber(expanded, "arcStartDeg", 0, -360, 360), -360, 360),
          arcLengthEndDeg: readNumber(expanded, "arcLengthEndDeg", readNumber(expanded, "arcLengthDeg", 360, 5, 360), 5, 360),
          pleats: readPleats(expanded),
          ringSpacing: readRingSpacing(expanded),
          pitch: readNumber(expanded, "pitch", 0, -100, 100),
          refineSagitta: expanded["refineSagitta"] as number | undefined,
          warp: readWarp(expanded),
          ripple: readRipple(expanded),
          thickness: readNumber(expanded, "thickness", 0, 0, 0.2),
          plates: readPlates(expanded),
        }),
      );
    },
  };

  return { schema, builder };
}
