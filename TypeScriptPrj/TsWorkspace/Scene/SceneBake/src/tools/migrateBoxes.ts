/**
 * 迁移工具：把「纯盒装」紧凑配方改写成 `solidSet` 单节点配方（report / write 两档）。
 *
 * 为什么只收「纯盒装」：crate/wall 都是 bakeBox 的圆角盒，`solidSet` 的 `box` 算子走的是
 * 同一份 bakeBox，所以改写后几何逐顶点对得上——这样「升级」就只剩三件事：
 * 合并成 3 个材质桶、跨件算接触 AO、写出顶点色。剪影不会被顺带改掉。
 *
 * 明确不收（列进报告，交人工）：warp 曲面、非零旋转/缩放、pillar/pipe/lathe/sweep 等
 * 曲线族、带分槽规则、带 anchors 的件。这些要么几何对不上，要么 AO 之后还得单独验证。
 *
 * 用法：
 *   node build/tools/migrate-boxes.js --in '{"recipesDir":"...","mode":"report"}'
 *   node build/tools/migrate-boxes.js --in '{"recipesDir":"...","outDir":"...","mode":"write"}'
 */

import { readdirSync, statSync } from "node:fs";
import { join, relative } from "node:path";
import { readJson, writeJsonAtomic } from "../io.js";
import { isCompactRecipe, expandCompactRecipe } from "../recipe/compact.js";
import { planDetails, type BoxPart } from "../content/solid/details.js";
import { planPanels } from "../content/solid/panels.js";
import type { V3 } from "scene-framework-three";

interface MigrateParams {
  readonly recipesDir: string;
  readonly outDir?: string;
  readonly mode?: "report" | "write";
  /** 只处理前 N 份（调试用）。 */
  readonly limit?: number;
  /** 给大平板补加强筋（默认关；开时按件数比例卡三角预算）。 */
  readonly detail?: boolean;
  readonly ribSpacing?: number;
  /** 把大而薄的平板换成带真实起伏的挤出件（瓦楞/波纹），默认关。 */
  readonly panels?: boolean;
  readonly panelPeriod?: number;
  readonly panelWave?: number;
  /** 板面碎件覆盖阈值（默认 0.06）。 */
  readonly panelCoverage?: number;
}

interface SkipReason {
  readonly recipe: string;
  readonly reason: string;
  readonly detail?: string;
}

const BOX_KINDS = new Set(["crate", "wall"]);

/** 玻璃/窗纱类材质：剖面化会把平板做成瓦楞，观感与物理都不对，直接排除。 */
const CLEAR_BUCKET = /glass|clear|window|screen|net|mesh|fabric|cloth|tarp|film|acrylic/i;

function clearBuckets(materials: readonly { id?: string; name?: string; opacity?: number }[] | undefined): string[] {
  const out: string[] = [];
  for (const item of materials ?? []) {
    const id = typeof item.id === "string" ? item.id : typeof item.name === "string" ? item.name : "";
    if (!id) continue;
    const opacity = typeof item.opacity === "number" ? item.opacity : undefined;
    if (CLEAR_BUCKET.test(id) || (opacity !== undefined && opacity < 0.999)) out.push(id);
  }
  return out;
}

/** 每个 box 零件的三角量级（bevel segments=2 实测约 10–12）。 */
const TRI_PER_RIB = 12;
/** 面板化与加强筋各吃"余量"的一半，合计不超过预算与基准用量之差。 */
const SPARE_SHARE = 0.5;

/** 每段波纹折算的三角量级（见 panels.ts 的 TRI_PER_PERIOD）。 */
const TRI_PER_PANEL_PERIOD = 42;

/** 预算余量 = 声明三角预算 − 零件基准占用（明确的"可花在增面上的钱"）。 */
function spareTriOf(budget: Record<string, unknown> | undefined, partCount: number): number | undefined {
  const maxTriangles = typeof budget?.["maxTriangles"] === "number" ? (budget["maxTriangles"] as number) : undefined;
  if (maxTriangles === undefined) return undefined;
  return Math.max(0, maxTriangles - partCount * TRI_PER_RIB);
}

/**
 * 由配方声明的 `budget.maxTriangles` 反推加强筋根数上限。
 * 零件本身也占三角：按 12/件粗扣后，余量的一半留给肋（另一半留给面板与折痕）。
 */
function ribCapOf(budget: Record<string, unknown> | undefined, partCount: number): number | undefined {
  const spare = spareTriOf(budget, partCount);
  if (spare === undefined) return undefined;
  return Math.floor((spare * SPARE_SHARE) / TRI_PER_RIB);
}

function walk(dir: string): string[] {
  const out: string[] = [];
  for (const entry of readdirSync(dir)) {
    const full = join(dir, entry);
    if (statSync(full).isDirectory()) out.push(...walk(full));
    else if (entry.endsWith(".json")) out.push(full);
  }
  return out;
}

function sizeOf(params: Record<string, unknown>, fallback: readonly [number, number, number]): [number, number, number] {
  const value = params["size"];
  if (typeof value === "number" && Number.isFinite(value)) return [value, value, value];
  if (Array.isArray(value) && value.length === 3 && value.every((item) => typeof item === "number")) {
    return [value[0] as number, value[1] as number, value[2] as number];
  }
  return [fallback[0], fallback[1], fallback[2]];
}

interface Migrated {
  readonly id: string;
  readonly source: string;
  readonly recipe: Record<string, unknown>;
  readonly partCount: number;
  readonly bucketCount: number;
  readonly detailCount: number;
  readonly panelCount: number;
  readonly panelByKind: { vertical: number; top: number; floor: number };
  readonly ribAbsorbed: number;
  readonly droppedRibs: number;
}

function migrateOne(path: string, id: string, options: MigrateParams): Migrated | { readonly skip: SkipReason } {
  const raw = readJson<Record<string, unknown>>(path);
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
    return { skip: { recipe: id, reason: "not-object" } };
  }
  if (raw["base"] !== undefined) return { skip: { recipe: id, reason: "template(base)" } };
  if (raw["pal"] !== undefined) return { skip: { recipe: id, reason: "palette(pal)" } };
  if (!isCompactRecipe(raw)) return { skip: { recipe: id, reason: "not-compact" } };

  let expanded: ReturnType<typeof expandCompactRecipe>;
  try {
    expanded = expandCompactRecipe(raw, id);
  } catch (error) {
    // 解码失败（材料表格式、阵列越界…）不阻塞整份报告：记下来交人工。
    return {
      skip: {
        recipe: id,
        reason: "decode-error",
        detail: error instanceof Error ? error.message : String(error),
      },
    };
  }
  const decl = expanded.decl;
  if (!decl) return { skip: { recipe: id, reason: "no-decl" } };
  const nodes = decl.nodes;
  if (nodes.length === 0) return { skip: { recipe: id, reason: "empty" } };

  const buckets = new Map<string, { id: string; material: string; color: null }>();
  const parts: Record<string, unknown>[] = [];

  for (const node of nodes) {
    if (!BOX_KINDS.has(node.kind)) {
      return { skip: { recipe: id, reason: "kind", detail: node.kind } };
    }
    if (node.slots && node.slots.length > 0) {
      return { skip: { recipe: id, reason: "slots", detail: String(node.id) } };
    }
    const params = (node.params ?? {}) as Record<string, unknown>;
    if (params["warp"] !== undefined) {
      return { skip: { recipe: id, reason: "warp", detail: String(node.id) } };
    }
    // loc → `{at: "m.<id>"}` → matrix 才有坐标：直接按 loc 取会全是 undefined。
    const locDecl = decl.locs?.[node.loc] as { at?: unknown } | undefined;
    const at = typeof locDecl?.at === "string" ? locDecl.at : node.loc;
    const transform = (decl.matrix?.[at] ?? {}) as Record<string, unknown>;
    const rot = transform["rot"];
    if (Array.isArray(rot) && rot.some((item) => typeof item === "number" && item !== 0)) {
      return { skip: { recipe: id, reason: "rotation", detail: String(node.id) } };
    }
    const scale = transform["scale"];
    if (Array.isArray(scale) && scale.some((item) => typeof item === "number" && item !== 1)) {
      return { skip: { recipe: id, reason: "scale", detail: String(node.id) } };
    }
    const pos = (transform["pos"] ?? [0, 0, 0]) as readonly number[];
    const material = typeof params["material"] === "string" ? (params["material"] as string) : "m_default";
    const size = sizeOf(params, node.kind === "wall" ? [2, 2, 0.2] : [1, 1, 1]);
    const bevel = typeof params["bevel"] === "number" ? (params["bevel"] as number) : 0.02;
    const segments = typeof params["bevelSegments"] === "number" ? Math.round(params["bevelSegments"] as number) : 2;

    if (!buckets.has(material)) buckets.set(material, { id: material, material, color: null });
    parts.push({
      bucket: material,
      op: "box",
      size,
      radius: bevel,
      segments,
      ...(typeof params["bulge"] === "number" ? { bulge: params["bulge"] } : {}),
      pos: [pos[0] ?? 0, pos[1] ?? 0, pos[2] ?? 0],
    });
  }

  // 板件剖面化：把大平板换成真实起伏的挤出件（更贵但看得见），随后细节层跳过这些板。
  let finalParts: Record<string, unknown>[] = parts;
  let panelCount = 0;
  let panelByKind = { vertical: 0, top: 0, floor: 0 };
  let ribAbsorbed = 0;
  let droppedRibs = 0;
  let panelAabbs: { min: V3; max: V3 }[] | undefined;
  if (options.panels) {
    const spare = spareTriOf(expanded.budget as Record<string, unknown> | undefined, parts.length);
    const triSpare = spare === undefined ? undefined : spare * SPARE_SHARE;
    const plan = planPanels(parts as unknown as BoxPart[], {
      ...(options.panelPeriod !== undefined ? { period: options.panelPeriod } : {}),
      ...(options.panelWave !== undefined ? { wave: options.panelWave } : {}),
      ...(options.panelCoverage !== undefined ? { coverage: options.panelCoverage } : {}),
      ...(triSpare !== undefined ? { triBudget: triSpare } : {}),
      skipBuckets: clearBuckets(expanded.materials),
    });
    finalParts = plan.parts;
    panelCount = plan.panels;
    panelByKind = { ...plan.byKind };
    ribAbsorbed = plan.ribAbsorbed;
    droppedRibs = plan.dropped.length;
    panelAabbs = plan.replaced;
  }

  // 细节层：只加凸起加强筋，不动剪影。件数预算 30%，并受配方三角预算的反向约束
  // （细碎件资产零件多但每件很小，按件数比例放肋会直接把预算撑爆 —— HESCO 类）。
  let detailCount = 0;
  if (options.detail) {
    const maxAdded = ribCapOf(expanded.budget as Record<string, unknown> | undefined, parts.length);
    const extra = planDetails(parts as unknown as BoxPart[], {
      ...(options.ribSpacing !== undefined ? { ribSpacing: options.ribSpacing } : {}),
      ...(maxAdded !== undefined ? { maxAdded } : {}),
    }, panelAabbs);
    for (const part of extra) finalParts.push({ ...part } as Record<string, unknown>);
    detailCount = extra.length;
  }

  const recipe: Record<string, unknown> = {
    schema: "scene-recipe/v1",
    id,
    ...(expanded.seed !== undefined ? { seed: expanded.seed } : {}),
    ...(expanded.scope === "scene" ? { scope: "scene" } : {}),
    ...(expanded.profile ? { profile: expanded.profile } : {}),
    ...(expanded.materials && expanded.materials.length > 0 ? { materials: expanded.materials } : {}),
    ...(expanded.budget ? { budget: expanded.budget } : {}),
    decl: {
      id,
      version: 1,
      matrix: { "m.main": { pos: [0, 0, 0] } },
      locs: { main: { at: "m.main" } },
      nodes: [
        {
          id: "body",
          loc: "main",
          kind: "solidSet",
          params: {
            buckets: [...buckets.values()],
            parts: finalParts,
          },
        },
      ],
    },
  };

  return { id, source: path, recipe, partCount: finalParts.length, bucketCount: buckets.size, detailCount, panelCount, panelByKind, ribAbsorbed, droppedRibs };
}

export function runMigrateBoxes(paramsJson: string): { status: string; message: string; data: Record<string, unknown> } {
  const params = JSON.parse(paramsJson) as MigrateParams;
  if (!params.recipesDir) throw new Error("recipesDir 必填");
  const mode = params.mode ?? "report";

  const files = walk(params.recipesDir);
  const skipped: SkipReason[] = [];
  const migrated: Migrated[] = [];
  const skipByReason = new Map<string, number>();

  for (const file of files) {
    if (params.limit !== undefined && migrated.length + skipped.length >= params.limit) break;
    const id = file.replace(/\\/g, "/").split("/").pop()!.replace(/\.json$/, "");
    const result = migrateOne(file, id, params);
    if ("skip" in result) {
      skipped.push(result.skip);
      skipByReason.set(result.skip.reason, (skipByReason.get(result.skip.reason) ?? 0) + 1);
      continue;
    }
    migrated.push(result);
  }

  if (mode === "write") {
    if (!params.outDir) throw new Error("write 模式必须给 outDir");
    for (const item of migrated) {
      writeJsonAtomic(join(params.outDir, `${item.id}.json`), item.recipe);
    }
  }

  const summary = {
    mode,
    scanned: files.length,
    migrated: migrated.length,
    skipped: skipped.length,
    skipByReason: Object.fromEntries([...skipByReason.entries()].sort((a, b) => b[1] - a[1])),
    parts: migrated.reduce((sum, item) => sum + item.partCount, 0),
    detailParts: migrated.reduce((sum, item) => sum + item.detailCount, 0),
    panels: migrated.reduce((sum, item) => sum + item.panelCount, 0),
    panelByKind: migrated.reduce(
      (acc, item) => ({
        vertical: acc.vertical + item.panelByKind.vertical,
        top: acc.top + item.panelByKind.top,
        floor: acc.floor + item.panelByKind.floor,
      }),
      { vertical: 0, top: 0, floor: 0 },
    ),
    ribAbsorbed: migrated.reduce((sum, item) => sum + item.ribAbsorbed, 0),
    droppedRibs: migrated.reduce((sum, item) => sum + item.droppedRibs, 0),
    panelAssets: migrated.filter((item) => item.panelCount > 0).length,
    recipeDir: params.recipesDir,
    outDir: params.outDir ?? null,
    samples: migrated.slice(0, 8).map((item) => ({
      id: item.id,
      parts: item.partCount,
      buckets: item.bucketCount,
      source: relative(params.recipesDir, item.source),
    })),
    skippedSamples: skipped.slice(0, 20),
  };
  return {
    status: "success",
    message: `${mode === "write" ? "已写出" : "可迁移"} ${migrated.length} 份 / 扫描 ${files.length} 份（跳过 ${skipped.length}）`,
    data: summary,
  };
}


