/**
 * 体量承托图求解器（P0-1 通用算法内核）。
 *
 * 职责：消费 `layoutForm` 产出的横向体量布局 + P0-1 垂直契约（`base / vertical / supportRef`），
 * 按承托依赖拓扑序求解每个体量的 `baseY / topY / height / storeys / levelIndex / levelCount`。
 *
 * 纪律：
 * - 本模块是体量标高的**唯一 y 源**：解释器 / 适配层不再各自手算叠层 y；
 * - 不静默兜底：宿主缺失、依赖成环、负高度 / 缺高度 → 记结构化诊断并标 `resolved: false`，
 *   整份计划 `buildable = false`（由上层门禁决定拒绝或修复，不在求解器里吞掉）；
 * - 纯函数：不读随机流、不访问件册、不落件。
 */

/** 承托基面规格：`mode === 'ground'` 为落地根，其余 mode 需解析宿主。 */
export interface SupportBaseSpec {
  readonly mode: string;
  readonly hostRole?: string;
  readonly offset?: number;
  readonly anchor?: string;
}

/** 垂直规格（floorHeight 与 height 二选一；levels 缺省 1）。 */
export interface SupportVerticalSpec {
  readonly levels?: number;
  readonly floorHeight?: number;
  readonly height?: number;
  readonly heightSource?: string;
}

/**
 * 承托图求解输入节点（结构子集）：
 * `FormBodyLayout`（声明体量布局）与 `VolumeBox`（管线体量盒）均直接满足本接口。
 */
export interface MassingNode {
  readonly id: string;
  readonly role: string;
  readonly sourceRole?: string;
  readonly cu: number;
  readonly vFront: number;
  readonly w: number;
  readonly d: number;
  readonly open?: boolean;
  readonly noRoof?: boolean;
  readonly noPlinth?: boolean;
  readonly program?: string;
  readonly base?: SupportBaseSpec;
  readonly vertical?: SupportVerticalSpec;
  readonly supportRef?: string;
  readonly levelIndex?: number;
  readonly levelCount?: number;
}

export type SupportGraphDiagnosticCode =
  | 'massing-duplicate-id'
  | 'massing-missing-host'
  | 'massing-cycle'
  | 'massing-host-unresolved'
  | 'massing-negative-height'
  | 'massing-missing-height'
  | 'massing-invalid-vertical'
  | 'massing-invalid-offset';

export interface SupportGraphDiagnostic {
  readonly code: SupportGraphDiagnosticCode;
  readonly severity: 'fatal';
  readonly volumeId: string;
  readonly role: string;
  readonly detail: string;
}

/** 体量内部层界（自 baseY 向 topY 等分 `vertical.levels` 层）。 */
export interface ResolvedStorey {
  readonly index: number;
  readonly baseY: number;
  readonly topY: number;
}

/** 求解后的体量盒：横向布局（来自 FormBodyLayout）+ 垂直解算结果。 */
export interface ResolvedVolume {
  readonly id: string;
  readonly role: string;
  readonly sourceRole: string;
  readonly cu: number;
  readonly vFront: number;
  readonly w: number;
  readonly d: number;
  readonly open: boolean;
  readonly noRoof: boolean;
  readonly noPlinth: boolean;
  readonly program?: string;
  readonly baseMode: string;
  /** 承托引用：`'ground'` 或宿主体量节点 id。 */
  readonly supportRef: string;
  readonly resolved: boolean;
  readonly baseY?: number;
  readonly topY?: number;
  readonly height?: number;
  readonly levelIndex: number;
  readonly levelCount: number;
  readonly storeys: readonly ResolvedStorey[];
}

export interface MassingPlan {
  readonly buildable: boolean;
  readonly groundY: number;
  readonly volumes: readonly ResolvedVolume[];
  readonly diagnostics: readonly SupportGraphDiagnostic[];
}

export interface MassingSolveOptions {
  /** 地块基面标高（米），缺省 0。 */
  readonly groundY?: number;
  /** 缺省层高（米），由包 `levelHeight` 传入。 */
  readonly defaultFloorHeight: number;
  /**
   * 实测顶面覆盖（米，键为体量节点 id）：资产 / 拓扑 / 旧解释器量得的真实顶面。
   * 提供时以实测顶面为 `topY`（height = topY - baseY），否则按垂直规格名义高度求解。
   */
  readonly measuredTopByRef?: Readonly<Record<string, number>>;
}

function diagnostic(code: SupportGraphDiagnosticCode, layout: MassingNode, detail: string): SupportGraphDiagnostic {
  return { code, severity: 'fatal', volumeId: layout.id, role: layout.role, detail };
}

function baseOf(layout: MassingNode): SupportBaseSpec {
  return layout.base ?? { mode: 'ground' };
}

/** 解析宿主体量 id：显式 supportRef 优先，其次 base.hostRole（前序优先，排除自身）。 */
function resolveHostId(
  layout: MassingNode,
  byId: ReadonlyMap<string, MassingNode>,
  layouts: readonly MassingNode[],
): { readonly hostId: string | null } | { readonly error: SupportGraphDiagnostic } {
  const base = baseOf(layout);
  if (base.mode === 'ground') return { hostId: null };

  if (layout.supportRef) {
    if (layout.supportRef === 'ground') return { hostId: null };
    if (layout.supportRef === layout.id) {
      return { error: diagnostic('massing-cycle', layout, `体量 "${layout.id}" 以自身为宿主`) };
    }
    if (!byId.has(layout.supportRef)) {
      return { error: diagnostic('massing-missing-host', layout, `体量 "${layout.id}" 宿主 "${layout.supportRef}" 不存在`) };
    }
    return { hostId: layout.supportRef };
  }

  const hostRole = base.hostRole ?? 'main';
  const selfIndex = layouts.indexOf(layout);
  for (let index = selfIndex - 1; index >= 0; index -= 1) {
    const candidate = layouts[index]!;
    if (candidate.role === hostRole) return { hostId: candidate.id };
  }
  const fallback = layouts.find((candidate) => candidate.id !== layout.id && candidate.role === hostRole);
  if (fallback) return { hostId: fallback.id };
  return { error: diagnostic('massing-missing-host', layout, `体量 "${layout.id}" 未找到宿主角色 "${hostRole}"`) };
}

/** 按垂直规格解算名义高度；非法声明返回诊断。 */
function nominalHeight(
  layout: MassingNode,
  defaultFloorHeight: number,
): { readonly height: number; readonly storeyCount: number } | { readonly error: SupportGraphDiagnostic } {
  const vertical = layout.vertical ?? {};
  const levels = vertical.levels ?? 1;
  if (!Number.isInteger(levels) || levels < 1) {
    return { error: diagnostic('massing-invalid-vertical', layout, `体量 "${layout.id}" 层数非法：${String(vertical.levels)}`) };
  }
  if (vertical.height !== undefined) {
    if (!Number.isFinite(vertical.height) || vertical.height <= 0) {
      return { error: diagnostic('massing-negative-height', layout, `体量 "${layout.id}" 高度非法：${String(vertical.height)}`) };
    }
    return { height: vertical.height, storeyCount: levels };
  }
  const floorHeight = vertical.floorHeight ?? defaultFloorHeight;
  if (!Number.isFinite(floorHeight) || floorHeight <= 0) {
    return { error: diagnostic('massing-missing-height', layout, `体量 "${layout.id}" 缺可用层高 / 高度`) };
  }
  return { height: levels * floorHeight, storeyCount: levels };
}

/**
 * 求解体量承托图。
 *
 * 拓扑序：`ground` 体量直接落在地块基面 `groundY + offset`；其余体量必须先解析宿主，
 * `baseY = host.topY + offset`，`topY = baseY + height`。任一 fatal 诊断使 `buildable = false`。
 */
export function solveSupportGraph(
  layouts: readonly MassingNode[],
  options: MassingSolveOptions,
): MassingPlan {
  const groundY = options.groundY ?? 0;
  const diagnostics: SupportGraphDiagnostic[] = [];
  const byId = new Map<string, MassingNode>();
  for (const layout of layouts) {
    if (byId.has(layout.id)) {
      diagnostics.push(diagnostic('massing-duplicate-id', layout, `体量节点 id "${layout.id}" 重复`));
    }
    byId.set(layout.id, layout);
  }

  type State = 'visiting' | 'done' | 'error';
  const state = new Map<string, State>();
  const solved = new Map<string, ResolvedVolume>();

  const unresolvedVolume = (
    layout: MassingNode,
    supportRef: string,
    levelIndex: number,
    levelCount: number,
  ): ResolvedVolume => ({
    id: layout.id,
    role: layout.role,
    sourceRole: layout.sourceRole ?? layout.role,
    cu: layout.cu,
    vFront: layout.vFront,
    w: layout.w,
    d: layout.d,
    open: layout.open ?? false,
    noRoof: layout.noRoof ?? false,
    noPlinth: layout.noPlinth ?? false,
    ...(layout.program ? { program: layout.program } : {}),
    baseMode: baseOf(layout).mode,
    supportRef,
    resolved: false,
    levelIndex,
    levelCount,
    storeys: [],
  });

  const resolveOne = (layout: MassingNode): void => {
    const current = state.get(layout.id);
    if (current === 'done' || current === 'error') return;

    state.set(layout.id, 'visiting');

    // 1) 承托宿主
    const hostLookup = resolveHostId(layout, byId, layouts);
    if ('error' in hostLookup) {
      diagnostics.push(hostLookup.error);
      state.set(layout.id, 'error');
      return;
    }
    let hostBaseTop = 0;
    let levelIndex = 0;
    let supportRef = 'ground';
    if (hostLookup.hostId !== null) {
      const hostLayout = byId.get(hostLookup.hostId)!;
      if (state.get(hostLayout.id) === 'visiting') {
        diagnostics.push(diagnostic('massing-cycle', layout, `体量 "${layout.id}" 与宿主 "${hostLayout.id}" 形成承托环`));
        state.set(layout.id, 'error');
        return;
      }
      resolveOne(hostLayout);
      const hostSolved = solved.get(hostLayout.id);
      if (!hostSolved || !hostSolved.resolved || hostSolved.topY === undefined) {
        diagnostics.push(diagnostic('massing-host-unresolved', layout, `体量 "${layout.id}" 宿主 "${hostLayout.id}" 未能解算`));
        state.set(layout.id, 'error');
        return;
      }
      hostBaseTop = hostSolved.topY;
      levelIndex = hostSolved.levelIndex + 1;
      supportRef = hostLayout.id;
    }

    // 2) 高度
    const heightResult = nominalHeight(layout, options.defaultFloorHeight);
    if ('error' in heightResult) {
      diagnostics.push(heightResult.error);
      state.set(layout.id, 'error');
      return;
    }

    // 3) 基面与顶面
    const base = baseOf(layout);
    const offset = base.offset ?? 0;
    if (!Number.isFinite(offset)) {
      diagnostics.push(diagnostic('massing-invalid-offset', layout, `体量 "${layout.id}" 承托偏移非法：${String(base.offset)}`));
      state.set(layout.id, 'error');
      return;
    }
    const baseY = base.mode === 'ground' ? groundY + offset : hostBaseTop + offset;

    let height = heightResult.height;
    let topY = baseY + height;
    const measured = options.measuredTopByRef?.[layout.id];
    if (measured !== undefined) {
      if (!Number.isFinite(measured) || measured <= baseY) {
        diagnostics.push(diagnostic('massing-negative-height', layout, `体量 "${layout.id}" 实测顶面 ${String(measured)} 不高于基面 ${baseY}`));
        state.set(layout.id, 'error');
        return;
      }
      topY = measured;
      height = topY - baseY;
    }

    const storeyHeight = height / heightResult.storeyCount;
    const storeys: ResolvedStorey[] = Array.from({ length: heightResult.storeyCount }, (_, index) => ({
      index,
      baseY: baseY + index * storeyHeight,
      topY: baseY + (index + 1) * storeyHeight,
    }));

    solved.set(layout.id, {
      id: layout.id,
      role: layout.role,
      sourceRole: layout.sourceRole ?? layout.role,
      cu: layout.cu,
      vFront: layout.vFront,
      w: layout.w,
      d: layout.d,
      open: layout.open ?? false,
      noRoof: layout.noRoof ?? false,
      noPlinth: layout.noPlinth ?? false,
      ...(layout.program ? { program: layout.program } : {}),
      baseMode: base.mode,
      supportRef,
      resolved: true,
      baseY,
      topY,
      height,
      levelIndex,
      levelCount: 1,
      storeys,
    });
    state.set(layout.id, 'done');
  };

  for (const layout of layouts) resolveOne(layout);

  // 垂直链总层数：同一承托根的各节点取最大 levelIndex + 1。
  const rootMemo = new Map<string, string>();
  const rootOf = (id: string): string => {
    const cached = rootMemo.get(id);
    if (cached) return cached;
    const node = solved.get(id);
    if (!node || node.supportRef === 'ground' || !solved.has(node.supportRef)) {
      rootMemo.set(id, id);
      return id;
    }
    const root = rootOf(node.supportRef);
    rootMemo.set(id, root);
    return root;
  };
  const chainTotals = new Map<string, number>();
  for (const node of solved.values()) {
    const root = rootOf(node.id);
    chainTotals.set(root, Math.max(chainTotals.get(root) ?? 1, node.levelIndex + 1));
  }

  const volumes: ResolvedVolume[] = layouts.map((layout) => {
    const node = solved.get(layout.id);
    if (!node) {
      const base = baseOf(layout);
      const host = layout.supportRef ?? (base.mode === 'ground' ? 'ground' : (base.hostRole ?? 'main'));
      const supportRef = base.mode === 'ground' ? 'ground' : host;
      return unresolvedVolume(layout, supportRef, layout.levelIndex ?? 0, layout.levelCount ?? 1);
    }
    return { ...node, levelCount: chainTotals.get(rootOf(node.id)) ?? 1 };
  });

  return {
    buildable: diagnostics.every((entry) => entry.severity !== 'fatal') && volumes.every((volume) => volume.resolved),
    groundY,
    volumes,
    diagnostics,
  };
}