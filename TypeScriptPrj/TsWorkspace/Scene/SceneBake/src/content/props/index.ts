/**
 * 内容层入口：把每个道具模块的 builder 登记进 `PropRegistry`。
 *
 * 归属约定（05-B）：
 * - 每个道具一个模块（`content/props/<kind>.ts`），导出 `PropBuilderEntry`；
 * - 本文件只做组装与登记，不写任何具体道具几何；
 * - 框架包（SceneFrameworkThree）只提供 `PropRegistry` / `BuildContext` 契约，
 *   不 import 这里的任何实现——依赖方向是 content → framework，不是反向。
 */

import { PropRegistry } from "scene-framework-three";
import {
  GeometryCache,
  PartDescriptorRegistry,
  createPropEmitter,
  createPropEmitterGroup,
  type PropParamSchema,
} from "./shared.js";
import { createCrateProp } from "./crate.js";
import { createWallProp } from "./wall.js";
import { createFloorProp } from "./floor.js";
import { createPillarProp } from "./pillar.js";
import { createPipeProp } from "./pipe.js";
import { createExtrudeProp } from "./extrude.js";
import { createLatheProp } from "./lathe.js";
import { createSweepProp } from "./sweep.js";
import { createEllipsoidProp } from "./ellipsoid.js";
import { createSkullCapProp } from "./skullCap.js";
import { createDomeShellProp } from "./domeShell.js";
import { createBootProp } from "./boot.js";
import { createStrandAlongProp } from "./strandAlong.js";
import { createPanelProp } from "./panel.js";
import { createSolidSetProp } from "./solidSet.js";
import { createImplicitProp } from "./implicit.js";
import { createQuadTopologyProp } from "./quadTopology.js";
import { createPatchLayoutProp } from "./patchLayout.js";
import { createParamGridProp } from "./paramGrid.js";
import { createFaceCageProp } from "./faceCage.js";
import { createRugProp, rugDescriptor } from "./rug.js";
import { createLampCeilingProp, lampCeilingDescriptor } from "./lampCeiling.js";

export interface BuiltinProps {
  readonly registry: PropRegistry;
  /** compose 装配通道的程序化件描述器表（kind → 纯几何规格）。 */
  readonly descriptors: PartDescriptorRegistry;
  readonly kinds: readonly string[];
  readonly schemas: readonly PropParamSchema[];
  dispose(): void;
}

/**
 * 内置通用 Props 组装。
 *
 * 只提供「框架级」几何原语（箱、墙、板、柱、管、旋转体、扫掠、挤出、椭球、发盖、帽壳、
 * 靴、垂条），目的是让管线可跑通并可被验证，而不是内容库。
 */
export function createBuiltinProps(): BuiltinProps {
  const cache = new GeometryCache();
  const emit = createPropEmitter(cache);
  const emitGroup = createPropEmitterGroup(cache);

  // 登记顺序 = kinds/schemas 的对外顺序（历史顺序：基础件 → 曲面族 → 附件族）。
  const modules = [
    createCrateProp(emit),
    createWallProp(emit),
    createFloorProp(emit),
    createPillarProp(emit),
    createPipeProp(emit),
    createExtrudeProp(emit),
    createLatheProp(emit),
    createSweepProp(emit),
    createEllipsoidProp(emit),
    createSkullCapProp(emit),
    createDomeShellProp(emit),
    createBootProp(emit),
    createStrandAlongProp(emit),
    createPanelProp(emit),
    // 多实体族（放样实体内核）：一个节点 → N 个材质桶。必须是最后一个，
    // 保证既有配方的 kind 顺序与 kinds/schemas 列表逐位不变。
    createSolidSetProp(emitGroup),
    // 隐式装配族：同样一个节点 → N 个材质桶（按主导 prim 的 label 分区），
    // 排在 solidSet 之后，历史 kinds 顺序不受影响。
    createImplicitProp(emitGroup),
    // 拓扑族：环带网格（内环是真孔）。新增内核，排在最后，
    // 既有配方的 kind 顺序与 kinds/schemas 列表逐位不变。
    createQuadTopologyProp(emit),
    // 面片族：命名边界曲线 + Coons 四边片，片间共索引零缝。
    // 它是第三个内核（前三者分工：放样 = 回转体，环带 = 带孔区域，面片 = 任意四边区域）。
    // 仍然排在最后，既有配方的 kind 顺序逐位不变。
    createPatchLayoutProp(emit),
    // 参数域族：拓扑铺在平 (u,v) 域、形状交给映射函数。整张覆盖型曲面 + 域内留孔，
    // 孔边按径向投到椭圆，不产生角部帐篷。仍然排在最后，既有 kind 顺序逐位不变。
    createParamGridProp(emit),
    // 脸部规范四边笼（FaceCage v1）：眼/口为真孔环，复用 ops.subdiv(cage:"polygon")。
    createFaceCageProp(emit),
    // 内饰程序化件（compose 通道）：地毯 / 吸顶灯。追加在末尾，既有 kind 顺序逐位不变。
    createRugProp(emitGroup),
    createLampCeilingProp(emitGroup),
  ];

  const registry = new PropRegistry();
  const descriptors = new PartDescriptorRegistry();
  const kinds: string[] = [];
  const schemas: PropParamSchema[] = [];
  for (const module of modules) {
    registry.register(module.builder);
    kinds.push(module.schema.kind);
    schemas.push(module.schema);
  }
  for (const descriptor of [rugDescriptor, lampCeilingDescriptor]) {
    descriptors.register(descriptor);
  }

  return { registry, descriptors, kinds, schemas, dispose: () => cache.dispose() };
}

export { propBatchKey } from "./shared.js";
export type { PropBuilderEntry, PropEmit, PropParamSchema } from "./shared.js";
