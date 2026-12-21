/**
 * 统一属性契约的注册表桥（SceneBake → SceneFramework · `ir/schema`）。
 *
 * 唯一声明源仍然是 `content/props/<kind>.ts` 的 `schema.params`（每个 kind 在自己的模块里声明一次）；
 * 本模块把它一次性投影成结构化的 `PropSchemaRegistry`（`PropField` + `FieldType`），
 * 供审计、文档、行码镜像对拍等消费方共用，不再让每个消费方各自解析类型描述串。
 */

import { PropSchemaRegistry, legacySchemaToPropSchema, type PropSchema } from "scene-framework";
import type { PropParamSchema } from "../content/props/shared.js";

/** 只需结构化形状，避免与 content/props 产生运行时循环依赖。 */
export interface LegacySchemaLike {
  readonly kind: string;
  readonly params: readonly { readonly name: string; readonly type: string; readonly note?: string }[];
}

/** 由内置 schema 列表构造注册表（重复 kind 显式报错）。 */
export function createPropSchemaRegistry(schemas: readonly LegacySchemaLike[]): PropSchemaRegistry {
  const registry = new PropSchemaRegistry();
  for (const schema of schemas) registry.register(legacySchemaToPropSchema(schema));
  return registry;
}

const cache = new WeakMap<readonly PropParamSchema[], PropSchemaRegistry>();

/** 同一份 `schemas` 数组只投影一次（内容相同但数组不同则重新投影，避免跨测试污染）。 */
export function propSchemaRegistryOf(schemas: readonly PropParamSchema[]): PropSchemaRegistry {
  const cached = cache.get(schemas);
  if (cached) return cached;
  const registry = createPropSchemaRegistry(schemas);
  cache.set(schemas, registry);
  return registry;
}

/** 取某个 kind 的结构化 schema（诊断/文档/测试用）。 */
export function propSchemaOf(schemas: readonly PropParamSchema[], kind: string): PropSchema | undefined {
  return propSchemaRegistryOf(schemas).get(kind);
}