/**
 * 部件模板 —— 引擎无关纯计算层。
 *
 * 模板是「可复用的一组内部节点 + 参数表 + 节点关系」：配方不逐个抄连接件、支腿、
 * 加强筋，而是引用一个模板 id 并绑定参数（长度、宽度、档数…），实例化时展开成
 * 一组带父子层级的放置记录。模板本身是纯数据，可 JSON 往返；实例化是纯函数，
 * 同参数同模板逐位一致。
 *
 * 约束描述（v1）：
 * - `parent`：节点挂到模板内另一节点，世界矩阵由父链提升。
 * - `mirror`：沿指定轴镜像（缩放取负），连接件随模板尺寸重算。
 * - 对齐 / 搭接 / 贴合作为约束类型枚举登记；具体几何吸附留待装配层第二版。
 */

import { mat4Compose, mat4Multiply, type Mat4 } from "../math/mat4.js";
import { quatFromEuler } from "../math/quat.js";
import { toVec3, vec3, type Vec3Input } from "../math/vec3.js";

/** 模板层错误：稳定 code，供上层门禁/诊断归类。 */
export class TemplateError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

export type ConstraintKind = "align" | "butt" | "fit" | "mirror";

/** 模板参数声明。 */
export interface TemplateParamDecl {
  readonly name: string;
  readonly type: "number" | "vec3" | "string" | "boolean";
  readonly default: unknown;
  readonly min?: number;
  readonly max?: number;
  readonly note?: string;
}

/** 模板内节点：相对父节点的局部变换 + 参数（可引用模板参数 `@param.name`）。 */
export interface TemplateNodeDecl {
  readonly id: string;
  readonly kind: string;
  readonly parent?: string;
  readonly transform: {
    readonly pos?: readonly [number, number, number];
    readonly rot?: readonly [number, number, number];
    readonly scale?: readonly [number, number, number];
  };
  readonly params?: Record<string, unknown>;
  readonly tags?: readonly string[];
  /** 约束列表；v1 仅 mirror 落地，其余登记类型供后续装配层消费。 */
  readonly constraints?: readonly {
    readonly kind: ConstraintKind;
    readonly axis?: "x" | "y" | "z";
    readonly target?: string;
  }[];
}

/** 部件模板：参数表 + 节点关系。 */
export interface PartTemplate {
  readonly id: string;
  readonly version: number;
  readonly params: readonly TemplateParamDecl[];
  readonly nodes: readonly TemplateNodeDecl[];
}

/** 实例化后的单个节点：局部矩阵 + 提升后的世界矩阵 + 解析参数。 */
export interface TemplateInstanceNode {
  readonly id: string;
  readonly kind: string;
  readonly parent?: string;
  readonly localMatrix: Mat4;
  readonly worldMatrix: Mat4;
  readonly params: Record<string, unknown>;
  readonly tags: readonly string[];
}

export interface TemplateInstance {
  readonly templateId: string;
  /** 模板参数绑定快照（参与缓存键）。 */
  readonly bindings: Readonly<Record<string, unknown>>;
  readonly nodes: readonly TemplateInstanceNode[];
}

function asNumber(value: unknown, name: string): number {
  if (typeof value !== "number" || !Number.isFinite(value)) {
    throw new TemplateError("template/param-invalid", `参数 ${name} 必须是数字`, { name, value });
  }
  return value;
}

/** 解析模板参数：缺省取默认，数字按 min/max 校验（越界报错，不静默钳制）。 */
function resolveBindings(
  template: PartTemplate,
  bindings: Readonly<Record<string, unknown>>,
): Record<string, unknown> {
  const resolved: Record<string, unknown> = {};
  for (const param of template.params) {
    const value = bindings[param.name] ?? param.default;
    if (param.type === "number") {
      const num = asNumber(value, param.name);
      if (param.min !== undefined && num < param.min) {
        throw new TemplateError("template/param-out-of-range", `参数 ${param.name}=${num} 小于下限 ${param.min}`, { name: param.name, value: num });
      }
      if (param.max !== undefined && num > param.max) {
        throw new TemplateError("template/param-out-of-range", `参数 ${param.name}=${num} 大于上限 ${param.max}`, { name: param.name, value: num });
      }
      resolved[param.name] = num;
    } else {
      resolved[param.name] = value;
    }
  }
  return resolved;
}

/** 替换参数引用 `@param.name`；非引用原样返回。 */
function substitute(value: unknown, bindings: Record<string, unknown>): unknown {
  if (typeof value === "string" && value.startsWith("@param.")) {
    const name = value.slice("@param.".length);
    if (!(name in bindings)) {
      throw new TemplateError("template/unknown-param", `模板引用了未绑定参数: ${name}`, { name });
    }
    return bindings[name];
  }
  if (Array.isArray(value)) return value.map((item) => substitute(item, bindings));
  if (value !== null && typeof value === "object") {
    const out: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value)) out[key] = substitute(item, bindings);
    return out;
  }
  return value;
}

function nodeLocalMatrix(node: TemplateNodeDecl): Mat4 {
  const pos = toVec3(node.transform.pos as Vec3Input | undefined);
  const rot = quatFromEuler(node.transform.rot);
  const scaleVec = toVec3(node.transform.scale as Vec3Input | undefined, 1);
  // mirror 约束沿指定轴把缩放取负。
  let scale = scaleVec;
  for (const constraint of node.constraints ?? []) {
    if (constraint.kind === "mirror" && constraint.axis) {
      const index = constraint.axis === "x" ? 0 : constraint.axis === "y" ? 1 : 2;
      const arr = [scale.x, scale.y, scale.z] as [number, number, number];
      arr[index] = -Math.abs(arr[index] ?? 1);
      scale = vec3(arr[0], arr[1], arr[2]);
    }
  }
  return mat4Compose(pos, rot, scale);
}

/**
 * 实例化模板：校验参数 → 展开节点 → 按父链提升世界矩阵。
 * 纯函数：不读时间/随机/环境，同模板同绑定逐位一致。
 */
export function instantiateTemplate(
  template: PartTemplate,
  bindings: Readonly<Record<string, unknown>> = {},
): TemplateInstance {
  const resolved = resolveBindings(template, bindings);

  // 父子引用必须指向模板内节点，先建 id 索引。
  const ids = new Set(template.nodes.map((node) => node.id));
  for (const node of template.nodes) {
    if (node.parent !== undefined && !ids.has(node.parent)) {
      throw new TemplateError("template/parent-missing", `节点 ${node.id} 的父节点 ${node.parent} 不存在`, {
        id: node.id,
        parent: node.parent,
      });
    }
  }

  const locals = new Map<string, Mat4>();
  for (const node of template.nodes) locals.set(node.id, nodeLocalMatrix(node));

  const instances: TemplateInstanceNode[] = [];
  const world = new Map<string, Mat4>();

  const resolveWorld = (node: TemplateNodeDecl): Mat4 => {
    const local = locals.get(node.id) as Mat4;
    if (!node.parent) return local;
    if (!world.has(node.parent)) {
      const parentDecl = template.nodes.find((n) => n.id === node.parent);
      if (parentDecl) world.set(node.parent, resolveWorld(parentDecl));
    }
    return mat4Multiply(world.get(node.parent) as Mat4, local);
  };

  for (const node of template.nodes) {
    const params: Record<string, unknown> = {};
    for (const [key, value] of Object.entries(node.params ?? {})) {
      params[key] = substitute(value, resolved);
    }
    const worldMatrix = resolveWorld(node);
    world.set(node.id, worldMatrix);
    instances.push({
      id: node.id,
      kind: node.kind,
      parent: node.parent,
      localMatrix: locals.get(node.id) as Mat4,
      worldMatrix,
      params,
      tags: node.tags ?? [],
    });
  }

  return { templateId: template.id, bindings: resolved, nodes: instances };
}
