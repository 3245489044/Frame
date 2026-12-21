/**
 * 内容道具：quadTopology（环带拓扑网格）。
 *
 * 与放样族的差别只有一句：**内环是真实的孔**。所以这个 kind 能做
 * 眼窝、口裂、鼻孔、耳廓这类「脸上开洞」的结构，而 sweep / lathe 只能
 * 把另一张面盖上去，交界必然留缝。
 *
 * 参数是拓扑声明的直译：`loops` 是一组闭环，`bands` 声明哪两条环之间铺网格。
 * 配色/材质照旧走 `material`；`warp` 与其它 kind 一样在定型后施加。
 */

import type { PropBuilder } from "scene-framework-three";
import { applyShapePost } from "../../bake/post/post.js";
import { buildTopoMesh, type LoopBandSpec, type TopoLoopSpec } from "../../bake/topology/topology.js";
import { readNumber } from "../../bake/params/readers/index.js";
import { readWarp } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

interface RawLoop {
  readonly id?: unknown;
  readonly center?: unknown;
  readonly radii?: unknown;
  readonly normal?: unknown;
  readonly up?: unknown;
  readonly count?: unknown;
  readonly phaseDeg?: unknown;
  readonly taper?: unknown;
}

interface RawBand {
  readonly outer?: unknown;
  readonly inner?: unknown;
  readonly rings?: unknown;
  /** 深度剖面的两个端点：`[起点, 峰值]`，单位米。峰值出现在 u=0.5。 */
  readonly depth?: unknown;
}

function readVec3(value: unknown, fallback: readonly [number, number, number]): readonly [number, number, number] {
  if (!Array.isArray(value) || value.length < 3) return fallback;
  const [a, b, c] = value as unknown[];
  if (typeof a !== "number" || typeof b !== "number" || typeof c !== "number") return fallback;
  return [a, b, c];
}

function readLoop(raw: RawLoop, index: number): TopoLoopSpec {
  const id = typeof raw.id === "string" && raw.id.length > 0 ? raw.id : `loop${index}`;
  const center = readVec3(raw.center, [0, 0, 0]);
  const normal = readVec3(raw.normal, [0, 0, 1]);
  const up = readVec3(raw.up, [0, 1, 0]);
  const count = typeof raw.count === "number" ? raw.count : 32;
  const phaseDeg = typeof raw.phaseDeg === "number" ? raw.phaseDeg : 0;
  const radiiRaw = Array.isArray(raw.radii) ? (raw.radii as unknown[]) : [];
  const radii = radiiRaw.filter((v): v is number => typeof v === "number");
  if (radii.length !== 2 && radii.length !== 3) {
    throw new Error(`quadTopology: 环 "${id}" 的 radii 必须是 [rx,ry] 或 [a,bUp,bDown]`);
  }
  if (radii.length === 3) {
    return {
      id,
      center,
      radii: [radii[0]!, radii[1]!, radii[2]!],
      normal,
      up,
      count,
      phaseDeg,
      taper: typeof raw.taper === "number" ? raw.taper : 0,
    };
  }
  return { id, center, radii: [radii[0]!, radii[1]!], normal, up, count, phaseDeg };
}

function readBand(raw: RawBand, index: number): LoopBandSpec {
  if (typeof raw.outer !== "string" || typeof raw.inner !== "string") {
    throw new Error(`quadTopology: bands[${index}] 缺 outer / inner 环名`);
  }
  const rings = typeof raw.rings === "number" ? raw.rings : 2;
  let depth: ((u: number) => number) | undefined;
  if (Array.isArray(raw.depth)) {
    const pair = raw.depth as unknown[];
    const start = typeof pair[0] === "number" ? pair[0] : 0;
    const peak = typeof pair[1] === "number" ? pair[1] : 0;
    // 半正弦剖面：u=0 与 u=1 时回到 start，u=0.5 处达到 peak。
    depth = (u: number) => start + (peak - start) * Math.sin(Math.PI * u);
  }
  return { outer: raw.outer, inner: raw.inner, rings, depth };
}

export function createQuadTopologyProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "quadTopology",
    params: [
      {
        name: "loops",
        type: "array<{id,center,radii,normal,up,count,phaseDeg,taper}>",
        default: "[]",
        note: "闭环表。radii 两元 = 椭圆，三元 = 杏仁（上下半弧不同半轴，眼角成尖）",
      },
      {
        name: "bands",
        type: "array<{outer,inner,rings,depth}>",
        default: "[]",
        note: "环带表。depth=[起点,峰值] 沿环带法线做半正弦剖面（眼窝取负值）",
      },
      { name: "thickness", type: "number", default: "0", note: "壳厚（米）0–0.2；0 = 单层" },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形（定型后施加）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const rawLoops = Array.isArray(params["loops"]) ? (params["loops"] as RawLoop[]) : [];
      const rawBands = Array.isArray(params["bands"]) ? (params["bands"] as RawBand[]) : [];
      if (rawLoops.length === 0) throw new Error("quadTopology: loops 不能为空");
      if (rawBands.length === 0) throw new Error("quadTopology: bands 不能为空");

      const loops = rawLoops.map(readLoop);
      const bands = rawBands.map(readBand);
      const thickness = readNumber(params, "thickness", 0, 0, 0.2);

      emit(ctx, "quadTopology", params, object, () => {
        const built = buildTopoMesh({ loops, bands });
        // 后处理链与其它 kind 共用一份顺序定义；环带自身没有 relief 基准脊线。
        const posted = applyShapePost(built.geometry, {
          warp: readWarp(params),
          thickness,
        });
        // 拓扑查询接口必须挂在**最终**几何上（applyShapePost 会新建 geometry，
        // userData 不继承——这一点和 surface 接口是同一个坑）。
        posted.userData["topology"] = {
          loops: Object.fromEntries([...built.loops].map(([key, value]) => [key, [...value]])),
          stats: built.stats,
        };
        return posted;
      });
    },
  };

  return { schema, builder };
}
