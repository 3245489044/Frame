/**
 * 内容道具：skullCap（贴颅骨的发盖）。
 *
 * `radii` 是半轴而不是直径；`ripple.cycles` 在这里等于「一圈几道发绺」——
 * `skullCapGeometry` 的 uv.x 是方位角，褶皱天然沿身体纵向走。
 *
 * 发量按方向分开给（`volumeTop/volumeSide/volumeBack`）：只有一个 `volume` 时，
 * 想加侧厚只能整体放大，于是发盖同时变成僧帽——这是「发盖读作僧帽」的机制原因。
 * 顶束（`crest`）独立成件并与发盖合并，仍是**一个 kind 一个网格**。
 */

import type { PropBuilder } from "scene-framework-three";
import { bakeSkullCap } from "../../bake/adapter.js";
import type { CrestOptions, SkullCapSweepPartOptions } from "../../bake/shape/cap.js";
import { readNumber, readRipple, readSize, readWarp } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

/** `sweepPart`：一绺外扩（分缝两侧更厚）。 */
function readSweepPart(params: Readonly<Record<string, unknown>>): SkullCapSweepPartOptions | undefined {
  const value = params["sweepPart"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new Error(`sweepPart 必须是 {deg,amp,sigmaDeg} 对象，实际: ${String(value)}`);
  }
  const record = value as Record<string, unknown>;
  const deg = Number(record["deg"] ?? 0);
  const amp = Number(record["amp"] ?? 0);
  const sigmaDeg = record["sigmaDeg"] === undefined ? 22 : Number(record["sigmaDeg"]);
  if (!Number.isFinite(deg) || deg < -180 || deg > 180) throw new Error(`sweepPart.deg 必须在 −180..180，实际: ${deg}`);
  if (!Number.isFinite(amp) || amp < 0 || amp > 0.3) throw new Error(`sweepPart.amp 必须在 0..0.3，实际: ${amp}`);
  if (!Number.isFinite(sigmaDeg) || sigmaDeg < 4 || sigmaDeg > 90) {
    throw new Error(`sweepPart.sigmaDeg 必须在 4..90，实际: ${sigmaDeg}`);
  }
  return { deg, amp, sigmaDeg };
}

/** `crest`：颅顶发束（长度/根部半径/倾角）。 */
function readCrest(
  params: Readonly<Record<string, unknown>>,
): (Omit<CrestOptions, "base"> & { base?: readonly [number, number, number] }) | undefined {
  const value = params["crest"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new Error(`crest 必须是 {height,radius,tiltDeg,bow} 对象，实际: ${String(value)}`);
  }
  const record = value as Record<string, unknown>;
  const height = Number(record["height"]);
  const radius = Number(record["radius"]);
  const tiltDeg = record["tiltDeg"] === undefined ? 0 : Number(record["tiltDeg"]);
  const bow = record["bow"] === undefined ? 0 : Number(record["bow"]);
  if (!Number.isFinite(height) || height <= 0 || height > 0.4) throw new Error(`crest.height 必须在 (0,0.4]，实际: ${height}`);
  if (!Number.isFinite(radius) || radius <= 0 || radius > 0.15) throw new Error(`crest.radius 必须在 (0,0.15]，实际: ${radius}`);
  if (!Number.isFinite(tiltDeg) || tiltDeg < -80 || tiltDeg > 80) throw new Error(`crest.tiltDeg 必须在 −80..80`);
  if (!Number.isFinite(bow) || bow < -0.2 || bow > 0.2) throw new Error(`crest.bow 必须在 −0.2..0.2`);
  const base = record["base"];
  if (base !== undefined) {
    if (!Array.isArray(base) || base.length !== 3) throw new Error("crest.base 必须是 [x,y,z]");
  }
  return {
    height,
    radius,
    tiltDeg,
    bow,
    ...(Array.isArray(base) ? { base: [Number(base[0]), Number(base[1]), Number(base[2])] as const } : {}),
  };
}

export function createSkullCapProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "skullCap",
    params: [
      { name: "radii", type: "[rx,ry,rz]", default: "[0.08,0.11,0.09]", note: "颅骨半轴（米）：不是直径，不要和 ellipsoid 的 size 混用" },
      { name: "front", type: "number", default: "62", note: "前额方向的极角（度）：越小越露额头" },
      { name: "back", type: "number", default: "132", note: "后脑方向的极角（度）：越大越披到颈后" },
      { name: "segments", type: "number", default: "32", note: "方位分段 8–128" },
      { name: "rings", type: "number", default: "14", note: "纵向分段 2–96" },
      { name: "volume", type: "number", default: "0", note: "均匀发量：三轴一起放大 1+volume" },
      { name: "volumeTop", type: "number", default: "0", note: "只加颅顶高度（竖直方向）" },
      { name: "volumeSide", type: "number", default: "0", note: "只加两侧厚度（左右方向）：决定头型宽窄" },
      { name: "volumeBack", type: "number", default: "0", note: "只加后脑体积（前后方向）" },
      { name: "sidePart", type: "number", default: "0", note: "侧分角（度）−30–30：发际线在 +X 侧压低，形成斜向分线" },
      { name: "sweepPart", type: "{deg,amp,sigmaDeg}", default: "关", note: "一绺外扩：分缝方位角及额外厚度（把贴头皮改成有分缝）" },
      { name: "crest", type: "{height,radius,tiltDeg,bow}", default: "关", note: "颅顶发束：长度/根半径/倾角，独立成件后与发盖合并" },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形：沿轴的半径函数（发盖任一侧收窄/拉长）" },
      { name: "thickness", type: "number", default: "0.012", note: "壳厚（米）：只加底口唇边" },
      { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线位移；cycles 在这里等于「一圈几道发绺」" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const radii = readSize(params, "radii", [0.08, 0.11, 0.09]);
      const front = readNumber(params, "front", 62, 10, 170);
      const back = readNumber(params, "back", 132, 12, 178);
      const segments = Math.round(readNumber(params, "segments", 32, 8, 128));
      const rings = Math.round(readNumber(params, "rings", 14, 2, 96));
      emit(ctx, "skullCap", params, object, () =>
        bakeSkullCap({
          radii: [radii[0], radii[1], radii[2]],
          front,
          back,
          segments,
          rings,
          volume: readNumber(params, "volume", 0, -0.2, 0.4),
          volumeTop: readNumber(params, "volumeTop", 0, -0.2, 0.4),
          volumeSide: readNumber(params, "volumeSide", 0, -0.2, 0.4),
          volumeBack: readNumber(params, "volumeBack", 0, -0.2, 0.4),
          sidePart: readNumber(params, "sidePart", 0, -30, 30),
          sweepPart: readSweepPart(params),
          crest: readCrest(params),
          warp: readWarp(params),
          ripple: readRipple(params),
          thickness: readNumber(params, "thickness", 0.012, 0, 0.2),
        }),
      );
    },
  };

  return { schema, builder };
}
