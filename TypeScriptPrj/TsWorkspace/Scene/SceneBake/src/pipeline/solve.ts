/**
 * 单件管线的求解段：配方 → (校验) → ScenePlan。
 *
 * 与动作层分离，目的是让 batch 直接在进程内复用，不必为每件再走一次 CLI。
 */

import {
  CompositeLocProvider,
  type Diagnostic,
  DeclaredLocProvider,
  ProceduralLocProvider,
  type ScenePlan,
  planScene,
} from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { contentHash } from "../hash.js";
import { planCompose, type ComposeXrefStatus } from "../compose/plan.js";
import { createBuiltinProps } from "../bake/assemble/props.js";
import { auditParamNames } from "../bake/params/paramAudit.js";
import type { PropParamSchema } from "../content/props/shared.js";
import { readJson } from "../io.js";
import { type LoadedRecipe } from "../recipe/load.js";
import type { PlanMeta } from "../recipe/schema.js";

export const PLAN_FILE_SCHEMA = "scene-plan-file/v1";

/**
 * 内置 kind 的参数表，进程内取一次。
 *
 * `createBuiltinProps()` 会建几何缓存与发射器，每件都建一次纯属浪费；这里只借它的
 * `schemas`（静态数据），取完立刻 `dispose`。表是编译期常量，缓存不会陈旧。
 */
let builtinSchemaCache: readonly PropParamSchema[] | null = null;
function builtinSchemas(): readonly PropParamSchema[] {
  if (builtinSchemaCache === null) {
    const props = createBuiltinProps();
    try {
      builtinSchemaCache = props.schemas;
    } finally {
      props.dispose();
    }
  }
  return builtinSchemaCache;
}

export interface PlannedScene {
  readonly plan: ScenePlan;
  readonly meta: PlanMeta;
  readonly planHash: string;
  readonly diagnostics: readonly Diagnostic[];
  readonly errorCount: number;
  readonly warningCount: number;
  /** 仅装配模式的 xref 解析状态（B1-3；其他模式缺省）。 */
  readonly xrefs?: readonly ComposeXrefStatus[];
}

/** 求解选项（B1-3）：`proxy` 只影响 `xref.proxy` 条目（计划/预览不读实体 GLB）。 */
export interface PlanRecipeOptions {
  readonly proxy?: boolean;
}

/** 纯求解，不写盘。 */
export function planRecipe(loaded: LoadedRecipe, options: PlanRecipeOptions = {}): PlannedScene {
  if (loaded.compose) return planComposed(loaded, options.proxy === true);

  const provider = new CompositeLocProvider([
    new DeclaredLocProvider(loaded.decl),
    new ProceduralLocProvider(loaded.rules),
  ]);

  const plan = planScene(loaded.decl, { locProvider: provider, context: loaded.context });

  // 参数名审计：读不到的键会被参数读取器静默忽略（改了没反应），所以在计划期就和该 kind 的
  // 参数表对一次账。判据直接取自 content 层 `schema.params`，不在这里重抄一份参数名。
  const auditDiagnostics = auditParamNames(loaded.decl.nodes, builtinSchemas());

  const diagnostics: Diagnostic[] = [
    ...loaded.declDiagnostics,
    ...auditDiagnostics,
    ...loaded.issues.map((issue) => ({
      severity: "error" as const,
      code: issue.code,
      message: issue.message,
      path: issue.path,
      loc: issue.loc,
    })),
    ...plan.diagnostics,
  ];

  const errorCount = diagnostics.filter((item) => item.severity === "error").length;
  const warningCount = diagnostics.filter((item) => item.severity === "warning").length;

  const meta: PlanMeta = {
    schema: "scene-plan-meta/v1",
    name: loaded.name,
    recipePath: loaded.path,
    recipeHash: loaded.recipeHash,
    materialHash: loaded.materialHash,
    pipelineHash: loaded.pipelineHash,
    seed: loaded.seed,
    profile: loaded.profile,
    scope: loaded.scope,
  };

  return {
    plan,
    meta,
    // materialHash 在 meta 里，因此它必然参与 planHash：改材质一定会重烘。
    // recipePath 必须排除：它是构建机的绝对路径，参与哈希会让「同一配方放在不同目录」产出不同
    // planHash，进而 baked GLB 里 asset.extras 的 planHash 不同 —— 同一资产换机器/换目录就变字节。
    // 身份只能来自内容（recipeHash / materialHash / pipelineHash），不能来自位置。
    planHash: contentHash({
      schema: PLAN_FILE_SCHEMA,
      plan,
      meta: { ...meta, recipePath: undefined },
    }),
    diagnostics,
    errorCount,
    warningCount,
  };
}

/** 装配模式的计划：结构与常规同构，只是对象来自零件节点 × 落点。 */
function planComposed(loaded: LoadedRecipe, proxy: boolean): PlannedScene {
  const props = createBuiltinProps();
  try {
    const resolved = planCompose(loaded, props.descriptors, proxy ? { proxy: true } : {});
    const diagnostics: Diagnostic[] = [...loaded.issues.map((issue) => ({
      severity: "error" as const,
      code: issue.code,
      message: issue.message,
      path: issue.path,
      loc: issue.loc,
    })), ...resolved.diagnostics];

    const plan: ScenePlan = {
      sceneId: loaded.name,
      version: 1,
      objects: resolved.objects as ScenePlan["objects"],
      anchors: resolved.anchors as ScenePlan["anchors"],
      colliders: resolved.colliders as ScenePlan["colliders"],
      diagnostics,
    };

    const errorCount = diagnostics.filter((item) => item.severity === "error").length;
    const warningCount = diagnostics.filter((item) => item.severity === "warning").length;

    const meta: PlanMeta = {
      schema: "scene-plan-meta/v1",
      name: loaded.name,
      recipePath: loaded.path,
      recipeHash: loaded.recipeHash,
      materialHash: loaded.materialHash,
      pipelineHash: loaded.pipelineHash,
      seed: loaded.seed,
      profile: loaded.profile,
      scope: loaded.scope,
    };

    return {
      plan,
      meta,
      planHash: contentHash({ schema: PLAN_FILE_SCHEMA, plan, meta: { ...meta, recipePath: undefined } }),
      diagnostics,
      errorCount,
      warningCount,
      ...(resolved.xrefs.length > 0 ? { xrefs: resolved.xrefs } : {}),
    };
  } finally {
    props.dispose();
  }
}

/**
 * 把计划段并入聚合报告（不单独落 plan.json / diagnostics.json）。
 * 返回写入报告所需的 plan 段与诊断段切片。
 */
export function composePlanSlice(planned: PlannedScene): {
  readonly plan: PlanFile;
  readonly diagnostics: Record<string, unknown>;
} {
  return {
    plan: {
      schema: PLAN_FILE_SCHEMA,
      plan: planned.plan,
      meta: planned.meta,
      planHash: planned.planHash,
      errorCount: planned.errorCount,
      warningCount: planned.warningCount,
    },
    diagnostics: {
      schema: "scene-diagnostics/v1",
      name: planned.meta.name,
      planHash: planned.planHash,
      errorCount: planned.errorCount,
      warningCount: planned.warningCount,
      items: planned.diagnostics,
    },
  };
}

/** 从聚合报告的 plan 段还原 PlanFile（供 check 读回计划身份与诊断）。 */
export function planFileFromReport(planSlice: unknown): PlanFile | null {
  if (!planSlice || typeof planSlice !== "object") return null;
  const file = planSlice as PlanFile;
  if (file.schema !== PLAN_FILE_SCHEMA || !file.plan || !file.meta) return null;
  return file;
}

export interface PlanFile {
  schema: string;
  plan: ScenePlan;
  meta: PlanMeta;
  planHash: string;
  errorCount: number;
  warningCount: number;
}

export function readPlanFile(path: string): PlanFile {
  const file = readJson<PlanFile>(path);
  if (!file || file.schema !== PLAN_FILE_SCHEMA) {
    throw new SceneBakeError(
      "plan/file-invalid",
      `不是 plan 文件（schema=${String(file?.schema)}）: ${path}`,
      { path, schema: file?.schema },
    );
  }
  return file;
}
