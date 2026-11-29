import * as fs from "fs";
import * as path from "path";
import { resolveAgentDir } from "./recognizer-spec-loader.js";

/** 产物中的一条帧解释（R3：TS 只读，禁本地推导终答/映射）。 */
export interface InterpretationKind {
  readonly class: string;
  readonly family: string;
  readonly presentation: string;
  readonly terminal: "none" | "when-last" | "always";
  readonly wire: string;
  readonly round: string;
  readonly ref: string;
  readonly csg: { readonly type: string; readonly slot: string };
  readonly constraints?: readonly string[];
}

/** 帧解释产物视图（`Config/generated/context-interpretation.generated.json`）。 */
export interface InterpretationDocument {
  readonly schema: string;
  readonly fingerprint: string;
  readonly agent: string;
  readonly kinds: Readonly<Record<string, InterpretationKind>>;
  readonly roundShape: Readonly<Record<string, string>>;
  readonly axes: Readonly<Record<string, readonly string[]>>;
}

/** 产物路径（位置单源 = C# `NodeDeclarationPaths.ContextInterpretation` 的相对副本）。 */
export function resolveInterpretationPath(agent: string): string {
  const configRoot = path.resolve(resolveAgentDir(agent), "..", "..");
  return path.join(configRoot, "generated", "context-interpretation.generated.json");
}

/**
 * 读取并校验产物（缺失 / schema 不符 / 缺 agent ⇒ 抛；禁回退第二套推导）。
 * 定位优先级：`CLINE_INTERPRETATION_ARTIFACT` > 声明相对路径。
 */
export function loadInterpretation(agent: string): InterpretationDocument {
  const override = process.env["CLINE_INTERPRETATION_ARTIFACT"];
  const filePath = override && override.trim().length > 0 ? override.trim() : resolveInterpretationPath(agent);
  if (!fs.existsSync(filePath)) {
    throw new Error(`帧解释产物缺失: ${filePath}（先跑 Usharp.Bundle interpretation）`);
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(fs.readFileSync(filePath, "utf-8"));
  } catch (err) {
    const message = err instanceof Error ? err.message : String(err);
    throw new Error(`帧解释产物解析失败: ${filePath} — ${message}`);
  }

  const root = parsed as {
    schema?: string;
    fingerprint?: string;
    agents?: Record<string, { kinds?: Record<string, InterpretationKind>; roundShape?: Record<string, string> }>;
    axes?: Record<string, string[]>;
  };
  if (root.schema !== "context-interpretation-v1") {
    throw new Error(`帧解释产物 schema 非法: ${String(root.schema)}（须 context-interpretation-v1）`);
  }
  if (!root.fingerprint) {
    throw new Error(`帧解释产物缺 fingerprint: ${filePath}`);
  }

  const agentNode = root.agents?.[agent];
  if (!agentNode || !agentNode.kinds) {
    throw new Error(`帧解释产物缺 agents.${agent}.kinds: ${filePath}`);
  }

  return {
    schema: root.schema,
    fingerprint: root.fingerprint,
    agent,
    kinds: agentNode.kinds,
    roundShape: agentNode.roundShape ?? {},
    axes: root.axes ?? {},
  };
}

/** 产物 `roundShape` → 校验器结构（D-09：轮次形状只读产物）。 */
export function interpretationRoundShape(doc: InterpretationDocument): {
  readonly required: readonly string[];
  readonly terminalCount: number;
  readonly ordered: string;
  readonly pairings: readonly { readonly from: string; readonly to: string; readonly by: string }[];
  readonly block: boolean;
} {
  const shape = doc.roundShape;
  const required = (shape["required"] ?? "")
    .split(/[,;]/)
    .map((s) => s.trim())
    .filter((s) => s.length > 0);

  const matched = /exactly\(\s*(\d+)\s*\)/i.exec(shape["terminal"] ?? "");
  const pairings: { from: string; to: string; by: string }[] = [];
  for (const part of (shape["pairings"] ?? "").split(/[,;]/)) {
    const pair = /(\S+)\s*⇄\s*(\S+)\s+by\s+(\S+)/.exec(part.trim());
    if (pair) pairings.push({ from: pair[1], to: pair[2], by: pair[3] });
  }

  return {
    required,
    terminalCount: matched ? Number(matched[1]) : 0,
    ordered: shape["ordered"] ?? "",
    pairings,
    block: (shape["default"] ?? "").toLowerCase() === "block",
  };
}
