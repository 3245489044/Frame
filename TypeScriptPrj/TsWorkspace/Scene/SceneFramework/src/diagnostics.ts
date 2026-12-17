/**
 * 诊断模型：所有未命中、非法声明、反解失败都通过 Diagnostic 报告，
 * 不允许静默兜底。严重度只用于区分“阻断产出”与“提示”。
 */

export type DiagnosticSeverity = "error" | "warning" | "info";

export interface Diagnostic {
  severity: DiagnosticSeverity;
  /** 稳定错误码，供测试与工具链匹配。 */
  code: string;
  message: string;
  /** 产生诊断的阶段 / 管线段键，便于审计定位。 */
  stage?: string;
  /** 声明内的路径，如 `nodes[2]`、`locs.dock.gate`。 */
  path?: string;
  loc?: string;
  nodeId?: string;
  anchorId?: string;
  placementId?: string;
}

/** 框架内置错误码。自定义 LocProvider 可返回自己的 code。 */
export const DiagnosticCode = {
  SceneIdEmpty: "decl/scene-id-empty",
  SceneVersionInvalid: "decl/scene-version-invalid",

  NodeIdEmpty: "decl/node-id-empty",
  DuplicateNodeId: "decl/duplicate-node-id",
  NodeLocEmpty: "decl/node-loc-empty",
  NodeKindEmpty: "decl/node-kind-empty",
  ColliderSizeInvalid: "decl/collider-size-invalid",
  NodeSlotInvalid: "decl/node-slot-invalid",

  AnchorIdEmpty: "decl/anchor-id-empty",
  DuplicateAnchorId: "decl/duplicate-anchor-id",
  AnchorLocEmpty: "decl/anchor-loc-empty",

  PlacementIdEmpty: "decl/placement-id-empty",
  DuplicatePlacementId: "decl/duplicate-placement-id",
  PlacementTransformMissing: "decl/placement-transform-missing",
  PlacementParentMissing: "decl/placement-parent-missing",
  PlacementParentCycle: "decl/placement-parent-cycle",

  LocEmpty: "decl/loc-empty",
  LocAmbiguous: "decl/loc-ambiguous",
  LocUnknownMatrix: "decl/loc-unknown-matrix",
  LocUnknownPlacement: "decl/loc-unknown-placement",

  LocUnresolved: "loc/unresolved",
  LocNoPlacements: "loc/no-placements",
  LocDuplicatePlacementRef: "loc/duplicate-placement-ref",

  PlanUnknownLoc: "plan/unknown-loc",
  PlanNoPlacements: "plan/no-placements",
} as const;

export type DiagnosticCodeName = (typeof DiagnosticCode)[keyof typeof DiagnosticCode];

export class DiagnosticBag {
  readonly items: Diagnostic[] = [];

  push(diagnostic: Diagnostic): void {
    this.items.push(diagnostic);
  }

  merge(diagnostics: readonly Diagnostic[] | undefined): void {
    if (!diagnostics) return;
    for (const diagnostic of diagnostics) this.items.push(diagnostic);
  }

  error(code: string, message: string, meta: Omit<Diagnostic, "severity" | "code" | "message"> = {}): void {
    this.items.push({ severity: "error", code, message, ...meta });
  }

  warning(code: string, message: string, meta: Omit<Diagnostic, "severity" | "code" | "message"> = {}): void {
    this.items.push({ severity: "warning", code, message, ...meta });
  }

  info(code: string, message: string, meta: Omit<Diagnostic, "severity" | "code" | "message"> = {}): void {
    this.items.push({ severity: "info", code, message, ...meta });
  }

  get hasErrors(): boolean {
    return this.items.some((item) => item.severity === "error");
  }

  get errors(): Diagnostic[] {
    return this.items.filter((item) => item.severity === "error");
  }

  toArray(): Diagnostic[] {
    return [...this.items];
  }
}
