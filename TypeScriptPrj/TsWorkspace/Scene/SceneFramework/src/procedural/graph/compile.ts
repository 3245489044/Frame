/**
 * 材质图编译：校验 → 依赖拓扑排序 → 寄存器分配 → 可执行步骤表。
 *
 * 编译期一次完成所有字符串引用解析与常量池去重；求值期只剩寄存器读写，
 * 不解析引用、不查表、不分配临时对象（除输入参数小数组）。
 * 失败不抛异常：返回 issues 列表，由 resolveSurface 归到 `surface/graph-invalid`。
 */

import { GRAPH_OPS } from "./ops.js";
import type {
  CompiledGraph,
  CompiledStep,
  GraphCompileResult,
  GraphInputValue,
  GraphOutputChannel,
  GraphValue,
  MaterialGraphDecl,
} from "./types.js";

const OUTPUT_CHANNELS: readonly GraphOutputChannel[] = ["baseColor", "roughness", "metalness", "height", "ao"];

const ID_PATTERN = /^[A-Za-z0-9_/-]+$/;

/** 输出槽中性缺省：baseColor 必填，其余缺省按此常量。 */
const OUTPUT_DEFAULTS: Readonly<Record<Exclude<GraphOutputChannel, "baseColor">, GraphValue>> = Object.freeze({
  roughness: 0.5,
  metalness: 0,
  height: 0.5,
  ao: 1,
});

interface ParsedRef {
  readonly nodeId: string;
  readonly output: string;
}

/** 解析 `"nodeId.outName"`：按最后一个 `.` 切分；节点 id 不得含 `.`。 */
export function parseGraphRef(ref: string): ParsedRef | null {
  const dot = ref.lastIndexOf(".");
  if (dot <= 0 || dot === ref.length - 1) return null;
  return { nodeId: ref.slice(0, dot), output: ref.slice(dot + 1) };
}

function isInlineValue(value: unknown): value is number | readonly number[] {
  if (typeof value === "number") return Number.isFinite(value);
  return Array.isArray(value) && value.every((n) => typeof n === "number" && Number.isFinite(n));
}

class RegisterPool {
  readonly initial: (GraphValue | undefined)[] = [undefined];
  private readonly constIndex = new Map<string, number>();

  alloc(): number {
    this.initial.push(undefined);
    return this.initial.length - 1;
  }

  define(reg: number, value: GraphValue | undefined): void {
    this.initial[reg] = value;
  }

  constant(value: GraphValue | undefined): number {
    if (value === undefined) return 0;
    const key = Array.isArray(value) ? `v:${value.join(",")}` : `n:${String(value)}`;
    const existing = this.constIndex.get(key);
    if (existing !== undefined) return existing;
    const reg = this.alloc();
    this.initial[reg] = Array.isArray(value) ? [...value] : value;
    this.constIndex.set(key, reg);
    return reg;
  }
}

/**
 * 编译材质图。返回程序或稳定 issue 列表：
 * - `graph/nodes-empty`、`graph/node-invalid`、`graph/node-id-invalid`、`graph/node-id-duplicate`
 * - `graph/unknown-op`、`graph/input-ref-invalid`、`graph/input-node-missing`、`graph/input-output-missing`
 * - `graph/cycle`、`graph/output-missing`、`graph/output-ref-invalid`、`graph/unsupported-space`
 */
export function compileMaterialGraph(graph: MaterialGraphDecl | undefined): GraphCompileResult {
  const issues: string[] = [];
  if (!graph || !Array.isArray(graph.nodes) || graph.nodes.length === 0) {
    return { ok: false, issues: ["graph/nodes-empty: 图缺少 nodes 或为空"] };
  }

  const nodeById = new Map<string, MaterialGraphDecl["nodes"][number]>();
  for (let i = 0; i < graph.nodes.length; i++) {
    const node = graph.nodes[i];
    if (!node || typeof node !== "object" || typeof node.op !== "string") {
      issues.push(`graph/node-invalid: nodes[${i}] 不是合法节点`);
      continue;
    }
    if (typeof node.id !== "string" || !ID_PATTERN.test(node.id)) {
      issues.push(`graph/node-id-invalid: nodes[${i}] id 非法 "${String(node.id)}"`);
      continue;
    }
    if (nodeById.has(node.id)) {
      issues.push(`graph/node-id-duplicate: 节点 id 重复 ${node.id}`);
      continue;
    }
    if (!Object.prototype.hasOwnProperty.call(GRAPH_OPS, node.op)) {
      issues.push(`graph/unknown-op: 节点 ${node.id} 使用未知算子 ${node.op}`);
      continue;
    }
    if (node.op === "coord") {
      const space = node.params?.space;
      if (space !== undefined && space !== "uv" && space !== "object" && space !== "world") {
        issues.push(`graph/unsupported-space: 节点 ${node.id} coord.space=${String(space)}（支持 uv / object / world）`);
      }
    }
    nodeById.set(node.id, node);
  }
  if (issues.length > 0) return { ok: false, issues };

  // 依赖图 + 拓扑排序（DFS 后序 → 依赖在前）。
  const deps = new Map<string, string[]>();
  for (const node of nodeById.values()) {
    const list: string[] = [];
    for (const [inputName, raw] of Object.entries(node.inputs ?? {})) {
      if (typeof raw !== "string") {
        if (!isInlineValue(raw)) issues.push(`graph/input-ref-invalid: 节点 ${node.id}.${inputName} 不是引用或常量`);
        continue;
      }
      const ref = parseGraphRef(raw);
      if (!ref) {
        issues.push(`graph/input-ref-invalid: 节点 ${node.id}.${inputName} 引用 "${raw}" 格式非法`);
        continue;
      }
      const target = nodeById.get(ref.nodeId);
      if (!target) {
        issues.push(`graph/input-node-missing: 节点 ${node.id}.${inputName} 引用未知节点 ${ref.nodeId}`);
        continue;
      }
      const opDef = GRAPH_OPS[target.op];
      if (!opDef.outputs.includes(ref.output)) {
        issues.push(`graph/input-output-missing: 节点 ${node.id}.${inputName} 引用 ${raw} 输出不存在`);
        continue;
      }
      if (!list.includes(ref.nodeId)) list.push(ref.nodeId);
    }
    deps.set(node.id, list);
  }
  if (issues.length > 0) return { ok: false, issues };

  const order: string[] = [];
  const state = new Map<string, 0 | 1 | 2>();
  let cycle = false;
  const visit = (id: string): void => {
    const st = state.get(id) ?? 0;
    if (st === 2) return;
    if (st === 1) {
      cycle = true;
      return;
    }
    state.set(id, 1);
    for (const dep of deps.get(id) ?? []) visit(dep);
    state.set(id, 2);
    order.push(id);
  };
  for (const id of nodeById.keys()) visit(id);
  if (cycle) return { ok: false, issues: ["graph/cycle: 图存在环依赖"] };

  const pool = new RegisterPool();
  const outRegsByNode = new Map<string, Map<string, number>>();
  const steps: CompiledStep[] = [];

  for (const id of order) {
    const node = nodeById.get(id)!;
    const opDef = GRAPH_OPS[node.op];
    const outRegs = new Map<string, number>();
    const outRegList: number[] = [];
    for (const outName of opDef.outputs) {
      const reg = pool.alloc();
      outRegs.set(outName, reg);
      outRegList.push(reg);
    }
    const inRegs: number[] = [];
    for (const inputName of opDef.inputs) {
      const raw: GraphInputValue | undefined = node.inputs?.[inputName];
      if (raw === undefined) {
        inRegs.push(0);
      } else if (typeof raw === "string") {
        const ref = parseGraphRef(raw)!;
        inRegs.push(outRegsByNode.get(ref.nodeId)!.get(ref.output)!);
      } else {
        inRegs.push(pool.constant(raw));
      }
    }
    outRegsByNode.set(id, outRegs);
    steps.push({
      id,
      op: node.op,
      inRegs,
      outRegs: outRegList,
      params: { ...(node.params ?? {}) },
    });
  }

  const outputs: Record<GraphOutputChannel, number> = { baseColor: 0, roughness: 0, metalness: 0, height: 0, ao: 0 };
  const declared = (graph.outputs ?? {}) as Partial<Record<GraphOutputChannel, GraphInputValue>>;
  for (const channel of OUTPUT_CHANNELS) {
    const raw = declared[channel];
    if (raw === undefined) {
      if (channel === "baseColor") issues.push("graph/output-missing: 缺少必填输出槽 baseColor");
      else outputs[channel] = pool.constant(OUTPUT_DEFAULTS[channel]);
      continue;
    }
    if (typeof raw === "string") {
      const ref = parseGraphRef(raw);
      if (!ref) {
        issues.push(`graph/output-ref-invalid: 输出 ${channel} 引用 "${raw}" 格式非法`);
        continue;
      }
      const reg = outRegsByNode.get(ref.nodeId)?.get(ref.output);
      if (reg === undefined) {
        issues.push(`graph/output-ref-invalid: 输出 ${channel} 引用 ${raw} 不存在`);
        continue;
      }
      outputs[channel] = reg;
    } else if (isInlineValue(raw)) {
      outputs[channel] = pool.constant(raw);
    } else {
      issues.push(`graph/output-ref-invalid: 输出 ${channel} 不是引用或常量`);
    }
  }
  if (issues.length > 0) return { ok: false, issues };

  const program: CompiledGraph = {
    steps,
    registerCount: pool.initial.length,
    initial: pool.initial,
    outputs,
  };
  return { ok: true, program, issues };
}