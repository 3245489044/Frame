/**
 * 内容道具：paramGrid（参数域网格）。
 *
 * 与前三族的分工：
 * - `sweep` / `lathe`：回转体，顶点锁在「站 × 列」上，没有孔；
 * - `quadTopology` / `patchLayout`：局部环带与四边片，边界自由但只保证 C0；
 * - `paramGrid`：**整张覆盖型曲面**。拓扑铺在平的 (u,v) 域，形状由 `map` 给。
 *
 * `map` 只有一种写法：`profile` —— 一张截面站表。这份站表和放样族吃的是同一份数据，
 * 所以「脸的形状」和「头的形状」不会各写一遍公式然后互相漂。
 *
 * 孔在域里留：矩形边界**径向**投到内切椭圆，再收到内孔（椭圆 / 杏仁），
 * 沿途按 smoothstep 推深度。径向是一一对应且单调的，所以角上不会拽出帐篷脊。
 */

import type { PropBuilder } from "scene-framework-three";
import { applyShapePost } from "../../bake/post/post.js";
import {
  buildParamGrid,
  composeFieldMap,
  createNetMap,
  createProfileMap,
  type FieldBump,
  type NetStation,
  type ParamFieldSpec,
  type ParamGridSpec,
  type ParamHoleSpec,
  type ParamMap,
  type ParamPoint,
  type ProfileStation,
} from "../../bake/shape/paramGrid/paramGrid.js";
import { readNumber, readWarp } from "../../bake/params/readers/index.js";
import { createTableMap, type CurveTable, type SectionSpec, type TableMapSpec } from "../../bake/shape/paramGrid/mapFormulas.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

function readTriple(value: unknown, label: string, size: 2 | 3): number[] {
  if (!Array.isArray(value) || value.length < size) {
    throw new Error(`paramGrid: ${label} 必须是 ${size} 个数`);
  }
  const out: number[] = [];
  for (let i = 0; i < size; i++) {
    const item = value[i];
    if (typeof item !== "number" || !Number.isFinite(item)) {
      throw new Error(`paramGrid: ${label} 第 ${i} 个分量不是有限数`);
    }
    out.push(item);
  }
  return out;
}

function readStation(raw: unknown, index: number): ProfileStation {
  if (typeof raw !== "object" || raw === null) throw new Error(`paramGrid: map.stations[${index}] 不是对象`);
  const row = raw as Record<string, unknown>;
  const t = row["t"];
  if (typeof t !== "number" || !Number.isFinite(t)) {
    throw new Error(`paramGrid: map.stations[${index}].t 不是有限数`);
  }
  const center = readTriple(row["center"], `map.stations[${index}].center`, 3);
  const radii = readTriple(row["radii"], `map.stations[${index}].radii`, 2);
  const power = typeof row["power"] === "number" ? row["power"] : undefined;
  const flat = typeof row["flat"] === "number" && Number.isFinite(row["flat"]) ? row["flat"] : undefined;
  return {
    t,
    center: [center[0]!, center[1]!, center[2]!],
    radii: [radii[0]!, radii[1]!],
    power,
    flat,
  };
}

function readHole(raw: unknown, index: number): ParamHoleSpec {
  if (typeof raw !== "object" || raw === null) throw new Error(`paramGrid: holes[${index}] 不是对象`);
  const row = raw as Record<string, unknown>;
  const id = typeof row["id"] === "string" && row["id"].length > 0 ? row["id"] : `hole${index}`;
  const uRange = readTriple(row["uRange"], `holes[${index}].uRange`, 2);
  // 镜像孔可以不给 vRange：由 mirrorOf 指向的源孔在参数域里镜像出来（见 bake/paramGrid.ts）。
  const mirrorOf = typeof row["mirrorOf"] === "string" && row["mirrorOf"].length > 0 ? row["mirrorOf"] : undefined;
  const vRange = row["vRange"] !== undefined || mirrorOf === undefined
    ? readTriple(row["vRange"], `holes[${index}].vRange`, 2)
    : ([0, 0] as const);
  const shape = row["shape"] === "almond" ? "almond" : "ellipse";
  const innerScale = row["innerScale"] !== undefined
    ? (readTriple(row["innerScale"], `holes[${index}].innerScale`, 2) as [number, number])
    : undefined;
  const taper = typeof row["taper"] === "number" ? row["taper"] : undefined;
  const rings = typeof row["rings"] === "number" ? row["rings"] : undefined;
  let depth: number | readonly [number, number] | undefined;
  if (typeof row["depth"] === "number") depth = row["depth"];
  else if (Array.isArray(row["depth"]) && row["depth"].length === 2) {
    const pair = row["depth"] as unknown[];
    if (typeof pair[0] === "number" && typeof pair[1] === "number") depth = [pair[0], pair[1]];
  }
  return {
    id,
    uRange: [uRange[0]!, uRange[1]!],
    vRange: [vRange[0]!, vRange[1]!],
    mirrorOf,
    shape,
    innerScale,
    taper,
    rings,
    depth,
  };
}

function readNetStation(raw: unknown, index: number): NetStation {
  if (typeof raw !== "object" || raw === null) throw new Error(`paramGrid: map.stations[${index}] 不是对象`);
  const row = raw as Record<string, unknown>;
  const t = row["t"];
  if (typeof t !== "number" || !Number.isFinite(t)) {
    throw new Error(`paramGrid: map.stations[${index}].t 不是有限数`);
  }
  const rawPoints = row["points"];
  if (!Array.isArray(rawPoints) || rawPoints.length < 3) {
    throw new Error(`paramGrid: map.stations[${index}].points 至少 3 个控制点`);
  }
  const points = rawPoints.map((p, j) => {
    const triple = readTriple(p, `map.stations[${index}].points[${j}]`, 3);
    return [triple[0]!, triple[1]!, triple[2]!] as ParamPoint;
  });
  return { t, points };
}

function readBump(raw: unknown, index: number): FieldBump {
  if (typeof raw !== "object" || raw === null) throw new Error(`paramGrid: field.bumps[${index}] 不是对象`);
  const row = raw as Record<string, unknown>;
  const num = (key: string, label: string): number => {
    const value = row[key];
    if (typeof value !== "number" || !Number.isFinite(value)) {
      throw new Error(`paramGrid: field.bumps[${index}].${label} 不是有限数`);
    }
    return value;
  };
  const radius = readTriple(row["radius"], `field.bumps[${index}].radius`, 2);
  const id = typeof row["id"] === "string" && row["id"].length > 0 ? row["id"] : undefined;
  const angle = typeof row["angle"] === "number" && Number.isFinite(row["angle"]) ? row["angle"] : undefined;
  const falloff = typeof row["falloff"] === "number" && Number.isFinite(row["falloff"]) ? row["falloff"] : undefined;
  const mirror = row["mirror"] === true ? true : undefined;
  return {
    id,
    u: num("u", "u"),
    v: num("v", "v"),
    radius: [Math.abs(radius[0]!), Math.abs(radius[1]!)],
    height: num("height", "height"),
    angle,
    falloff,
    mirror,
  };
}

function readCurveTable(raw: unknown, label: string): CurveTable {
  if (!Array.isArray(raw) || raw.length < 1) {
    throw new Error(`paramGrid: ${label} 必须是 [[自变量, 值], ...]`);
  }
  return raw.map((row, index) => {
    if (!Array.isArray(row) || row.length < 2) {
      throw new Error(`paramGrid: ${label}[${index}] 必须是两个数`);
    }
    const x = row[0];
    const y = row[1];
    if (typeof x !== "number" || typeof y !== "number" || !Number.isFinite(x) || !Number.isFinite(y)) {
      throw new Error(`paramGrid: ${label}[${index}] 分量必须是有限数`);
    }
    return [x, y] as const;
  });
}

/**
 * `map.type:"table"` 的读取：截面公式 + 三条调制曲线 + 特征带。
 *
 * 与 `net` 的分工：net 是「人给的点阵快照」，table 是「公式 + 参数」。
 * 同一个形状两种写法都合法，但 table 才能随密度/风格变化重算——族里没有第二处「收口」。
 */
function readTableMap(row: Record<string, unknown>): TableMapSpec {
  const rawSection = row["section"];
  if (typeof rawSection !== "object" || rawSection === null) {
    throw new Error("paramGrid: map.type=table 时需要 map.section");
  }
  const sectionRow = rawSection as Record<string, unknown>;
  const rawProfile = sectionRow["profile"];
  if (!Array.isArray(rawProfile) || rawProfile.length < 2) {
    throw new Error("paramGrid: section.profile 至少 2 站");
  }
  const profile = rawProfile.map((item, index) => {
    if (!Array.isArray(item) || item.length < 4) {
      throw new Error(`paramGrid: section.profile[${index}] 必须是 [y, cz, rx, rz]`);
    }
    return item.slice(0, 4).map((value, column) => {
      if (typeof value !== "number" || !Number.isFinite(value)) {
        throw new Error(`paramGrid: section.profile[${index}][${column}] 不是有限数`);
      }
      return value;
    });
  });
  const section: SectionSpec = {
    profile,
    profileSamples:
      typeof sectionRow["profileSamples"] === "number" ? sectionRow["profileSamples"] : undefined,
    power: sectionRow["power"] !== undefined ? readCurveTable(sectionRow["power"], "section.power") : undefined,
    harmonics: Array.isArray(sectionRow["harmonics"])
      ? (sectionRow["harmonics"] as unknown[]).map((item, index) => {
          const harm = item as Record<string, unknown>;
          const k = harm["k"];
          if (typeof k !== "number" || !Number.isFinite(k)) {
            throw new Error(`paramGrid: section.harmonics[${index}].k 不是有限数`);
          }
          return {
            k,
            phase: typeof harm["phase"] === "number" ? harm["phase"] : undefined,
            ampX:
              harm["ampX"] !== undefined
                ? readCurveTable(harm["ampX"], `section.harmonics[${index}].ampX`)
                : undefined,
            ampZ:
              harm["ampZ"] !== undefined
                ? readCurveTable(harm["ampZ"], `section.harmonics[${index}].ampZ`)
                : undefined,
          };
        })
      : undefined,
  };

  if (row["mid"] === undefined || row["spread"] === undefined) {
    throw new Error("paramGrid: map.type=table 时需要 map.mid 与 map.spread");
  }
  const features = Array.isArray(row["features"])
    ? (row["features"] as unknown[]).map((item, index) => {
        const feature = item as Record<string, unknown>;
        const phi = feature["phi"];
        const half = feature["half"];
        if (typeof phi !== "number" || typeof half !== "number" || !Number.isFinite(phi) || !Number.isFinite(half)) {
          throw new Error(`paramGrid: map.features[${index}] 需要 phi 与 half（度）`);
        }
        return { phi, half, profile: readCurveTable(feature["profile"], `map.features[${index}].profile`) };
      })
    : undefined;

  return {
    section,
    mid: readCurveTable(row["mid"], "map.mid"),
    spread: readCurveTable(row["spread"], "map.spread"),
    width: row["width"] !== undefined ? readCurveTable(row["width"], "map.width") : undefined,
    features,
  };
}

function readField(raw: unknown): ParamFieldSpec | undefined {
  if (raw === undefined) return undefined;
  if (typeof raw !== "object" || raw === null) throw new Error("paramGrid: field 必须是对象");
  const row = raw as Record<string, unknown>;
  const rawBumps = row["bumps"];
  if (!Array.isArray(rawBumps)) throw new Error("paramGrid: field.bumps 必须是数组");
  return { bumps: rawBumps.map(readBump) };
}

export function createParamGridProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "paramGrid",
    params: [
      {
        name: "map",
        type: "{type:'profile',stations:[{t,center,radii,power}]} | {type:'net',stations,vColumns} | {type:'table',section,mid,spread,width,features}",
        default: "必填",
        note: "参数域 → 三维的映射。profile：站表与 sweep 同源；net：控制点阵快照；table：截面公式 + 调制表（可随密度重算，脸/头这类整张皮用它）",
      },
      {
        name: "uLines",
        type: "number[]",
        default: "按 nu 等分",
        note: "归一化 u 线位置；孔边界会自动插入",
      },
      {
        name: "vLines",
        type: "number[]",
        default: "按 nv 等分",
        note: "归一化 v 线位置（0=+x，0.25=+z 正面）",
      },
      { name: "nu", type: "number", default: "24", note: "默认 u 向格子数" },
      { name: "nv", type: "number", default: "24", note: "默认 v 向格子数" },
      {
        name: "holes",
        type: "array<{id,uRange,vRange,mirrorOf,shape,innerScale,taper,rings,depth}>",
        default: "[]",
        note: "参数域里的孔。shape=almond 时眼角收尖；depth 沿法线反向推；mirrorOf=<id> 时 vRange 取源孔关于 v=0.5 的镜像（环向 x→−x）",
      },
      { name: "thickness", type: "number", default: "0", note: "背面外推厚度（米），0 = 单层皮" },
      {
        name: "field",
        type: "{bumps:[{id,u,v,radius:[ru,rv],height,angle,falloff,mirror}]}",
        default: "关",
        note: "域内形变：椭圆衰减位移，沿外法线。height 正凸负凹；mirror 自动左右对称",
      },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形（定型后施加）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const rawMap = params["map"];
      if (typeof rawMap !== "object" || rawMap === null) throw new Error("paramGrid: map 必填");
      const mapRow = rawMap as Record<string, unknown>;
      const mapType = mapRow["type"];
      if (mapType !== "profile" && mapType !== "net" && mapType !== "table") {
        throw new Error(`paramGrid: 不支持的 map.type "${String(mapType)}"（profile / net / table）`);
      }
      const rawStations = Array.isArray(mapRow["stations"]) ? (mapRow["stations"] as unknown[]) : undefined;
      if (mapType !== "table") {
        if (!rawStations || rawStations.length < 2) {
          throw new Error("paramGrid: map.stations 至少需要 2 个站");
        }
      }

      let baseMap: ParamMap;
      if (mapType === "table") {
        baseMap = createTableMap(readTableMap(mapRow));
      } else if (mapType === "net") {
        const rawColumns = mapRow["vColumns"];
        let vColumns: number[] | undefined;
        if (rawColumns !== undefined) {
          if (!Array.isArray(rawColumns)) throw new Error("paramGrid: map.vColumns 必须是数组");
          vColumns = rawColumns.map((item, i) => {
            if (typeof item !== "number" || !Number.isFinite(item)) {
              throw new Error(`paramGrid: map.vColumns[${i}] 不是有限数`);
            }
            return item;
          });
        }
        baseMap = createNetMap({ type: "net", stations: rawStations!.map(readNetStation), vColumns });
      } else {
        baseMap = createProfileMap({ type: "profile", stations: rawStations!.map(readStation) });
      }

      const readLines = (key: string): number[] | undefined => {
        const value = params[key];
        if (value === undefined) return undefined;
        if (!Array.isArray(value)) throw new Error(`paramGrid: ${key} 必须是数组`);
        return value.map((item, i) => {
          if (typeof item !== "number" || !Number.isFinite(item)) {
            throw new Error(`paramGrid: ${key}[${i}] 不是有限数`);
          }
          return item;
        });
      };

      const rawHoles = Array.isArray(params["holes"]) ? (params["holes"] as unknown[]) : [];
      const field = readField(params["field"]);

      const spec: ParamGridSpec = {
        map: field ? composeFieldMap(baseMap, field) : baseMap,
        uLines: readLines("uLines"),
        vLines: readLines("vLines"),
        nu: readNumber(params, "nu", 24, 2, 400),
        nv: readNumber(params, "nv", 24, 3, 400),
        holes: rawHoles.map(readHole),
      };
      const thickness = readNumber(params, "thickness", 0, 0, 0.2);

      emit(ctx, "paramGrid", params, object, () => {
        const built = buildParamGrid(spec);
        const posted = applyShapePost(built.geometry, {
          warp: readWarp(params),
          thickness,
        });
        posted.userData["paramGrid"] = {
          stats: built.stats,
          bumps: field?.bumps.length ?? 0,
          holes: rawHoles.map((hole) => {
            const row = hole as Record<string, unknown>;
            return String(row["id"] ?? "");
          }),
        };
        return posted;
      });
    },
  };

  return { schema, builder };
}
