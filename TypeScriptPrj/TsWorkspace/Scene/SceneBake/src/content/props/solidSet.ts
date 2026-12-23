/**
 * 内容道具：solidSet（多实体 + 材质桶）。
 *
 * 一个节点 = 一组放样实体；按 `bucket` 合并成 N 个 Mesh，实例矩阵只有一份。
 * 这是枪模那套写法的库里版本：枪是 4 桶 6 Mesh，这里是"1 节点 → N 桶"。
 *
 * 与其余 kind 的差别只有一个：几何不是一份，而是**按桶各一份**，
 * 所以走 `PropEmitGroup`（分桶发射），几何缓存键里带 bucketId。
 *
 * 参数（全部可 JSON 往返）：
 * ```json
 * { "buckets": [{ "id": "paint", "material": "m_paint", "color": [0.16,0.36,0.30], "wear": 0.6 }],
 *   "parts": [{ "bucket": "paint", "op": "extrude", "z": [0.06, 2.51],
 *               "profile": { "preset": "corrugation", "length": 5.92, "period": 0.3,
 *                            "wave": 0.048, "thick": 0.02 },
 *               "pos": [0, 1.295, 1.2] }],
 *   "ao": { "voxel": 0.03, "distance": 0.35, "strength": 0.45 } }
 * ```
 */

import * as THREE from "three";
import type { PropBuilder } from "scene-framework-three";
import {
  applyGeometryMask,
  applyGrainAxis,
  applySurfaceVariant,
  bakeContactAO,
  ensurePlanarUv,
  extrudeZ,
  loftSolid,
  mergeSolids,
  paintGeometry,
  rectProfile,
  revolveZ,
  roundedCylinderZ,
  weldSolid,
  type GrainAxisSpec,
  type P2,
  type SurfacePaint,
  type V3,
} from "scene-framework-three";
import { SceneBakeError } from "../../errors.js";
import { bakeBox } from "../../bake/adapter.js";
import { applyOpsDecl, readOps, type RowOpsDecl } from "../../bake/ops/ops.js";
import { resolveProfile } from "../solid/profiles.js";
import type { PropBuilderEntry, PropEmitGroup, PropParamSchema } from "./shared.js";

type OpName = "extrude" | "loft" | "revolve" | "cyl" | "box";

interface BucketSpec {
  readonly id: string;
  readonly material: string;
  /** null = 只要几何（保留原 kind 的 UV 与顶点分布），AO 由 `bakeContactAO` 垫白后压暗。 */
  readonly paint: SurfacePaint | null;
}

interface PartSpec {
  readonly bucket: string;
  readonly op: OpName;
  readonly params: Readonly<Record<string, unknown>>;
  readonly pos: readonly [number, number, number];
  readonly rot: readonly [number, number, number];
  /** 沿单一轴向的等距阵列：横梁、栏杆、螺栓一排都是它。 */
  readonly repeat: { readonly axis: 0 | 1 | 2; readonly count: number; readonly step: number } | null;
  /**
   * 零件级通用算子栈（P2-0b，`parts[i].ops`）：几何建成并定位之后、AO / 按桶合并之前按件施加。
   * 与节点级 `params.ops` 同一真源（`readOps`）与同一后处理链（`applyOpsDecl`）；
   * 顺序固定为「先零件级、后节点级」。只作用于本零件（repeat 的每一份拷贝各自一份）。
   */
  readonly ops: RowOpsDecl | null;
}

interface SolidSetSpec {
  readonly buckets: readonly BucketSpec[];
  readonly parts: readonly PartSpec[];
  readonly crease: number;
  readonly ao: { voxel?: number; distance?: number; strength: number };
}

const OPS: readonly OpName[] = ["extrude", "loft", "revolve", "cyl", "box"];

const AXES: Record<string, 0 | 1 | 2> = { x: 0, y: 1, z: 2 };

function readRepeat(
  value: unknown,
  key: string,
): { readonly axis: 0 | 1 | 2; readonly count: number; readonly step: number } | null {
  if (value === undefined || value === null) return null;
  if (typeof value !== "object") invalid(key, "需要对象 {axis, count, step}");
  const repeat = value as Record<string, unknown>;
  const axisName = repeat["axis"];
  if (typeof axisName !== "string" || !(axisName in AXES)) {
    invalid(key, `axis 只能是 x / y / z，实际: ${String(axisName)}`);
  }
  return {
    axis: AXES[axisName] as 0 | 1 | 2,
    count: Math.round(readNumber(repeat, "count", 2, 1, 64)),
    step: readNumber(repeat, "step", 0.1, -50, 50),
  };
}

function invalid(key: string, message: string, detail: Record<string, unknown> = {}): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, { key, ...detail });
}

function readNumber(
  source: Readonly<Record<string, unknown>>,
  key: string,
  fallback: number,
  min: number,
  max: number,
): number {
  const value = source[key];
  if (value === undefined) return fallback;
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    invalid(key, `必须是 ${min}..${max} 的数字，实际: ${String(value)}`, { value });
  }
  return value;
}

function readTriple(
  source: Readonly<Record<string, unknown>>,
  key: string,
  fallback: readonly [number, number, number],
): [number, number, number] {
  const value = source[key];
  if (value === undefined) return [fallback[0], fallback[1], fallback[2]];
  if (!Array.isArray(value) || value.length !== 3
    || value.some((item) => typeof item !== "number" || !Number.isFinite(item))) {
    invalid(key, "必须是三个数字", { value });
  }
  return [value[0] as number, value[1] as number, value[2] as number];
}

function readPair(
  source: Readonly<Record<string, unknown>>,
  key: string,
  fallback: readonly [number, number],
): [number, number] {
  const value = source[key];
  if (value === undefined) return [fallback[0], fallback[1]];
  if (!Array.isArray(value) || value.length !== 2
    || value.some((item) => typeof item !== "number" || !Number.isFinite(item))) {
    invalid(key, "必须是两个数字", { value });
  }
  return [value[0] as number, value[1] as number];
}

function readColor(value: unknown, key: string): number | readonly [number, number, number] {
  if (typeof value === "number") return value;
  if (Array.isArray(value) && value.length === 3
    && value.every((item) => typeof item === "number" && Number.isFinite(item))) {
    return [value[0] as number, value[1] as number, value[2] as number];
  }
  invalid(key, "需要十六进制数或 [r,g,b] 三元组", { value });
}

function parseSpec(params: Readonly<Record<string, unknown>>): SolidSetSpec {
  const rawBuckets = params["buckets"];
  if (!Array.isArray(rawBuckets) || rawBuckets.length === 0) invalid("buckets", "至少要一个材质桶");

  const buckets: BucketSpec[] = [];
  for (const [index, raw] of rawBuckets.entries()) {
    if (!raw || typeof raw !== "object") invalid(`buckets[${index}]`, "必须是对象");
    const bucket = raw as Record<string, unknown>;
    const id = bucket["id"];
    const material = bucket["material"];
    if (typeof id !== "string" || id.length === 0) invalid(`buckets[${index}].id`, "缺 id");
    if (typeof material !== "string" || material.length === 0) {
      invalid(`buckets[${index}].material`, "缺材质 id");
    }
    if (buckets.some((item) => item.id === id)) invalid(`buckets[${index}].id`, `桶 id 重复: ${id}`);
    buckets.push({
      id,
      material,
      paint: bucket["color"] === null || bucket["color"] === undefined
        ? null
        : {
            color: readColor(bucket["color"], `buckets[${index}].color`),
            wear: readNumber(bucket, "wear", 0, 0, 1),
            bare: readNumber(bucket, "bare", 0, 0, 1),
            zone: readNumber(bucket, "zone", 0, 0, 8),
            ao: readNumber(bucket, "ao", 1, 0, 1),
          },
    });
  }

  const rawParts = params["parts"];
  if (!Array.isArray(rawParts) || rawParts.length === 0) invalid("parts", "至少要一个零件");

  const parts: PartSpec[] = [];
  for (const [index, raw] of rawParts.entries()) {
    if (!raw || typeof raw !== "object") invalid(`parts[${index}]`, "必须是对象");
    const part = raw as Record<string, unknown>;
    const bucket = part["bucket"] ?? buckets[0]!.id;
    if (typeof bucket !== "string" || !buckets.some((item) => item.id === bucket)) {
      invalid(`parts[${index}].bucket`, `未登记的桶: ${String(bucket)}`);
    }
    const op = part["op"];
    if (typeof op !== "string" || !OPS.includes(op as OpName)) {
      invalid(`parts[${index}].op`, `只支持 ${OPS.join(" / ")}，实际: ${String(op)}`);
    }
    parts.push({
      bucket,
      op: op as OpName,
      params: part,
      pos: readTriple(part, "pos", [0, 0, 0]),
      rot: readTriple(part, "rot", [0, 0, 0]),
      repeat: readRepeat(part["repeat"], `parts[${index}].repeat`),
      ops: readOps(part, `parts[${index}].ops`) ?? null,
    });
  }

  const aoRaw = (params["ao"] ?? {}) as Record<string, unknown>;
  return {
    buckets,
    parts,
    crease: readNumber(params, "crease", 50, 0, 180),
    ao: {
      voxel: aoRaw["voxel"] === undefined ? undefined : readNumber(aoRaw, "voxel", 0.02, 0.0005, 0.2),
      distance: aoRaw["distance"] === undefined ? undefined : readNumber(aoRaw, "distance", 0.1, 0.001, 3),
      strength: readNumber(aoRaw, "strength", 0.45, 0, 1),
    },
  };
}

function buildPartGeometry(
  part: PartSpec,
  paint: SurfacePaint | null,
  crease: number,
  copyIndex = 0,
  nodeOps: RowOpsDecl | undefined = undefined,
): THREE.BufferGeometry {
  const p = part.params;
  // 零件级 + 节点级 ops（P2-0b）：solidSet 的节点级 ops 也**逐零件**施加（顺序：parts[i].ops → params.ops），
  // 在 AO 与按桶合并之前。原因：节点级若等到桶合并之后再做，贴合叠放的多壳会被位置焊成非流形
  // （299 件建筑实测 42 件被拒）；壳的边界由构造（零件）给出，不由细分内核猜。
  // 算子作用于**未涂装**几何，涂装放到算子之后——subdiv 输出只带 position/normal/uv，先涂装会丢 color / aSurf。
  const partOps = part.ops ?? undefined;
  // 生成式算子 sweep（P2-0c / G3）：以「截面 × 路径」取代本零件几何。
  // 节点级 sweep 会把每个零件都替换成同一条扫掠体（逐零件施加）→ 只允许写在 parts[i].ops，读入期显式拒绝。
  if (nodeOps?.sweep) {
    throw new SceneBakeError(
      "ops/param-invalid",
      "solidSet: ops.sweep 是生成式算子，只能写在 parts[i].ops（零件级）；节点级 sweep 会把每个零件替换成同一扫掠体",
      {},
    );
  }
  const hasOps = partOps !== undefined || nodeOps !== undefined;
  const painted = hasOps ? undefined : paint ?? undefined;

  let geometry: THREE.BufferGeometry;
  if (partOps?.sweep) {
    // sweep 生成式：不再构建 op 对应基面（op / 尺寸槽位仅占位），先扫掠出几何，定位后照常走剩余算子（subdiv / 涂装）。
    geometry = applyOpsDecl(new THREE.BufferGeometry(), { sweep: partOps.sweep });
  } else {
    switch (part.op) {
    case "extrude": {
      const resolved = resolveProfile(p["profile"], "parts.profile");
      const rawHoles = p["holes"];
      const holes: P2[][] = [...(resolved.holes ?? [])];
      if (rawHoles !== undefined) {
        if (!Array.isArray(rawHoles)) invalid("parts.holes", "需要孔环数组");
        for (const rawHole of rawHoles) holes.push(resolveProfile(rawHole, "parts.holes").profile);
      }
      const z = readPair(p, "z", [0, 0.1]);
      if (z[1] <= z[0]) invalid("parts.z", `z1 必须大于 z0（${z[0]} → ${z[1]}）`);
      geometry = extrudeZ(resolved.profile, z[0], z[1], {
        holes,
        bevel: readNumber(p, "bevel", 0, 0, 0.2),
        bevelSegments: Math.round(readNumber(p, "bevelSegments", 2, 1, 8)),
        curveSegments: Math.round(readNumber(p, "curveSegments", 6, 1, 24)),
        paint: painted,
        crease,
      });
      break;
    }
    case "loft": {
      const rawSections = p["sections"];
      if (!Array.isArray(rawSections) || rawSections.length < 2) {
        invalid("parts.sections", "至少两个截面");
      }
      const sections = rawSections.map((ring, index) => {
        if (!Array.isArray(ring) || ring.length < 3) invalid(`parts.sections[${index}]`, "截面至少三点");
        return ring.map((point) => {
          if (!Array.isArray(point) || point.length !== 3
            || point.some((item) => typeof item !== "number")) {
            invalid(`parts.sections[${index}]`, "点必须是 [x,y,z]");
          }
          return [point[0] as number, point[1] as number, point[2] as number] as V3;
        });
      });
      geometry = loftSolid(sections, { paint: painted, crease, caps: [true, true] });
      break;
    }
    case "revolve": {
      const resolved = resolveProfile(p["profile"], "parts.profile");
      const segs = Math.round(readNumber(p, "segs", 16, 3, 64));
      geometry = revolveZ(resolved.profile, segs, { paint: painted, crease });
      break;
    }
    case "cyl": {
      const radius = readNumber(p, "radius", 0.05, 1e-3, 5);
      const length = readNumber(p, "length", 0.2, 1e-3, 20);
      const segs = Math.round(readNumber(p, "segs", 12, 3, 64));
      geometry = roundedCylinderZ(radius, length, segs, { paint: painted, crease });
      break;
    }
    case "box": {
      // 与 crate/wall 同一套圆角盒（bakeBox）：迁移改写时几何必须逐顶点对得上，
      // 否则「只加 AO」的升级会顺带改掉剪影。
      const size = readTriple(p, "size", [0.1, 0.1, 0.1]);
      const radius = readNumber(p, "radius", 0, 0, Math.min(...size) / 2);
      const segments = Math.round(readNumber(p, "segments", 2, 1, 8));
      geometry = bakeBox("crate", {
        width: size[0],
        height: size[1],
        depth: size[2],
        radius,
        segments,
        bulge: typeof p["bulge"] === "number" ? (p["bulge"] as number) : 0,
      });
      if (painted) geometry = paintGeometry(geometry, { ...painted, crease });
      break;
    }
    default:
      invalid("parts.op", `未实现的算子: ${part.op}`);
  }
  }

  if (part.rot[0] !== 0 || part.rot[1] !== 0 || part.rot[2] !== 0) {
    if (part.rot[0] !== 0) geometry.rotateX(part.rot[0]);
    if (part.rot[1] !== 0) geometry.rotateY(part.rot[1]);
    if (part.rot[2] !== 0) geometry.rotateZ(part.rot[2]);
  }
  if (part.pos[0] !== 0 || part.pos[1] !== 0 || part.pos[2] !== 0 || copyIndex !== 0) {
    const shift = part.repeat ? part.repeat.step * copyIndex : 0;
    const x = part.pos[0] + (part.repeat?.axis === 0 ? shift : 0);
    const y = part.pos[1] + (part.repeat?.axis === 1 ? shift : 0);
    const z = part.pos[2] + (part.repeat?.axis === 2 ? shift : 0);
    geometry.translate(x, y, z);
  }
  if (hasOps) {
    // sweep 是生成式算子，已在建面时施加（取代基底几何）；这里只补 partOps 剩下的后处理算子（subdiv），
    // 位置与基面零件一致：rot / translate 之后再施加。
    const remaining = partOps?.sweep
      ? (partOps.subdiv ? { subdiv: partOps.subdiv } : undefined)
      : partOps;
    geometry = applyOpsDecl(geometry, remaining);
    geometry = applyOpsDecl(geometry, nodeOps);
    if (paint) geometry = paintGeometry(geometry, { ...paint, crease });
  }
  return geometry;
}

interface VariationSurfaceSpec {
  readonly scope?: string;
  readonly phaseJitter?: number;
  readonly flip?: boolean;
  readonly variants?: number;
  readonly toneJitter?: number;
  readonly roughJitter?: number;
}

export function createSolidSetProp(emitGroup: PropEmitGroup): PropBuilderEntry {
  const schema: PropParamSchema = {
    kind: "solidSet",
    params: [
      { name: "buckets", type: "object[]", default: "必填", note: "材质桶：{id, material, color, wear, bare, zone, ao}" },
      { name: "parts", type: "object[]", default: "必填", note: "实体：{bucket, op, profile/sections, z, pos, rot, ops}；parts[i].ops 可含 sweep（{path, profile:\"rect\"|点列, width?, height?, holes?, scale?, twist?}，生成式取代基面）与 subdiv" },
      { name: "crease", type: "number", default: "50", note: "折痕角（度）" },
      { name: "ao", type: "object", default: "{strength:0.45}", note: "接触 AO：{voxel, distance, strength}" },
    ],
  };

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const spec = parseSpec(params);
      // 节点级 ops：已由 plan 期 paramAudit 校验过；这里读一次，逐零件施加（见 buildPartGeometry）。
      const nodeOps = readOps(params);

      // 惰性 + 记忆：同一份参数在一批里被多次引用时只建一次几何。
      let built: Map<string, THREE.BufferGeometry> | null = null;
      const geometries = (): ReadonlyMap<string, THREE.BufferGeometry> => {
        if (built) return built;

        // 纹向投影（P0-a）：仅当桶材质 surface.projection.mode === "grain" 时给零件写 `aGrain`
        // 顶点属性（轴码, 符号）；world 空间的 grain 由运行期按世界 +Y 生长，不写轴码。
        const grainBuckets = new Map<string, GrainAxisSpec>();
        const maskBuckets = new Set<string>();
        const variationBuckets = new Map<string, VariationSurfaceSpec>();
        for (const bucket of spec.buckets) {
          const surface = (ctx.materials.require(bucket.material).userData as {
            surface?: {
              projection?: { mode?: string; space?: string; grainAxis?: GrainAxisSpec };
              mask?: boolean;
              variation?: VariationSurfaceSpec;
            };
          }).surface;
          const projection = surface?.projection;
          if (projection?.mode === "grain" && (projection.space ?? "object") === "object") {
            grainBuckets.set(bucket.id, projection.grainAxis ?? "auto");
          }
          if (surface?.mask === true) maskBuckets.add(bucket.id);
          if (surface?.variation) variationBuckets.set(bucket.id, surface.variation);
        }

        const byBucket = new Map<string, THREE.BufferGeometry[]>();
        const every: THREE.BufferGeometry[] = [];
        for (let partIndex = 0; partIndex < spec.parts.length; partIndex++) {
          const part = spec.parts[partIndex]!;
          const bucketDef = spec.buckets.find((bucket) => bucket.id === part.bucket)!;
          const paint = bucketDef.paint;
          const copies = part.repeat?.count ?? 1;
          for (let copy = 0; copy < copies; copy++) {
            const geometry = buildPartGeometry(part, paint, spec.crease, copy, nodeOps);
            const grainAxis = grainBuckets.get(part.bucket);
            if (grainAxis !== undefined) applyGrainAxis(geometry, grainAxis);
            // 几何遮罩（P2-G）：仅声明 surface.mask 的桶写 aGMask；每件独立算（棱角/阴角在零件自身）。
            if (maskBuckets.has(part.bucket)) applyGeometryMask(geometry);
            // 外观随机（appearance-v1）：仅声明 surface.variation 的桶写 aSVAR；
            // 身份 = 材质 + 桶 + 零件序号 + 复制序号（稳定，与遍历/批次顺序无关）。
            const variation = variationBuckets.get(part.bucket);
            if (variation) {
              applySurfaceVariant(geometry, {
                identity: ["prop-part", bucketDef.material, part.bucket, partIndex, copy],
                variants: variation.variants ?? 1,
                phaseJitter: variation.phaseJitter ?? 0.5,
                flip: variation.flip === true,
              });
            }
            every.push(geometry);
            const list = byBucket.get(part.bucket) ?? [];
            list.push(geometry);
            byBucket.set(part.bucket, list);
          }
        }

        // 接触 AO 必须**跨桶一起算**：机匣与护木分属两个桶，缝还得是它们之间的缝。
        const bounds = new THREE.Box3();
        for (const geometry of every) {
          geometry.computeBoundingBox();
          if (geometry.boundingBox) bounds.union(geometry.boundingBox);
        }
        const span = Math.max(
          bounds.max.x - bounds.min.x,
          bounds.max.y - bounds.min.y,
          bounds.max.z - bounds.min.z,
        );
        bakeContactAO(every, {
          voxel: spec.ao.voxel ?? Math.min(0.05, Math.max(0.004, span / 200)),
          distance: spec.ao.distance ?? Math.min(0.4, Math.max(0.02, span * 0.05)),
          strength: spec.ao.strength,
        });

        built = new Map<string, THREE.BufferGeometry>();
        // 合并只留 position/normal/color/aSurf，uv 会被丢掉；桶内是整块几何，
        // 合完再补一次平面投影比逐件合 uv 更省也更连贯。
        // 再焊接出索引：放样面是逐三角形产点，不焊一个三角就是三个顶点，
        // 顶点数（以及 GLB 字节）会到 3 倍。
        for (const [bucketId, list] of byBucket) {
          const merged = mergeSolids(list);
          ensurePlanarUv(merged);
          built.set(bucketId, weldSolid(merged));
        }
        return built;
      };

      // 只登记"真正有零件"的桶，空桶不进批次。
      const active = spec.buckets.filter((bucket) => spec.parts.some((part) => part.bucket === bucket.id));
      emitGroup(ctx, "solidSet", params, object, {
        buckets: active.map((bucket) => ({ id: bucket.id, material: bucket.material })),
        geometries,
        opsApplied: true,
      });
    },
  };

  return { schema, builder };
}
