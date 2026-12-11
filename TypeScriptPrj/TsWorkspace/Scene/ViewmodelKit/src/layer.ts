/**
 * 视图层节点遍历契约：把外观子树统一标记到视图相机图层，
 * 关闭阴影参与，并约定不透明视图模型的 renderOrder 区间。
 *
 * 本模块只定义"遍历规则与通道标记"，不依赖具体渲染器；
 * 项目侧适配层提供一个可遍历节点与图层设置回调即可落地。
 */

/** 可遍历节点结构（与 THREE.Object3D 结构性兼容）。 */
export interface ViewNode {
  readonly children: readonly ViewNode[];
  /** 图层位掩码（THREE.Layers.mask 的等价物）。 */
  layers: { set(mask: number): void; enable(mask: number): void; mask: number };
  castShadow: boolean;
  receiveShadow: boolean;
  renderOrder: number;
  visible: boolean;
  material?: ViewMaterial | ViewMaterial[];
}

/** 可标记材质的最小结构。 */
export interface ViewMaterial {
  transparent: boolean;
  opacity: number;
  depthWrite: boolean;
  depthTest: boolean;
  side: number;
  alphaTest: number;
}

/** 视图层通道（与 ViewFxKit 对齐）。 */
export type ViewChannel = 'opaque' | 'alphaTest' | 'transparent';

/** 图层/阴影/renderOrder 策略，由框架给出默认值，项目侧可覆盖。 */
export interface ViewLayerPolicy {
  /** 视图层图层掩码（默认 1，对应 layer 1）。 */
  readonly layerMask: number;
  /** 视图模型是否参与投影（默认 false）。 */
  readonly castShadow: boolean;
  /** 视图模型是否接收阴影（默认 false）。 */
  readonly receiveShadow: boolean;
  /** 不透明视图模型的 renderOrder 基准。 */
  readonly opaqueRenderOrder: number;
}

export const DEFAULT_VIEW_LAYER_POLICY: ViewLayerPolicy = {
  layerMask: 1,
  castShadow: false,
  receiveShadow: false,
  opaqueRenderOrder: 10,
};

/** 判定材质所属通道：透明叠加 / alphaTest / 不透明。 */
export function channelOf(material: ViewMaterial): ViewChannel {
  if (material.transparent && material.alphaTest <= 0) return 'transparent';
  if (material.alphaTest > 0) return 'alphaTest';
  return 'opaque';
}

/**
 * 遍历外观子树，应用视图层标记。
 *
 * @param root 外观根节点。
 * @param policy 图层/阴影/renderOrder 策略。
 * @param onMaterial 可选回调：逐材质报告通道与节点，供项目侧做材质通道登记。
 */
export function prepareViewLayer(
  root: ViewNode,
  policy: ViewLayerPolicy = DEFAULT_VIEW_LAYER_POLICY,
  onMaterial?: (node: ViewNode, channel: ViewChannel, material: ViewMaterial) => void,
): void {
  const walk = (node: ViewNode): void => {
    node.layers.set(policy.layerMask);
    node.castShadow = policy.castShadow;
    node.receiveShadow = policy.receiveShadow;

    const materials = node.material === undefined ? [] : Array.isArray(node.material) ? node.material : [node.material];
    for (const material of materials) {
      const channel = channelOf(material);
      node.renderOrder = channel === 'transparent' ? policy.opaqueRenderOrder + 10 : policy.opaqueRenderOrder;
      onMaterial?.(node, channel, material);
    }

    for (const child of node.children) walk(child);
  };
  walk(root);
}
