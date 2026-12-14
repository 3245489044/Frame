/**
 * 剖面公式展开（装载期）：把 `profile: {points, samples}` 变成显式站表。
 *
 * 必须发生在**计划之前**（与 repeat / derive / boneSpines 同层），原因与派生层一致：
 * 批次的几何缓存键按参数分桶，如果计划看到的是公式、烘焙看到的是展开后的站表，
 * 同一个节点会在两个批里算出不同的 key，直接触发 `bake/batch-unknown`。
 */

import type { SceneDecl } from "scene-framework";
import { expandLatheProfile, expandSweepProfile } from "../bake/formula/profile/index.js";

/** 用剖面公式覆盖参数；kind 不认识时原样返回。 */
export function expandProfiles(decl: SceneDecl): SceneDecl {
  let touched = false;
  const nodes = decl.nodes.map((node) => {
    const params = node.params;
    if (!params) return node;
    const raw = params["profile"];
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) return node;
    let next: Readonly<Record<string, unknown>> | null = null;
    if (node.kind === "sweep") next = expandSweepProfile(params);
    else if (node.kind === "lathe") next = expandLatheProfile(params);
    if (!next || next === params) return node;
    touched = true;
    return { ...node, params: next };
  });
  return touched ? { ...decl, nodes } : decl;
}
