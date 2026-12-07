/**
 * 材质槽桥接层：把引擎无关的 `assignSlots` 分组结果适配成 `BakedMesh.slots` 形态。
 *
 * 纯计算、不碰 THREE：输入整组索引 + 分槽规则（标签 / 法线朝向），输出每槽的
 * 材质 id 与三角索引。装配层拿到结果直接填进 `BakedMesh.slots`，写端据此拆
 * primitive。规则来源（配方节点声明）与顶点标签通道仍由上游链路补齐，本层只负责
 * 分组到槽位结构的转换与默认槽兜底。
 */

import { assignSlots, type SlotRule } from "scene-framework";
import type { MeshSlot } from "./types.js";

/** 一条分槽规则：命中的三角归入该材质槽。靠前的规则优先。 */
export interface MeshSlotRule {
  /** 目标槽位材质 id（须出现在资产材质表）。 */
  readonly materialId: string;
  /** 命中该槽的顶点标签集合；三角三顶点任一带标签即归入。 */
  readonly vertexTags?: readonly string[];
  /** 命中该槽的法线方向（点积 ≥ threshold 视为朝向该槽）。 */
  readonly normalAligned?: readonly [readonly [number, number, number], number];
}

/**
 * 计划里的分槽规则（`SlotRule.slot`）→ 适配层的槽位规则（`materialId`）。
 * 两套结构同名不同键，转换只做字段改名，不改语义与顺序。
 */
export function toMeshSlotRules(rules: readonly SlotRule[]): MeshSlotRule[] {
  return rules.map((rule) => ({
    materialId: rule.slot,
    ...(rule.vertexTags ? { vertexTags: [...rule.vertexTags] } : {}),
    ...(rule.normalAligned ? { normalAligned: rule.normalAligned } : {}),
  }));
}


export interface MeshSlotOptions {
  /** 每顶点标签（与顶点一一对应），可选。 */
  readonly vertexTags?: readonly string[];
  /** 每顶点法线（xyz），朝向规则用，可选。 */
  readonly normals?: ArrayLike<number>;
  /** 未命中任何规则时的默认槽材质 id，缺省 "default"。 */
  readonly defaultMaterialId?: string;
}

/**
 * 按规则把整组索引分到材质槽，输出可直接写入 `BakedMesh.slots` 的结构。
 *
 * 规则表为空时全部归入默认槽，返回单个整组槽（与单材质历史路径等价）。
 */
export function buildMeshSlots(
  indices: ArrayLike<number>,
  rules: readonly MeshSlotRule[],
  options: MeshSlotOptions = {},
): MeshSlot[] {
  const slotRules: SlotRule[] = rules.map((rule) => ({
    slot: rule.materialId,
    vertexTags: rule.vertexTags,
    normalAligned: rule.normalAligned,
  }));

  const assignment = assignSlots(
    indices,
    slotRules,
    options.vertexTags,
    options.normals,
    options.defaultMaterialId ?? "default",
  );

  return assignment.groups.map((group) => ({
    materialId: group.slot,
    triangles: Uint32Array.from(group.triangles),
  }));
}
