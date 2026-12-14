/**
 * `DiagnosticPort` 的框架适配器：薄包 scene-framework 的 `DiagnosticBag`。
 * 接入域直接复用现有 bag，不必另写诊断收集逻辑。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import type { DiagnosticMeta, DiagnosticPort } from "./ports.js";

export class BagDiagnosticPort implements DiagnosticPort {
  constructor(private readonly bag: DiagnosticBag) {}

  error(code: string, message: string, meta?: DiagnosticMeta): void {
    this.bag.error(code, message, meta ?? {});
  }

  warning(code: string, message: string, meta?: DiagnosticMeta): void {
    this.bag.warning(code, message, meta ?? {});
  }

  info(code: string, message: string, meta?: DiagnosticMeta): void {
    this.bag.info(code, message, meta ?? {});
  }

  merge(diagnostics: readonly Diagnostic[] | undefined): void {
    this.bag.merge(diagnostics);
  }

  get hasErrors(): boolean {
    return this.bag.hasErrors;
  }

  toArray(): readonly Diagnostic[] {
    return this.bag.toArray();
  }
}
