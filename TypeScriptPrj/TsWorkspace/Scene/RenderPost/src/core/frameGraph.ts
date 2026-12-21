/**
 * FrameGraph：后处理 pass 的声明式依赖图与编译期裁剪。
 *
 * 每个 pass 只声明「读哪些资源、写哪些资源」，管线不再手写固定顺序调用：
 * - `compile()` 从 terminal 节点反向求可达集，关闭的 / 输出没人消费的 pass 直接裁掉；
 * - 输入生产者被裁时按 `fallback` 改读替代资源；fallback 也拿不到且输入非 optional 时，
 *   消费方一并被裁（级联裁剪），不会出现缺输入黑屏；
 * - 编译结果给出 `requiredTargets`，`RenderTargetPool` 只建图上真正用到的 RT；
 * - `signature` 只在图结构变化时改变，管线据此决定要不要重建目标。
 *
 * 纯逻辑、零 three 依赖，可被 Node 单测直接覆盖。
 */

/** 一个输入槽位：主资源 + 可选回退资源。 */
export interface FrameGraphInput {
  readonly from: string;
  readonly fallback?: string;
  /** 缺失时允许得到 `null` 而不是裁掉本节点（如 composite 的 ao/volumetric）。 */
  readonly optional?: boolean;
}

export type FrameGraphReads = Readonly<Record<string, FrameGraphInput>>;

export interface FrameGraphNode<T> {
  readonly name: string;
  readonly reads?: FrameGraphReads;
  readonly writes?: readonly string[];
  /** 终端节点（写屏）：只要启用就必进图，是反向求可达的根。 */
  readonly terminal?: boolean;
  readonly payload: T;
  /** 固定布尔或编译期求值函数；后者每次 compile 读最新开关。 */
  readonly enabled?: boolean | (() => boolean);
}

export interface FrameGraphCompileOptions {
  /** 资源名 → 渲染目标池目标名列表（一个资源可占多个 RT，如 bloom 的 down/up 链）。 */
  readonly resourceTargets?: Readonly<Record<string, readonly string[]>>;
  /** 图上没有生产者、但由宿主直接提供的资源（sceneColor / sceneDepth 等）。 */
  readonly externalResources?: readonly string[];
  /** 不来自资源映射、但必须存在的目标（如平面反射的 reflect）。 */
  readonly extraTargets?: readonly string[];
}

export interface CompiledFrameGraphNode<T> {
  readonly name: string;
  readonly payload: T;
  /** 槽位 → 解析后的资源名；`null` 表示本帧该输入缺失（仅 optional 输入会为 null）。 */
  readonly inputs: Readonly<Record<string, string | null>>;
  readonly writes: readonly string[];
}

export interface CompiledFrameGraph<T> {
  /** 图结构签名；与上次相同即可复用已建目标。 */
  readonly signature: string;
  readonly nodes: readonly CompiledFrameGraphNode<T>[];
  readonly names: readonly string[];
  readonly culled: readonly string[];
  /** 活动节点产出/消费的全部资源（含外部资源），排序后稳定。 */
  readonly resources: readonly string[];
  readonly requiredTargets: readonly string[];
}

function isEnabled<T>(node: FrameGraphNode<T>): boolean {
  const flag = node.enabled;
  if (typeof flag === 'function') return flag();
  return flag !== false;
}

/**
 * 通用 FrameGraph。
 *
 * 约束：同一资源只允许一个生产者（后注册者不会覆盖先注册者；重复写直接让 compile 抛错，
 * 把接线错误暴露在启动期而不是渲染期）。
 */
export class FrameGraph<T> {
  private readonly nodes: FrameGraphNode<T>[] = [];

  addNode(node: FrameGraphNode<T>): this {
    this.nodes.push(node);
    return this;
  }

  /** 当前注册的节点名（注册顺序）。 */
  nodeNames(): readonly string[] {
    return this.nodes.map((node) => node.name);
  }

  compile(options: FrameGraphCompileOptions = {}): CompiledFrameGraph<T> {
    const nodes = this.nodes;
    const external = new Set(options.externalResources ?? []);
    const producer = new Map<string, number>();
    for (let i = 0; i < nodes.length; i += 1) {
      for (const resource of nodes[i]!.writes ?? []) {
        if (producer.has(resource)) {
          throw new Error(
            `FrameGraph: 资源 "${resource}" 有多个生产者（${nodes[producer.get(resource)!]!.name} / ${nodes[i]!.name}）`,
          );
        }
        producer.set(resource, i);
      }
    }

    const canProduce = (resource: string): boolean => producer.has(resource) || external.has(resource);
    const disabled = new Set<number>();
    let active = new Set<number>();
    let resolvedInputs = new Map<number, Record<string, string | null>>();

    for (;;) {
      active = new Set<number>();
      resolvedInputs = new Map<number, Record<string, string | null>>();
      const needed = new Set<string>();
      const newlyDisabled: number[] = [];

      for (let i = nodes.length - 1; i >= 0; i -= 1) {
        const node = nodes[i]!;
        if (disabled.has(i)) continue;
        if (!isEnabled(node)) {
          // 未启用节点等价于裁掉；下游输入解析会走 fallback。
          if (!newlyDisabled.includes(i)) newlyDisabled.push(i);
          continue;
        }
        const writes = node.writes ?? [];
        const reachable = node.terminal === true || writes.some((resource) => needed.has(resource));
        if (!reachable) continue;

        const reads = node.reads ?? {};
        const inputs: Record<string, string | null> = {};
        let fatal = false;
        for (const [slot, spec] of Object.entries(reads)) {
          let resolved: string | null = null;
          // 主资源 → fallback 链：只挑「当前还能产出」的资源，避免把已裁节点重新拉回图里。
          const candidates = [spec.from, spec.fallback].filter(
            (candidate): candidate is string => typeof candidate === 'string' && candidate.length > 0,
          );
          for (const candidate of candidates) {
            const owner = producer.get(candidate);
            if (owner === undefined ? external.has(candidate) : !disabled.has(owner)) {
              resolved = candidate;
              break;
            }
          }
          if (resolved === null) {
            if (spec.optional === true) {
              inputs[slot] = null;
              continue;
            }
            fatal = true;
            break;
          }
          // 主资源若生产者稍后因缺输入被裁，下一轮会重解析到 fallback；这里先记下并拉入可达集。
          inputs[slot] = resolved;
          needed.add(resolved);
        }

        if (fatal) {
          newlyDisabled.push(i);
          continue;
        }
        active.add(i);
        resolvedInputs.set(i, inputs);
      }

      // 没有新增禁用节点即稳定；否则把本轮判死的节点记下再跑一轮，让下游走 fallback / 级联裁剪。
      if (newlyDisabled.length === 0) break;
      for (const index of newlyDisabled) disabled.add(index);
    }

    const compiledNodes: CompiledFrameGraphNode<T>[] = [];
    const culled: string[] = [];
    const resourceSet = new Set<string>();
    for (let i = 0; i < nodes.length; i += 1) {
      const node = nodes[i]!;
      if (!active.has(i)) {
        culled.push(node.name);
        continue;
      }
      const inputs = resolvedInputs.get(i) ?? {};
      compiledNodes.push({
        name: node.name,
        payload: node.payload,
        inputs,
        writes: node.writes ?? [],
      });
      for (const resource of node.writes ?? []) resourceSet.add(resource);
      for (const resolved of Object.values(inputs)) {
        if (resolved !== null) resourceSet.add(resolved);
      }
    }

    const resources = [...resourceSet].sort();
    const targets = new Set<string>(options.extraTargets ?? []);
    for (const resource of resources) {
      const mapped = options.resourceTargets?.[resource];
      if (!mapped) continue;
      for (const target of mapped) targets.add(target);
    }
    const requiredTargets = [...targets].sort();
    const signature = JSON.stringify({
      nodes: compiledNodes.map((node) => ({
        name: node.name,
        inputs: Object.keys(node.inputs)
          .sort()
          .map((slot) => [slot, node.inputs[slot]]),
        writes: [...node.writes].sort(),
      })),
      requiredTargets,
    });

    return {
      signature,
      nodes: compiledNodes,
      names: compiledNodes.map((node) => node.name),
      culled,
      resources,
      requiredTargets,
    };
  }
}