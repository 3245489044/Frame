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
import { join } from "node:path";
import { SceneBakeError } from "../errors.js";
import { contentHash } from "../hash.js";
import { readJson, writeJsonAtomic } from "../io.js";
import { type LoadedRecipe } from "../recipe/load.js";
import type { PlanMeta } from "../recipe/schema.js";

export const PLAN_FILE_SCHEMA = "scene-plan-file/v1";

export interface PlannedScene {
  readonly plan: ScenePlan;
  readonly meta: PlanMeta;
  readonly planHash: string;
  readonly diagnostics: readonly Diagnostic[];
  readonly errorCount: number;
  readonly warningCount: number;
}

/** 纯求解，不写盘。 */
export function planRecipe(loaded: LoadedRecipe): PlannedScene {
  const provider = new CompositeLocProvider([
    new DeclaredLocProvider(loaded.decl),
    new ProceduralLocProvider(loaded.rules),
  ]);

  const plan = planScene(loaded.decl, { locProvider: provider, context: loaded.context });

  const diagnostics: Diagnostic[] = [
    ...loaded.declDiagnostics,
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
    planHash: contentHash({ schema: PLAN_FILE_SCHEMA, plan, meta }),
    diagnostics,
    errorCount,
    warningCount,
  };
}

export interface PlanArtifacts {
  readonly planPath: string;
  readonly diagPath: string;
}

export function writePlanArtifacts(workDir: string, planned: PlannedScene): PlanArtifacts {
  const planPath = join(workDir, "plan.json");
  const diagPath = join(workDir, "diagnostics.json");

  writeJsonAtomic(planPath, {
    schema: PLAN_FILE_SCHEMA,
    plan: planned.plan,
    meta: planned.meta,
    planHash: planned.planHash,
    errorCount: planned.errorCount,
    warningCount: planned.warningCount,
  });

  writeJsonAtomic(diagPath, {
    schema: "scene-diagnostics/v1",
    name: planned.meta.name,
    planHash: planned.planHash,
    errorCount: planned.errorCount,
    warningCount: planned.warningCount,
    items: planned.diagnostics,
  });

  return { planPath, diagPath };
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
