/**
 * 烘焙段：ScenePlan → THREE 场景 → 装配 → GLB 字节。
 *
 * 全程无 I/O（除了贴图在内存里烘焙），由动作层决定落盘位置；
 * 这样 batch 可以直接在进程内复用，也便于单测。
 */

import type { Diagnostic } from "scene-framework";
import { MaterialLibrary, buildScene } from "scene-framework-three";
import { assembleScene } from "../bake/assemble.js";
import { createBuiltinProps } from "../bake/props.js";
import { composeAsset } from "../compose/bake.js";
import type { BakedAsset, BakedProvenance } from "../bake/types.js";
import { SceneBakeError } from "../errors.js";
import { sha256Hex } from "../hash.js";
import { writeGlb } from "../glb/write.js";
import type { LoadedRecipe } from "../recipe/load.js";
import { type PlannedScene } from "./solve.js";

export interface BakedBuild {
  readonly asset: BakedAsset;
  readonly bytes: Uint8Array;
  readonly gltf: Record<string, unknown>;
  readonly glbSha256: string;
  readonly diagnostics: readonly Diagnostic[];
}

export function bakePlan(loaded: LoadedRecipe, planned: PlannedScene): BakedBuild {
  if (planned.errorCount > 0) {
    throw new SceneBakeError(
      "pipeline/plan-has-errors",
      `计划含 ${planned.errorCount} 个错误，拒绝烘焙（错误必须先在配方层修掉）`,
      { errorCount: planned.errorCount, planHash: planned.planHash },
    );
  }

  const provenance: BakedProvenance = {
    name: loaded.name,
    sceneId: planned.plan.sceneId,
    version: planned.plan.version,
    recipeHash: loaded.recipeHash,
    planHash: planned.planHash,
    pipelineHash: loaded.pipelineHash,
    materialHash: loaded.materialHash,
    seed: loaded.seed,
    profile: loaded.profile,
    scope: loaded.scope,
  };

  // 装配模式：几何来自已有零件，不走 PropRegistry / buildScene。
  if (loaded.compose) {
    const asset = composeAsset(loaded, provenance);
    const { bytes, gltf } = writeGlb(asset);
    return { asset, bytes, gltf, glbSha256: sha256Hex(bytes), diagnostics: [] };
  }

  const props = createBuiltinProps();
  const library = new MaterialLibrary();
  for (const material of loaded.materials.items) library.register(material.id, material.three);

  let instance: ReturnType<typeof buildScene> | null = null;
  try {
    instance = buildScene(planned.plan, {
      registry: props.registry,
      materials: library,
      seed: loaded.seed,
    });

    const buildErrors = instance.diagnostics.filter((item: Diagnostic) => item.severity === "error");
    if (buildErrors.length > 0) {
      throw new SceneBakeError(
        "pipeline/build-errors",
        `构建期出现 ${buildErrors.length} 个错误（首个: ${buildErrors[0].code} ${buildErrors[0].message}）`,
        { errors: buildErrors },
      );
    }

    const asset = assembleScene(instance.root, {
      plan: planned.plan,
      materials: loaded.materials,
      provenance,
      normalize: loaded.scope === "prop",
      footprintCollider: loaded.scope === "prop",
    });

    const { bytes, gltf } = writeGlb(asset);

    return {
      asset,
      bytes,
      gltf,
      glbSha256: sha256Hex(bytes),
      diagnostics: instance.diagnostics,
    };
  } finally {
    instance?.dispose();
    props.dispose();
    library.dispose();
  }
}
