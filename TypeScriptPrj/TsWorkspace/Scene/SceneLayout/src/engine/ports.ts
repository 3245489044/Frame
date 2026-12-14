/**
 * 通用编排内核的外部端口：诊断通道与随机作用域。
 *
 * 本层不认识任何领域语义：诊断码、流名、严重度归属都由接入域提供；
 * 内核只定义通道形状。实现可薄包 scene-framework 的 `DiagnosticBag` 与域侧 RNG 作用域。
 */

import type { Diagnostic, Rng } from "scene-framework";

/** 诊断元信息：路径与可选附加字段，由接入域解释。 */
export type DiagnosticMeta = {
  readonly path?: string;
  readonly [key: string]: unknown;
};

/**
 * 诊断通道：分级收集，不抛异常。
 * 与框架 `DiagnosticBag` 形状对齐，接入域可直接包一层适配器。
 */
export interface DiagnosticPort {
  error(code: string, message: string, meta?: DiagnosticMeta): void;
  warning(code: string, message: string, meta?: DiagnosticMeta): void;
  info(code: string, message: string, meta?: DiagnosticMeta): void;
  merge(diagnostics: readonly Diagnostic[] | undefined): void;
  readonly hasErrors: boolean;
  toArray(): readonly Diagnostic[];
}

/**
 * 随机作用域端口：按路径派生互不干扰的序列。
 * 同一路径必须返回同一实例（纯函数派生 + 缓存），与调用顺序无关。
 */
export interface RandomPort {
  /** 取该路径的 RNG；不传 child 时取当前作用域路径本身。 */
  at(path?: string): Rng;
  /** 派生子作用域。 */
  scope(child: string | number): RandomPort;
}
