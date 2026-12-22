/**
 * 内容道具：sweep（脊线扫掠，布片/管道/装饰条）。
 *
 * 几何优先取统一几何工厂登记的 `sweep` 扩展工厂（05-C 接线）；未命中回落本地 `bakeSweep`。
 * `widthAxis` 显式声明后，截面宽/厚不会随脊线首切向翻转。
 */

import type { PropBuilder } from "scene-framework-three";
import { SWEEP_KIND, bakeSweep, geometryFactory } from "../../bake/adapter.js";
import { MAX_SWEEP_SIDES } from "../../bake/shape/sweep.js";
import { expandSweepProfile } from "../../bake/formula/profile/index.js";
import {
  readNumber,
  readPlates,
  readRipple,
  readSection,
  readRingSpacing,
  readNormalMode,
  readRefineParam,
  readSpine,
  readSweepRadii,
  readWarp,
  readWidthAxis,
} from "../../bake/params/readers/index.js";
import { readRelief } from "../../bake/post/relief.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

export function createSweepProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: SWEEP_KIND,
    params: [
      { name: "spine", type: "[x,y,z][]", default: "必填", note: "脊线控制点，≥2 点（几何在局部坐标里直接成型）" },
    { name: "profile", type: "[t,r,…][]", default: "不写", note: "母线站表：装载期展开成脊线+半径（与 spine/radii 等效，别两套都写）；可写成曲线/段描述对象" },
    { name: "spineBone", type: "{from,to,points}", default: "不写", note: "脊线直接取骨段（from/to + 等分点数 points 或参数位置 t）；与 spine 二选一" },
      { name: "radii", type: "number | number[] | [rx,ry][]", default: "0.1", note: "截面半径，长度须等于脊线点数" },
      { name: "sides", type: "number", default: "16", note: "截面圆周分段 3–256（头/眼窝这类要开窗的壳取 128+，否则眼裂只有 4 格）" },
      { name: "refine", type: "number", default: "2", note: "脊线与半径细分倍数 1–6（抹圆折角）" },
      { name: "capStart", type: "boolean", default: "true", note: "起点是否封口（做壳时要关掉）" },
    { name: "capEnd", type: "boolean", default: "true", note: "末点是否封口（做壳时要关掉）" },
      { name: "thickness", type: "number", default: "0", note: "壳厚（米）：>0 时生成有边缘厚度的闭合壳" },
      { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线的正弦位移：布褶/瓦楞" },
      { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲：沿脊线切 N 片、每片独立成壳（叠甲的读法）" },
      { name: "widthAxis", type: "\"auto\"|\"x\"|\"y\"|\"z\"", default: "auto", note: "截面第二半径 radii[1] 的定向轴：显式声明后宽/厚不随脊线方向翻转" },
      { name: "section", type: "{power,front,back,ref}", default: "关（椭圆）", note: "截面轮廓：超椭圆指数 power 2–10、front/back 前后半径倍数 0.3–3、ref 判定前向的世界轴（默认 +z）" },
      { name: "ringSpacing", type: "\"angle\"|\"arc\"|\"chord\"", default: "angle（带 section 自动 arc）", note: "环上取点：angle 参数角（旧）/ arc 弧长均分 / chord 弦长均分（椭圆 rx≠ry、超椭圆拐角处弦短于弧，要四边形等宽用 chord）" },
      { name: "normalMode", type: "\"section\"|\"surface\"", default: "section", note: "侧壁法线来源：section 按截面参数方程解析求导（旧）/ surface 对站位×环向网格做中心差分（把轮廓起伏算进法线）" },
      { name: "refineParam", type: "\"uniform\"|\"chord\"|\"centripetal\"", default: "uniform", note: "脊线 / 半径重采样的样条参数化：uniform 历史 CR（旧）/ chord 弦长 / centripetal 向心（不等距控制点不过冲打结）" },
      { name: "tilt", type: "[[t, 度], …]", default: "关", note: "逐站倾斜表（归一化弧长 t∈[0,1]）：绕切向旋转截面，与 twist 同一语义/实现" },
      { name: "refineSagitta", type: "number", default: "关", note: "曲率自适应站距（米，(0,0.05]）：给出时不看 refine 倍数，按弦高容限在脊线上挑站（半径同步）" },
      { name: "clampToSpine", type: "boolean", default: "false", note: "端点截面压平到该站 Y：保证几何端点=脊线端点（薄片用，管道别开）" },
      { name: "adaptive", type: "boolean", default: "false", note: "自适应细分：按脊线转折角分配站数，平直段降站、折角段加密" },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形：沿轴的半径函数 f=[t,k] 与局部推心 tip（发片收梢/布板束腰）" },
      { name: "relief", type: "{at,span,deg,degSpan,height}[]", default: "关", note: "径向浮雕：沿脊线 t∈[0,1] 与环向角 deg 的二维高斯位移（正值外凸=鼻梁/唇珠，负值内凹=眼窝），在成壳前施加，属同一张皮" },
      {
        name: "openings",
        type: "{tRange,phiRange,innerHalf,shape,rings,depth}[]",
        default: "关",
        note: "开窗：在参数域矩形 [t0,t1]×[φ0,φ1] 内挖洞，桥接到内环（眼眶/口裂）。边界顶点复用壳的原索引，所以没有补片缝；在成壳前施加",
      },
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
      const sides = Math.round(readNumber(expanded, "sides", 16, 3, MAX_SWEEP_SIDES));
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
          relief: readRelief(expanded),
          section: readSection(expanded),
          ringSpacing: readRingSpacing(expanded),
          normalMode: readNormalMode(expanded),
          refineParam: readRefineParam(expanded),
          tilt: expanded["tilt"],
          refineSagitta: expanded["refineSagitta"] as number | undefined,
        }),
      );
    },
  };

  return { schema, builder };
}
