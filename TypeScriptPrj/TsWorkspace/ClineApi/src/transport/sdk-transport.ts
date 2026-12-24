/**
 * SdkTransport — 基于 @cline/sdk (ClineCore) 的框架级调用通道
 *
 * prompt 以 API 参数（StartSessionInput.prompt）直接传递，
 * 彻底规避 cline Windows 二进制对非 ASCII argv 的解析 bug，
 * 并原生获得 sessionId / 会话恢复能力。
 *
 * 事件流映射：
 *   CoreSessionEvent (chunk/agent_event/status/ended)
 *     → ClineMessage（say/ask）聚合 + ClineRunResult
 */

import * as fs from "fs";
import * as path from "path";
// 仅类型引用（编译期擦除）：sink 由入口 preload 安装后注入，本模块不再自建/patch（唯一入口 = sink-preload）。
import type { AgentSinkHost } from "fs-sink";
import type { AgentStorageHost } from "agent-storage";
import { resolveClineDataRoot } from "../runtime/cline-data-root.js";

// 仅保留类型导入（编译期擦除，无运行时副作用）。值（ClineCore / getClineDefaultSystemPrompt）
// 一律经 loadSdk() 惰性加载，避免 cli.ts 顶层 import 触发 SDK 模块加载/本地后端初始化副作用，
// 从而拖住 version/config 等非 LLM 命令（根因见 docs/analysis/2026/8/8.7）。
import type { CoreSessionEvent, Llms, RuntimeHost } from "@cline/sdk";

import type { ClineMessage, ClineOutputState, ClineRunOptions, ClineRunResult, ClineRunResultMeta, ClineResultSource } from "../types.js";
import { loadConfig, type ClineApiConfig } from "../config.js";
import { getProviderCredential, resolveProjectRoot } from "../credentials.js";
import { RecognizerEngine, type RecognizedNode } from "../recognize/recognizer-engine.js";
import { loadRecognizerSpec, resolveRecognizerSpecPath } from "../recognize/recognizer-spec-loader.js";
import { toRecognizerFrames } from "../recognize/event-projection.js";
import { createAgentTools, type AgentToolCallResult } from "./agent-tools.js";
import { createWorkspaceTools, readResolvedRunBudget, resolveEffectiveMaxIterations, resolveWorkspaceToolBudget, type ToolBudgetStats, type WorkingSetController, type WorkspaceToolLike } from "./workspace-tools.js";
import { createDocumentTools } from "./document-tools.js";
import { readEffectiveRuntimePolicy } from "./runtime-policy.js";
import { buildWorkspacePromptSection, resolveWorkspaceRoot } from "./workspace-root.js";
import { buildIsolatedClineStartOptions, CLINE_SESSION_ISOLATION, isolateClineSessionConfig } from "./session-isolation.js";

/** ClineCore 内部 host（类型声明为 private，运行时存在） */
type ClineCoreWithHost = import("@cline/sdk").ClineCore & { host: RuntimeHost };

/** history 等无显式超时的管理命令，初始化阶段默认硬超时（ms）。 */
const DEFAULT_INIT_TIMEOUT_MS = 15000;

/** 超时后真正取消底层请求：abort 的宽限（中断当前工具/请求，保留会话）。 */
const ABORT_GRACE_MS = 5000;
/** abort 宽限内仍未结算 → stop 的宽限（终止会话，确保底层不再空转）。 */
const STOP_GRACE_MS = 5000;

/** 给任意 promise 套上有界等待：超时即 reject，绝不把取消动作本身再变成新的挂起。 */
function withBoundedWait<T>(promise: Promise<T>, timeoutMs: number, label: string): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(`${label} 超过 ${timeoutMs}ms`)), timeoutMs);
    promise.then(
      (value) => { clearTimeout(timer); resolve(value); },
      (err) => { clearTimeout(timer); reject(err); }
    );
  });
}

/**
 * 工具循环最大迭代数缺省值（LLM 回合数）。
 * 优先级：payload（options.maxIterations，C# 配置 Agents.<name>.MaxIterations / Llm.MaxIterations 下发）> 本默认。
 * 本常量是 daemon 侧唯一缺省来源（此前为 sessionConfig 内联字面量 5 → 多步骤写码任务撞顶）。
 * 取 30：真实写码任务（读码→改多文件→跑验证）通常需要 10~30 个 LLM 回合；30 与 C# 侧随仓配置同值，
 * 避免「C# 未下发时静默回落到一个更紧的上限」。整轮绝对超时仍由框架预算（ClineCallCap 5min / 循环预算）兜底。
 */
export const DEFAULT_MAX_ITERATIONS = 30;

/** 自动 compaction 保留的最近上下文 token 数（basic 策略本地折叠，不额外调用 LLM）。 */
export const DEFAULT_COMPACTION_PRESERVE_RECENT_TOKENS = 12000;

function resolvePreserveRecentTokens(): number {
  const raw = process.env["CLINE_COMPACTION_PRESERVE_RECENT_TOKENS"];
  const value = raw ? Number.parseInt(raw, 10) : Number.NaN;
  return Number.isFinite(value) && value > 0 ? value : DEFAULT_COMPACTION_PRESERVE_RECENT_TOKENS;
}

/** 解析本次调用的工具循环迭代上限（显式 resolvedBudget > payload 配置 > resolved 默认 > env > 默认）。 */
function resolveMaxIterations(options: Pick<ClineRunOptions, "maxIterations">): number {
  return resolveEffectiveMaxIterations(options.maxIterations);
}

/**
 * 归因头（P0 身份贯穿）：taskKey/runId/sessionId/round → ClineApi → LlmGate。
 * 同时发送 X-Agent-*（设计契约）与 X-Llm-*（LlmGate 既有读取面），旧 Gate 也能按任务归集。
 */
export function buildAttributionHeaders(
  options: Pick<ClineRunOptions, "taskKey" | "runId" | "sessionId" | "round" | "route">
): Record<string, string> {
  const headers: Record<string, string> = {};
  const taskKey = typeof options.taskKey === "string" ? options.taskKey.trim() : "";
  const runId = typeof options.runId === "string" ? options.runId.trim() : "";
  const sessionId = typeof options.sessionId === "string" ? options.sessionId.trim() : "";
  if (taskKey) {
    headers["X-Agent-Task-Key"] = taskKey;
    headers["X-Llm-Task"] = taskKey;
  }
  if (runId) {
    headers["X-Agent-Run-Id"] = runId;
    headers["X-Llm-Run"] = runId;
  }
  // 框架会话键（taskKey）在无 SDK session 时用于会话维度归集；有显式 session 时优先。
  const attributionSession = sessionId || taskKey;
  if (attributionSession) {
    headers["X-Agent-Session-Id"] = attributionSession;
    headers["X-Llm-Session"] = attributionSession;
  }
  if (typeof options.round === "number" && Number.isFinite(options.round) && options.round >= 0) {
    headers["X-Agent-Round"] = String(options.round);
    headers["X-Llm-Round"] = String(options.round);
  }
  headers["X-Agent-Caller"] = "cline-api";
  // 调用语义：Cline 工具循环统一归为 agent.cline，Gateway 按其 CallKindDefaults 选路由（默认 chat.default）。
  headers["X-Agent-Call-Kind"] = "agent.cline";
  headers["X-Llm-Call-Kind"] = "agent.cline";
  const route = typeof options.route === "string" ? options.route.trim() : "";
  if (route) {
    headers["X-Agent-Route"] = route;
    headers["X-Llm-Route"] = route;
  }
  // 运行级 LlmGate 预算声明（由 C# resolvedBudget 派生；服务端按全局上限取更严格者）。
  const llmBudgetHeaders: Array<[string, string]> = [
    ["AGENT_TOOL_LLM_MAX_RUN_COST_USD", "X-Agent-Max-Run-Cost-Usd"],
    ["AGENT_TOOL_LLM_MAX_RUN_TOKENS", "X-Agent-Max-Run-Tokens"],
    ["AGENT_TOOL_LLM_MAX_INPUT_CHARS_PER_CALL", "X-Agent-Max-Input-Chars"],
    ["AGENT_TOOL_LLM_HOLD_COST_USD", "X-Agent-Hold-Cost-Usd"],
    ["AGENT_TOOL_LLM_HOLD_TIMEOUT_MS", "X-Agent-Hold-Timeout-Ms"],
  ];
  for (const [envName, headerName] of llmBudgetHeaders) {
    const value = process.env[envName];
    if (value && value.trim()) headers[headerName] = value.trim();
  }
  const holdMode = (process.env.AGENT_TOOL_LLM_ON_HOLD_TIMEOUT ?? "").trim();
  if (holdMode === "fail-fast") headers["X-Agent-Hold-Mode"] = "fail-fast";
  const holdUnknown = (process.env.AGENT_TOOL_LLM_HOLD_UNKNOWN_MODEL ?? "").trim();
  if (holdUnknown === "1" || holdUnknown === "true") headers["X-Agent-Hold-Unknown-Model"] = "true";
  else if (holdUnknown === "0" || holdUnknown === "false") headers["X-Agent-Hold-Unknown-Model"] = "false";
  return headers;
}

function envBudgetPct(name: string, fallback: number): number {
  const raw = process.env[name];
  const parsed = raw ? Number.parseInt(raw, 10) : Number.NaN;
  return Number.isFinite(parsed) && parsed > 0 && parsed < 100 ? parsed : fallback;
}

/** 预算软阈值（默认 70/85/95；C# 阶段预算协调器可通过 env 下发覆盖）。 */
export const BUDGET_SOFT_LIMIT_PCT = {
  compress: envBudgetPct("AGENT_TOOL_BUDGET_COMPRESS_PCT", 70),
  restrict: envBudgetPct("AGENT_TOOL_BUDGET_RESTRICT_PCT", 85),
  partial: envBudgetPct("AGENT_TOOL_BUDGET_STOP_PCT", 95),
} as const;

export interface BudgetQuotaSnapshot {
  useTokensLimit?: number | null;
  useTokensUsed?: number | null;
  useCostUsdLimit?: number | null;
  useCostUsdUsed?: number | null;
  // deprecated legacy aliases (fallback for old gate)
  taskTokensLimit?: number | null;
  taskTokensUsed?: number | null;
  taskCostUsdLimit?: number | null;
  taskCostUsdUsed?: number | null;
}

/** 计算当前预算使用比例（优先 use 字段，回退 task 旧字段；取 token 与 cost 较大者；无上下文返回 null）。 */
export function computeBudgetRatio(quota: BudgetQuotaSnapshot): { ratio: number; kind: string } | null {
  const ratios: Array<{ ratio: number; kind: string }> = [];
  const tokenLimit = typeof quota.useTokensLimit === "number" ? quota.useTokensLimit : quota.taskTokensLimit;
  const tokenUsed = typeof quota.useTokensUsed === "number" ? quota.useTokensUsed : quota.taskTokensUsed;
  const tokenKind = typeof quota.useTokensLimit === "number" ? "use_tokens" : "task_tokens";
  if (typeof tokenLimit === "number" && tokenLimit > 0 && typeof tokenUsed === "number" && tokenUsed >= 0) {
    ratios.push({ ratio: tokenUsed / tokenLimit, kind: tokenKind });
  }
  const costLimit = typeof quota.useCostUsdLimit === "number" ? quota.useCostUsdLimit : quota.taskCostUsdLimit;
  const costUsed = typeof quota.useCostUsdUsed === "number" ? quota.useCostUsdUsed : quota.taskCostUsdUsed;
  const costKind = typeof quota.useCostUsdLimit === "number" ? "use_cost" : "task_cost";
  if (typeof costLimit === "number" && costLimit > 0 && typeof costUsed === "number" && costUsed >= 0) {
    ratios.push({ ratio: costUsed / costLimit, kind: costKind });
  }
  if (ratios.length === 0) return null;
  ratios.sort((a, b) => b.ratio - a.ratio);
  return ratios[0];
}

export function resolveBudgetLevel(ratio: number): 0 | 70 | 85 | 95 {
  if (ratio >= BUDGET_SOFT_LIMIT_PCT.partial / 100) return 95;
  if (ratio >= BUDGET_SOFT_LIMIT_PCT.restrict / 100) return 85;
  if (ratio >= BUDGET_SOFT_LIMIT_PCT.compress / 100) return 70;
  return 0;
}

export interface BudgetControlSnapshot {
  action?: string;
  level?: number;
  ratio?: number;
  phase?: string;
  stopReason?: string;
  message?: string;
  finalizeRequired?: boolean;
  denyTools?: boolean;
}

/** 读取 C# 阶段预算协调器写入的软控制信号（restrict/stop/compress）。 */
export function readBudgetControlSnapshot(filePath?: string): BudgetControlSnapshot | null {
  const file = filePath ?? process.env["AGENT_TOOL_BUDGET_CONTROL_FILE"];
  if (!file) return null;
  try {
    if (!fs.existsSync(file)) return null;
    const raw = JSON.parse(fs.readFileSync(file, "utf-8")) as BudgetControlSnapshot;
    return raw && typeof raw === "object" ? raw : null;
  } catch {
    return null;
  }
}

function resolveGateQuotaUrl(baseUrl: string | undefined, taskKey: string): string | undefined {
  if (!baseUrl || !taskKey) return undefined;
  try {
    const parsed = new URL(baseUrl);
    const host = parsed.hostname.toLowerCase();
    const loopback = host === "127.0.0.1" || host === "localhost" || host === "::1" || host === "[::1]";
    if (!loopback) return undefined;
    return `${parsed.origin}/api/gate/quota?taskKey=${encodeURIComponent(taskKey)}`;
  } catch {
    return undefined;
  }
}

/**
 * system 角色合成（唯一实现）：我们的 L0 底座在前，SDK 默认提示在后（保留 SDK 要求的完整默认上下文）。
 * 空我们的 → 仅默认（零回归）；空默认 → 仅我们的。
 */
export function composeSystemPrompt(
  sdkDefault: string,
  ours: string | undefined
): string {
  const l0 = typeof ours === "string" ? ours.trim() : "";
  return l0 ? `${l0}\n\n${sdkDefault}` : sdkDefault;
}

/**
 * 传输层阶段追踪（--trace）：向 stderr 流式打阶段标记，不污染 stdout 的最终 JSON。
 * C# 侧（ClineClient.RunNodeAsync）增量捕获 stderr，超时时 dump 尾部，
 * 从而定位「卡在哪个阶段」（SDK 加载 / ClineCore 初始化 / core.start / API 请求）。
 * 格式: [cline-trace] <ts> <stage> [<json detail>]
 */
function trace(enabled: boolean | undefined, stage: string, detail?: unknown): void {
  if (!enabled) return;
  const extra = detail === undefined ? "" : ` ${JSON.stringify(detail)}`;
  process.stderr.write(`[cline-trace] ${Date.now()} ${stage}${extra}\n`);
}

/** 掩码敏感字段（apiKey/baseUrl 等），用于阶段追踪日志。 */
function maskSecret(value?: string): string {
  if (!value) return "(空)";
  if (value.length <= 8) return "****";
  return `${value.slice(0, 4)}...${value.slice(-4)}`;
}

/** 惰性加载 @cline/sdk —— 仅真实 LLM 调用路径才触发 SDK 模块加载与本地后端初始化副作用。
 *  模块级缓存：run() 与 ensureCore() 复用同一 import()（消除二次独立 import，S5）。 */
let sdkPromise: Promise<typeof import("@cline/sdk")> | undefined;
function loadSdk(): Promise<typeof import("@cline/sdk")> {
  return (sdkPromise ??= import("@cline/sdk"));
}

/** 读取 @cline/sdk 版本 */
export function readSdkVersion(): string {
  try {
    const pkgPath = path.join(resolveProjectRoot(), "node_modules", "@cline", "sdk", "package.json");
    const pkg = JSON.parse(fs.readFileSync(pkgPath, "utf-8")) as { version?: string };
    return pkg.version ?? "unknown";
  } catch {
    return "unknown";
  }
}

/** 会话事件收集器（导出供回归测试：喂入 session_snapshot/status 事件即可验证权威结果提取）。 */
export class EventCollector {
  readonly messages: ClineMessage[] = [];
  status: "running" | "completed" | "failed" | "aborted" = "running";
  lastError?: string;
  errorCode?: string;
  sessionId?: string;
  /** SDK 会话最终快照中的消息（权威源，来自 session_snapshot 事件）。 */
  snapshotMessages?: Llms.Message[];
  /** 会话消息落盘路径（来自 snapshot.artifacts.messagesPath，供回读兜底）。 */
  snapshotMessagesPath?: string;
  /**
   * FsSink 消息读取器：patch 启用时从内存卷→DB 同步取消息（替代磁盘 messages.json 回读）。
   * 未启用时为 undefined → persisted-file 级回退磁盘读取，保持旧行为。
   */
  messagesFromSink?: (sessionId: string) => unknown[] | undefined;
  /** 真实输入 token 用量（P4 遥测：从会话快照消息 usage 字段聚合）。 */
  inputTokens?: number;
  /** 真实输出 token 用量（P4 遥测）。 */
  outputTokens?: number;
  /** 真实缓存读取 token 用量（P4 遥测；provider 支持时存在）。 */
  cacheReadTokens?: number;
  /** 模型停止原因（P4 遥测：snapshot/ended 携带的 stopReason/finishReason）。 */
  stopReason?: string;

  /** 处理 CoreSessionEvent，聚合消息与错误 */
  onEvent(ev: CoreSessionEvent): void {
    switch (ev.type) {
      case "status":
        this.sessionId = ev.payload.sessionId;
        if (ev.payload.status === "failed" || ev.payload.status === "aborted") {
          this.status = ev.payload.status;
        }
        if (ev.payload.status === "completed") {
          this.status = "completed";
        }
        break;

      case "ended":
        this.sessionId = ev.payload.sessionId;
        if (ev.payload.reason === "error") {
          this.status = "failed";
        }
        if (ev.payload.reason === "aborted") {
          this.status = "aborted";
        }
        // P4 遥测：ended 事件若携带显式 stopReason/finishReason 则捕获（容错：字段缺失则忽略）。
        const endedStop =
          (ev.payload as unknown as Record<string, unknown>)?.stopReason ??
          (ev.payload as unknown as Record<string, unknown>)?.finishReason;
        if (typeof endedStop === "string") this.stopReason = endedStop;
        break;

      case "session_snapshot": {
        // 会话最终快照 = 结果权威源（含完整 Llms.Message[] 与落盘路径），
        // 规避「SDK 事件格式升级后旧 say/ask 抓不到」导致成功但空结果（P0 根因）。
        this.sessionId = ev.payload.snapshot.sessionId;
        if (Array.isArray(ev.payload.snapshot.messages)) {
          this.snapshotMessages = ev.payload.snapshot.messages as Llms.Message[];
        }
        const msgsPath = ev.payload.snapshot.artifacts?.messagesPath;
        if (msgsPath) this.snapshotMessagesPath = msgsPath;
        // P4 遥测：从快照消息聚合真实 token 用量，并捕获停止原因（容错：字段缺失则忽略）。
        if (Array.isArray(ev.payload.snapshot.messages)) {
          this.aggregateUsage(ev.payload.snapshot.messages as unknown[]);
        }
        const snap = ev.payload.snapshot as unknown as Record<string, unknown>;
        const snapshotStop = snap?.stopReason ?? snap?.finishReason;
        if (typeof snapshotStop === "string") this.stopReason = snapshotStop;
        break;
      }

      case "chunk":
        // agent 流：chunk 内容是 NDJSON 格式的 agent 事件
        if (ev.payload.stream !== "agent") {
          break;
        }
        try {
          type ChunkEventShape = Omit<Partial<ClineMessage>, "type"> & {
            type?: string;
            error?: { message?: string } | string;
            message?: string;
          };
          const parsed = JSON.parse(ev.payload.chunk) as ChunkEventShape;
          if (parsed && typeof parsed === "object" && (parsed.type === "say" || parsed.type === "ask")) {
            this.messages.push({
              type: parsed.type,
              text: parsed.text ?? "",
              ts: typeof parsed.ts === "number" ? parsed.ts : Date.now(),
              say: parsed.say,
              ask: parsed.ask,
              reasoning: parsed.reasoning,
              partial: parsed.partial,
            });
          } else if (parsed?.type === "error") {
            const err = parsed.error;
            const message =
              typeof err === "string"
                ? err
                : (err as { message?: string })?.message ?? parsed.message ?? "未知错误";
            this.lastError = message;
            this.errorCode = this.errorCode ?? extractGateErrorCode(typeof err === "string" ? err : JSON.stringify(err ?? parsed));
          }
        } catch {
          // 非 JSON chunk 忽略
        }
        break;

      default:
        // 其余事件族（agent_event / hook / team_progress / pending_prompts…）当前不参与结果提取，静默忽略。
        break;
    }
  }

  /** 最终结果文本：最后一个非流式 say 消息（旧事件格式降级链）。 */
  getResultText(): string {
    const finishedSays = this.messages.filter((m) => m.type === "say" && !m.partial);
    return finishedSays[finishedSays.length - 1]?.text ?? "";
  }

  /** 参与结果提取的消息条数：有快照以快照为准，否则用事件流聚合数（可观测）。 */
  getMessageCount(): number {
    return this.snapshotMessages?.length ?? this.messages.length;
  }

  /** P4 遥测：从消息数组聚合真实 token 用量（容错：message.usage.{input_tokens,output_tokens,cache_read_input_tokens}）。 */
  private aggregateUsage(messages: unknown[] | undefined): void {
    if (!Array.isArray(messages)) return;
    for (const m of messages) {
      const usage = (m as { usage?: Record<string, unknown> })?.usage;
      if (!usage || typeof usage !== "object") continue;
      const num = (k: string): number | undefined =>
        typeof usage[k] === "number" ? (usage[k] as number) : undefined;
      const it = num("input_tokens") ?? num("inputTokens");
      const ot = num("output_tokens") ?? num("outputTokens");
      const cr = num("cache_read_input_tokens") ?? num("cacheReadTokens") ?? num("cache_read");
      if (it) this.inputTokens = (this.inputTokens ?? 0) + it;
      if (ot) this.outputTokens = (this.outputTokens ?? 0) + ot;
      if (cr) this.cacheReadTokens = (this.cacheReadTokens ?? 0) + cr;
    }
  }

  /** 从 Llms.Message[]（role/content）提取最后一条 assistant 文本。 */
  private static extractAssistantText(messages: unknown[]): string {
    for (let i = messages.length - 1; i >= 0; i--) {
      const m = messages[i] as { role?: string; content?: unknown } | undefined;
      if (!m || m.role !== "assistant") continue;
      const content = m.content;
      if (typeof content === "string") {
        if (content.trim()) return content.trim();
        continue;
      }
      if (!Array.isArray(content)) continue;
      const parts: string[] = [];
      for (const block of content as Array<{ type?: string; text?: string }>) {
        if (block && block.type === "text" && typeof block.text === "string" && block.text.trim()) {
          parts.push(block.text.trim());
        }
      }
      if (parts.length > 0) return parts.join("\n");
    }
    return "";
  }

  /** 从落盘会话消息文件回读最后一条 assistant 文本。 */
  private static readPersistedAssistantText(messagesPath: string): string {
    try {
      if (!fs.existsSync(messagesPath)) return "";
      const raw = JSON.parse(fs.readFileSync(messagesPath, "utf-8")) as { messages?: unknown[] };
      if (!Array.isArray(raw.messages)) return "";
      return EventCollector.extractAssistantText(raw.messages);
    } catch {
      return "";
    }
  }

  /**
   * 落盘消息路径：快照声明优先，否则按权威根 `<sessionsDir>/<id>/<id>.messages.json` 推导。
   * 恒用权威解析器（与 SDK 同一算法/同一环境变量，根不再靠猜）——不再接受调用方覆盖，
   * 避免把「任务数据目录」误当「Cline 主目录」导致磁盘回读恒 miss（E2 收敛）。
   */
  private resolveMessagesPath(): string | undefined {
    if (this.snapshotMessagesPath) return this.snapshotMessagesPath;
    if (!this.sessionId) return undefined;
    const sessionsDir = resolveClineDataRoot().sessionsDir;
    return path.join(sessionsDir, this.sessionId, `${this.sessionId}.messages.json`);
  }

  /**
   * 权威结果文本（P0）：优先 SDK 会话快照 → 落盘消息回读 → 事件流聚合（旧 say/ask）。
   * 返回 { text, source }，source 标识取数来源，供 meta.eventSource 可观测。
   */
  getAuthoritativeResultText(): { text: string; source: ClineResultSource } {
    if (this.snapshotMessages && this.snapshotMessages.length > 0) {
      const t = EventCollector.extractAssistantText(this.snapshotMessages);
      if (t) return { text: t, source: "snapshot" };
    }

    const msgsPath = this.resolveMessagesPath();
    if (msgsPath) {
      // FsSink 已启用：persisted-file 级改从 DB（内存卷→后端）取，不再读磁盘 messages.json。
      if (this.sessionId && this.messagesFromSink) {
        const msgs = this.messagesFromSink(this.sessionId);
        if (msgs && msgs.length > 0) {
          const t = EventCollector.extractAssistantText(msgs);
          if (t) return { text: t, source: "persisted-file" };
        }
      }
      // 兼容：patch 未启用 / DB 未命中 → 回退磁盘读取，保持旧行为。
      const t = EventCollector.readPersistedAssistantText(msgsPath);
      if (t) return { text: t, source: "persisted-file" };
    }

    const streamText = this.getResultText();
    if (streamText) return { text: streamText, source: "event-stream" };

    // 有会话信息但无文本：会话本身空（source=snapshot）；连会话都没有：事件格式/链路缺失（source=none）。
    return { text: "", source: this.snapshotMessages || this.sessionId ? "snapshot" : "none" };
  }
}

/** 估算单次请求输入字符（system + user + 会话历史），用于 LlmGate 单次输入上限守卫。 */
function estimateConversationChars(collector: EventCollector): number {
  let total = 0;
  if (collector.snapshotMessages && collector.snapshotMessages.length > 0) {
    for (const m of collector.snapshotMessages as unknown[]) {
      const content = (m as { content?: unknown } | undefined)?.content;
      if (typeof content === "string") {
        total += content.length;
      } else if (Array.isArray(content)) {
        for (const part of content as unknown[]) {
          const text = (part as { text?: unknown } | undefined)?.text;
          if (typeof text === "string") total += text.length;
        }
      }
    }
    return total;
  }
  for (const m of collector.messages) {
    total += typeof m.text === "string" ? m.text.length : 0;
  }
  return total;
}

/** 从错误体文本/JSON 提取 LlmGate 结构化拒绝码；语义分类统一由 C# 完成。 */
function extractGateErrorCode(text: string | undefined): string | undefined {
  if (!text) return undefined;
  const regexMatch = text.match(/\bLG_[A-Z0-9_]+\b/);
  if (regexMatch) return regexMatch[0];
  try {
    const parsed = JSON.parse(text) as { code?: unknown; error?: { code?: unknown } };
    const code = typeof parsed.error?.code === "string" ? parsed.error.code
      : typeof parsed.code === "string" ? parsed.code : undefined;
    if (code && /\bLG_[A-Z0-9_]+\b/.test(code)) return code;
  } catch { /* 非 JSON 文本 */ }
  return undefined;
}

/** ClineCore 会话配置（含 systemPrompt 必填字段） */
interface StartSessionConfigShape {
  providerId: string;
  modelId: string;
  apiKey?: string;
  baseUrl?: string;
  /** 归因/自定义请求头（透传到 provider HTTP 请求）。 */
  headers?: Record<string, string>;
  /** 自定义 provider 完整配置（handler 路由 + wire_api 等），经 createConfig 构造 */
  providerConfig?: Llms.ProviderConfig;
  thinking?: boolean;
  reasoningEffort?: string;
  enableTools: boolean;
  enableSpawnAgent: boolean;
  enableAgentTeams: boolean;
  enableSearch?: boolean;
  enableReadFiles?: boolean;
  enableEditor?: boolean;
  enableApplyPatch?: boolean;
  cwd?: string;
  workspaceRoot?: string;
  mode: "act" | "plan";
  maxIterations: number;
  systemPrompt: string;
  sessionId?: string;
  /** 工具路由规则（@cline/core CoreSessionConfig.toolRoutingRules；disableTools 为 SDK DefaultToolName[]）。 */
  toolRoutingRules?: Array<{ name?: string; disableTools?: string[] }>;
  /** 上下文自动压缩（@cline/core CoreSessionConfig.compaction）：basic 为本地确定性折叠，不额外调用模型。 */
  compaction?: { enabled: boolean; strategy: "basic"; preserveRecentTokens: number };
  /** 隔离：不加载宿主/用户设置中的 MCP 工具（工具面由 AxisData extraTools 显式提供）。 */
  disableMcpSettingsTools?: boolean;
}

/**
 * 基于 @cline/sdk 的调用通道。
 *
 * 用法：
 *   const transport = new SdkTransport({ sink: getInstalledSink() });
 *   const result = await transport.run({ prompt: "中文任务..." });
 */
export class SdkTransport {
  private corePromise?: Promise<ClineCoreWithHost>;
  /** 引擎进程内按 session 的调用计数（真实轮次观测；进程级，跨 worker 不一致，仅参考）。 */
  private readonly sessionRuns = new Map<string, number>();
  /** 已 patch 的 FsSink 门面（由入口 preload 安装后注入；未注入 = 不拦截）。 */
  private readonly sink?: AgentSinkHost;
  /** 严格零 SQLite 会话后端（仅 strictNoSqlite 注入；缺省 undefined）。 */
  private readonly sessionBackend?: unknown;
  /** 通用存储宿主（观测面；可选）。 */
  private readonly host?: AgentStorageHost;

  /**
   * @param opts.sink 入口 preload（`installSink`）安装的 FsSink 门面；仅 engine/cli 子进程注入（H3 隔离）。
   *        patch 时机唯一归口 preload（须先于 loadSdk/import("@cline/sdk")，H1），本类不再自行 patch/unpatch。
   * @param opts.sessionBackend 通用存储宿主解析出的内存会话后端（strictNoSqlite 灰度）。
   */
  constructor(opts?: { sink?: AgentSinkHost; sessionBackend?: unknown; host?: AgentStorageHost }) {
    this.sink = opts?.sink;
    this.sessionBackend = opts?.sessionBackend;
    this.host = opts?.host;
  }

  /** 阶段追踪回调（执行面 engine 注入：把 loadSdk/create/core.start 等阶段作为协议帧上报控制面）。 */
  private onStage?: (stage: string, detail?: unknown) => void;

  /** 注入阶段上报回调（供 daemon 执行面子进程把每阶段进度推给控制面）。 */
  setStageReporter(reporter?: (stage: string, detail?: unknown) => void): void {
    this.onStage = reporter;
  }

  /** 识别产物上报回调（执行面 engine 注入：把识别产物作为 `type:"node"` 协议帧上报控制面）。 */
  private onNode?: (node: RecognizedNode) => void;

  /** 注入识别产物上报回调（缺省 = 不启用识别层，零开销）。 */
  setNodeReporter(reporter?: (node: RecognizedNode) => void): void {
    this.onNode = reporter;
  }

  // ---- agent 工具回桥（P1）：tool-call 帧 → C# ToolFaceHost → tool-result 帧 ----

  /** 挂起的工具调用（toolCallId → resolver）。 */
  private readonly agentToolPending = new Map<string, (result: AgentToolCallResult) => void>();

  /** 处理 C# 回填的 tool-result 帧（engine 入口调用）。 */
  handleAgentToolResult(frame: Record<string, unknown>): void {
    const id = typeof frame.toolCallId === "string" ? frame.toolCallId : "";
    const waiter = this.agentToolPending.get(id);
    if (!waiter) {
      return;
    }
    this.agentToolPending.delete(id);
    const ok = frame.ok === true;
    const raw = frame.output;
    const output = typeof raw === "string" ? raw : raw === undefined || raw === null ? "" : JSON.stringify(raw);
    waiter({
      ok,
      output,
      error: typeof frame.error === "string" ? frame.error : undefined,
    });
  }

  /** 发一次 agent 工具调用（daemon 反向帧）并等待回执。 */
  requestAgentTool(name: string, args: unknown, timeoutMs = 120_000): Promise<AgentToolCallResult> {
    const toolCallId = `tc_${Date.now()}_${Math.random().toString(36).slice(2, 10)}`;
    const pending = new Promise<AgentToolCallResult>((resolve) => {
      this.agentToolPending.set(toolCallId, resolve);
    });
    process.stdout.write(
      `${JSON.stringify({ type: "tool-call", toolCallId, name, arguments: args ?? {} })}\n`
    );
    const timeout = new Promise<AgentToolCallResult>((resolve) => {
      setTimeout(
        () => resolve({ ok: false, output: "", error: `工具调用超时（${Math.round(timeoutMs / 1000)}s）` }),
        timeoutMs
      );
    });
    return Promise.race([pending, timeout]).finally(() => {
      this.agentToolPending.delete(toolCallId);
    });
  }

  /** 统一阶段出口：stderr trace（--trace，向后兼容）+ 可选 onStage 回调（协议帧，观测默认开）。 */
  private emitStage(enabled: boolean | undefined, stage: string, detail?: unknown): void {
    // daemon/engine 路径经 onStage 结构化帧上报同一阶段；`--trace` 的 stderr 标记与其内容重复，
    // 仅在无 onStage（独立 CLI）时写 stderr，避免 C# 侧同阶段双通道重复日志。
    if (!this.onStage) trace(enabled, stage, detail);
    this.onStage?.(stage, detail);
  }

  /**
   * 惰性创建 ClineCore（backendMode: "local" 进程内自包含）。
   *
   * @param timeoutMs 可选硬超时（ms）。SDK 初始化是「唯一的卡死点」且无内部超时——
   *                  定时器必须在进入任何 await SDK 之前就绪；超时/失败时清空缓存，
   *                  允许后续调用重试，避免永久挂起缓存。
   */
  private ensureCore(timeoutMs?: number, traceEnabled?: boolean): Promise<ClineCoreWithHost> {
    this.emitStage(traceEnabled, "ensure-core-start", { timeoutMs: timeoutMs ?? 0, cacheHit: !!this.corePromise });
    if (!this.corePromise) {
      this.corePromise = loadSdk()
        .then((sdk) => {
          this.emitStage(traceEnabled, "load-sdk-ok");
          const options: Record<string, unknown> = {
            clientName: "cline-api",
            backendMode: "local",
          };
          // 严格零 SQLite（灰度）：sessionService 在 0.0.95 为 @internal，按结构注入。
          if (this.sessionBackend !== undefined) {
            options.sessionService = this.sessionBackend;
          }
          return sdk.ClineCore.create(options as never) as Promise<ClineCoreWithHost>;
        })
        .then((core) => {
          this.emitStage(traceEnabled, "ensure-core-ok");
          return core;
        });
    }
    const init = this.corePromise;
    if (!timeoutMs || timeoutMs <= 0) {
      return init;
    }

    let timer: ReturnType<typeof setTimeout> | undefined;
    const timeout = new Promise<ClineCoreWithHost>((_, reject) => {
      timer = setTimeout(
        () => reject(new Error(`ClineCore 初始化超时（${timeoutMs}ms）`)),
        timeoutMs
      );
    });

    return Promise.race([init, timeout])
      .finally(() => {
        if (timer !== undefined) {
          clearTimeout(timer);
        }
      })
      .catch((err) => {
        this.emitStage(traceEnabled, "ensure-core-failed", { message: err instanceof Error ? err.message : String(err) });
        // 初始化超时/失败：清空缓存，允许后续调用重试，避免永久挂起缓存。
        if (this.corePromise === init) {
          this.corePromise = undefined;
        }
        throw err;
      });
  }

  /** 执行任务（act/plan 模式由 options.mode 决定） */
  async run(options: ClineRunOptions): Promise<ClineRunResult> {
    const config = loadConfig();
    const { provider, credential, filePath } = getProviderCredential(
      options.provider ?? config.provider,
      config.credentialsFile
    );

    // API 凭据：调用方显式传入的参数优先，未传时回退到集中凭据文件
    const apiKey = options.apiKey ?? credential?.apiKey;
    const baseUrl = options.baseUrl ?? credential?.baseUrl;
    // 自定义 Provider 的 handler 客户端类型（wire_api 对应值）：调用方参数优先，回退到集中凭据
    const clientType = options.clientType ?? credential?.clientType;

    if (!apiKey) {
      return {
        ok: false,
        exitCode: -1,
        messages: [],
        resultText: "",
        error: `未找到 Provider「${provider || "(未指定)"}」的 API Key。请通过参数传入 apiKey，或检查集中凭据文件: ${filePath}`,
      };
    }

    const model = options.model ?? config.model ?? credential?.model;
    const mode: "act" | "plan" = options.mode === "plan" ? "plan" : "act";
    // 工作区根唯一化：环境变量（worktree > workspaceRoot）优先于调用方/配置 cwd；
    // 相对路径工具、SDK editor 根与 system 提示全部使用同一 workspaceRoot。
    const cwd = resolveWorkspaceRoot(options.cwd ?? config.cwd);
    const thinkingLevel = options.thinking ?? config.thinking;

    if (!model) {
      return {
        ok: false,
        exitCode: -1,
        messages: [],
        resultText: "",
        error: `未配置模型 ID（provider: ${provider}）。请在 cline.config.json 或集中凭据文件中设置 model`,
      };
    }

    // 阶段追踪起点：记录本次调用的配置快照（key 掩码），确认命令按预期分发。
    this.emitStage(options.trace, "run-start", {
      mode,
      provider,
      model,
      baseUrl: maskSecret(baseUrl),
      apiKey: maskSecret(apiKey),
      clientType: clientType ?? null,
      timeoutSec: options.timeoutSec ?? null,
      cwd: cwd ?? null,
    });

    const attributionHeaders = buildAttributionHeaders(options);
    // 自定义 Provider（如 OpenAI 兼容端点 base_url + wire_api）：
    // 构造完整 ProviderConfig，交给 SDK 路由到对应 handler 并应用 baseUrl。
    const providerConfig: Llms.ProviderConfig | undefined =
      clientType && apiKey && model
        ? {
            providerId: provider,
            modelId: model,
            apiKey,
            ...(baseUrl ? { baseUrl } : {}),
            ...(Object.keys(attributionHeaders).length > 0 ? { headers: attributionHeaders } : {}),
            clientType,
          }
        : undefined;

    // 真实 LLM 调用：在此惰性加载 SDK（模块缓存，后续 ensureCore 复用同一实例）。
    this.emitStage(options.trace, "load-sdk-start");
    const sdk = await loadSdk();
    this.emitStage(options.trace, "load-sdk-ok");

    // 预算竞速起点最前移：定时器必须在进入任何 await SDK 之前就绪（根因 §3.1）。
    const timeoutMs = (options.timeoutSec ?? config.timeoutSec ?? 0) * 1000;
    const runStartedAtMs = Date.now();
    // 探索阶段墙钟预算：执行窗口前 ~65% 留给探索，剩余时间预留给编辑/验证/收尾。
    const exploreDeadlinePct = (() => {
      const raw = Number.parseInt(process.env.AGENT_TOOL_EXPLORE_DEADLINE_PCT ?? "", 10);
      return Number.isFinite(raw) ? Math.min(90, Math.max(20, raw)) : 65;
    })();
    const toolBudget = resolveWorkspaceToolBudget();
    const exploreWindowMs = timeoutMs > 0 ? Math.floor(timeoutMs * (exploreDeadlinePct / 100)) : undefined;
    const budgetGuard: {
      explorationBlocked: boolean;
      explorationDeadlineAt?: number;
      armExplorationDeadline?: () => void;
      finalizeRequired: boolean;
      onFinalizeRequired?: (reason: string) => void;
      stats?: ToolBudgetStats;
      workingSet?: WorkingSetController;
    } = {
      explorationBlocked: false,
      // U-04：探索截止从首次工具调用开始计时，避免把首轮 LLM 思考/长输出时间误计入探索预算。
      explorationDeadlineAt: undefined,
      armExplorationDeadline: () => {
        if (exploreWindowMs && exploreWindowMs > 0 && !budgetGuard.explorationDeadlineAt)
          budgetGuard.explorationDeadlineAt = Date.now() + exploreWindowMs;
      },
      finalizeRequired: false,
      stats: {},
    };

    // 宿主侧工具面：探索原语（search/read/list_dir/glob/read_outline）+ 文档编辑原语（editor）。
    // 关闭 SDK 内置同名工具（search/read/editor/apply_patch），避免绕过路径守卫与预算；再叠加声明驱动的 delegate_subagent。
    const effectivePolicy = readEffectiveRuntimePolicy();
    const deniedTools = new Set((options.toolDeny ?? []).map((n) => n.trim().toLowerCase()));
    const policyAllowedTools = Array.isArray(effectivePolicy?.tooling?.allowedTools)
      && effectivePolicy!.tooling!.allowedTools!.length > 0
      ? new Set(effectivePolicy!.tooling!.allowedTools!.map((n) => n.trim().toLowerCase()))
      : undefined;
    const filterByPolicy = (list: WorkspaceToolLike[]): WorkspaceToolLike[] =>
      policyAllowedTools ? list.filter((tool) => policyAllowedTools.has(tool.name.toLowerCase())) : list;
    const workspaceTools = filterByPolicy(createWorkspaceTools({ workspaceRoot: cwd, denied: deniedTools, guard: budgetGuard }));
    const documentTools = filterByPolicy(createDocumentTools({ workspaceRoot: cwd, denied: deniedTools, guard: budgetGuard }));
    const agentTools = [
      ...workspaceTools,
      ...documentTools,
      ...createAgentTools(this, options.agentTools ?? [], options.subAgentTags ?? []),
    ];

    // system 角色：我们的 L0（含工作区/预算提示）+ SDK 默认（拼接而非替换）。
    const defaultSystemPrompt = sdk.getClineDefaultSystemPrompt({
      rootPath: cwd,
      providerId: provider,
      planModeSwitchTool: false,
    });
    const workspacePrompt = buildWorkspacePromptSection({
      workspaceRoot: cwd,
      maxIterations: resolveMaxIterations(options),
      maxToolCalls: toolBudget.maxToolCalls,
      maxReadFiles: toolBudget.maxReadFiles,
      maxUniqueFiles: toolBudget.maxUniqueFiles,
      maxRangeReads: toolBudget.maxRangeReads,
      maxRangesPerFile: toolBudget.maxRangesPerFile,
      maxRehydrateReads: toolBudget.maxRehydrateReads,
      maxReadTokens: toolBudget.maxReadTokens,
      maxSearchQueries: toolBudget.maxSearchQueries,
      softCompressPct: BUDGET_SOFT_LIMIT_PCT.compress,
      softRestrictPct: BUDGET_SOFT_LIMIT_PCT.restrict,
      softStopPct: BUDGET_SOFT_LIMIT_PCT.partial,
      exploreDeadlinePct,
      timeoutSec: timeoutMs > 0 ? Math.round(timeoutMs / 1000) : null,
    });
    const initialWorkingSet = budgetGuard.workingSet?.renderSummary(8) ?? "";
    const oursPrompt = [
      typeof options.systemPrompt === "string" ? options.systemPrompt.trim() : "",
      workspacePrompt,
      initialWorkingSet,
    ]
      .filter((part) => part.length > 0)
      .join("\n\n");
    const systemPrompt = composeSystemPrompt(defaultSystemPrompt, oursPrompt);

    // 构造会话配置
    const preserveRecentTokens = resolvePreserveRecentTokens();
    const sessionConfig = isolateClineSessionConfig<StartSessionConfigShape>({
      providerId: provider,
      modelId: model,
      apiKey,
      ...(baseUrl ? { baseUrl } : {}),
      ...(Object.keys(attributionHeaders).length > 0 ? { headers: attributionHeaders } : {}),
      ...(providerConfig ? { providerConfig } : {}),
      thinking: thinkingLevel !== undefined && thinkingLevel !== "none",
      reasoningEffort: thinkingLevel !== undefined && thinkingLevel !== "none" ? thinkingLevel : undefined,
      enableTools: true,
      enableSpawnAgent: false,
      enableAgentTeams: false,
      enableSearch: false,
      enableReadFiles: false,
      enableEditor: false,
      enableApplyPatch: false,
      cwd,
      workspaceRoot: cwd,
      mode,
      maxIterations: resolveMaxIterations(options),
      systemPrompt,
      // 上下文膨胀治理：显式启用 basic 自动压缩（无摘要 LLM 调用），保留最近尾部上下文。
      compaction: { enabled: true, strategy: "basic", preserveRecentTokens },
      // 能力门（I3）：车道下发的禁用清单 → SDK 原生工具路由（default-deny 的具象面）。
      ...(options.toolDeny && options.toolDeny.length > 0
        ? { toolRoutingRules: [{ name: "lane-policy", disableTools: options.toolDeny }] }
        : {}),
      ...(options.sessionId ? { sessionId: options.sessionId } : {}),
    });
    this.emitStage(options.trace, "system-prompt", {
      chars: systemPrompt.length,
      oursChars: typeof options.systemPrompt === "string" ? options.systemPrompt.trim().length : 0,
      sdkDefaultChars: defaultSystemPrompt.length,
      workspacePromptChars: workspacePrompt.length,
      hasL0Subagent: systemPrompt.includes("l0-subagent"),
      isolation: {
        configExtensions: CLINE_SESSION_ISOLATION.configExtensions,
        disableMcpSettingsTools: CLINE_SESSION_ISOLATION.disableMcpSettingsTools,
        pluginsDisabled: true,
      },
      deny: options.toolDeny ?? [],
      extraTools: agentTools.map((t) => t.name),
    });
    this.emitStage(options.trace, "compaction-config", {
      enabled: true,
      strategy: "basic",
      preserveRecentTokens,
    });

    // 阶段 1：ensureCore（含硬超时）——卡在初始化时快速失败并归因，而非永久阻塞。
    this.emitStage(options.trace, "phase1-ensure-core", { timeoutMs });
    let core: ClineCoreWithHost;
    try {
      core = await this.ensureCore(timeoutMs > 0 ? timeoutMs : undefined, options.trace);
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      this.emitStage(options.trace, "phase1-ensure-core-failed", { message });
      return {
        ok: false,
        exitCode: 1,
        messages: [],
        resultText: "",
        sessionId: undefined,
        error: message,
        stage: "ensureCore",
      };
    }

    const collector = new EventCollector();
    // FsSink 启用：persisted-file 级从内存卷→DB 取消息（getAuthoritativeResultText 使用）。
    if (this.sink) {
      collector.messagesFromSink = (sid) => this.sink!.getMessagesSync("cline", sid);
    }

    // K1/K2 识别层接线：声明缺失 ⇒ 识别停用（∅ + 诊断；W-4 禁回退默认词表）；
    // 声明非法/装载失败 ⇒ 可见化并停用（观测通道不得阻断执行链）。
    let recognizer: RecognizerEngine | undefined;
    if (this.onNode) {
      try {
        const spec = loadRecognizerSpec(resolveRecognizerSpecPath(config.agent), config.agent);
        if (spec) {
          recognizer = new RecognizerEngine(spec);
          this.emitStage(options.trace, "recognizer-ready", { vocabulary: spec.vocabulary, rules: spec.recognizers.length });
        } else {
          this.emitStage(options.trace, "recognizer-disabled", { reason: "未配置识别声明路径（recognizerSpecFile / CLINE_RECOGNIZER_SPEC）" });
        }
      } catch (err) {
        const message = err instanceof Error ? err.message : String(err);
        this.emitStage(options.trace, "recognizer-load-failed", { message });
      }
    }

    // 事件唯一订阅点：① 权威结果提取（collector）② 识别层（frame → 声明 → 基础节点）。
    const unsub = core.host.subscribe((ev: CoreSessionEvent) => {
      collector.onEvent(ev);
      if (ev.type === "agent_event") {
        const agentEvent = (ev.payload as { event?: { type?: string; noticeType?: string; reason?: string } }).event;
        if (agentEvent?.type === "notice" && typeof agentEvent.reason === "string"
          && agentEvent.reason.includes("compaction")) {
          const epoch = budgetGuard.workingSet?.beginNewEpoch(agentEvent.reason);
          this.emitStage(options.trace, "context-compacted", {
            reason: agentEvent.reason,
            epoch: epoch ?? null,
            stats: budgetGuard.stats ? { ...budgetGuard.stats } : null,
          });
        }
      }
      if (!recognizer) {
        return;
      }
      // 一事件可展开为 0..N 帧（A：session_snapshot 逐消息/逐内容块）。
      for (const frame of toRecognizerFrames(ev)) {
        for (const node of recognizer.apply(frame)) {
          if (!node.node) {
            continue; // 识别但不成节点（流式片段等）：已计入 D-3 账，不发射
          }
          try {
            this.onNode?.(node);
          } catch {
            /* 观测异常不阻断事件链 */
          }
        }
      }
    });
    this.emitStage(options.trace, "session-subscribe-ok");

    let timedOut = false;
    let startSettled = false;
    let budgetStopped = false;
    let budgetLevel: 0 | 70 | 85 | 95 = 0;
    let budgetStopReason: string | undefined;
    let budgetStopReject: ((err: Error) => void) | undefined;
    const budgetStop = new Promise<never>((_, reject) => { budgetStopReject = reject; });
    let finalizeRequired = false;
    let finalizeReason: string | undefined;
    let finalizeAttempted = false;
    let finalizeAborted = false;
    const enterFinalize = (reason: string): void => {
      if (finalizeRequired || budgetStopped || timedOut) return;
      finalizeRequired = true;
      finalizeReason = reason;
      budgetGuard.finalizeRequired = true;
      budgetGuard.explorationBlocked = true;
      this.emitStage(options.trace, `budget-finalize:${reason}`, {
        reason,
        toolCalls: budgetGuard.stats?.toolCalls ?? 0,
        blockedCalls: budgetGuard.stats?.blockedCalls ?? 0,
      });
      if (startSettled) return;
      const sid = options.sessionId ?? collector.sessionId;
      if (!sid) {
        this.emitStage(options.trace, "budget-finalize-abort-skipped", { reason: "no-session-id" });
        return;
      }
      finalizeAborted = true;
      this.emitStage(options.trace, "budget-finalize-abort", { sessionId: sid });
      void withBoundedWait(core.abort(sid, { reason: "budget-finalize" }), ABORT_GRACE_MS, "core.abort").catch((err) => {
        this.emitStage(options.trace, "budget-finalize-abort-failed", {
          message: err instanceof Error ? err.message : String(err),
        });
      });
    };
    budgetGuard.onFinalizeRequired = enterFinalize;
    const policyMaxInput = effectivePolicy?.limits?.maxInputCharsPerCall;
    const envMaxInput = Number.parseInt(process.env["AGENT_TOOL_LLM_MAX_INPUT_CHARS_PER_CALL"] ?? "", 10);
    const maxInputCharsPerCall = typeof policyMaxInput === "number" && Number.isFinite(policyMaxInput) && policyMaxInput > 0
      ? policyMaxInput
      : envMaxInput;
    const parseGuardRatio = (policyValue: number | undefined, name: string, fallback: number): number => {
      if (typeof policyValue === "number" && Number.isFinite(policyValue) && policyValue > 0 && policyValue < 1) return policyValue;
      const parsed = Number.parseFloat(process.env[name] ?? "");
      return Number.isFinite(parsed) && parsed > 0 && parsed < 1 ? parsed : fallback;
    };
    const INPUT_CHAR_SOFT_RATIO = parseGuardRatio(
      effectivePolicy?.guard?.inputSoftRatio, "AGENT_TOOL_INPUT_GUARD_SOFT_RATIO", 0.65);
    const INPUT_CHAR_FINALIZE_RATIO = parseGuardRatio(
      effectivePolicy?.guard?.inputFinalizeRatio, "AGENT_TOOL_INPUT_GUARD_FINALIZE_RATIO", 0.78);
    const checkInputCharGuard = (): void => {
      if (!Number.isFinite(maxInputCharsPerCall) || maxInputCharsPerCall <= 0 || finalizeRequired || budgetStopped) return;
      const historyChars = estimateConversationChars(collector);
      const totalChars = systemPrompt.length + (options.prompt ?? "").length + historyChars + 1024;
      const ratio = totalChars / maxInputCharsPerCall;
      if (ratio >= INPUT_CHAR_FINALIZE_RATIO) {
        this.emitStage(options.trace, "input-char-guard:finalize", { totalChars, historyChars, maxInputCharsPerCall, ratio });
        enterFinalize("input_chars");
      } else if (ratio >= INPUT_CHAR_SOFT_RATIO) {
        if (!budgetGuard.explorationBlocked) budgetGuard.explorationBlocked = true;
        this.emitStage(options.trace, "input-char-guard:restrict", { totalChars, historyChars, maxInputCharsPerCall, ratio });
      }
    };
    const quotaUrl = options.taskKey ? resolveGateQuotaUrl(baseUrl, options.taskKey) : undefined;
    const controlFile = process.env["AGENT_TOOL_BUDGET_CONTROL_FILE"];
    const hasBudgetMonitor = Boolean(quotaUrl || controlFile || timeoutMs > 0);
    let budgetTimer: ReturnType<typeof setInterval> | undefined;
    if (hasBudgetMonitor) {
      let polling = false;
      const applyBudgetLevel = (level: 0 | 70 | 85 | 95, ratio: number, kind: string, stopReason?: string): void => {
        if (level <= 0) return;
        if (level > budgetLevel) {
          budgetLevel = level;
          this.emitStage(options.trace, `budget-soft-limit:${level}:${ratio.toFixed(4)}`, {
            level,
            ratio,
            kind,
          });
        }
        if (level >= BUDGET_SOFT_LIMIT_PCT.restrict) budgetGuard.explorationBlocked = true;
        if (level >= BUDGET_SOFT_LIMIT_PCT.partial && !budgetStopped) {
          budgetStopped = true;
          budgetStopReason = stopReason ?? "budget_soft_limit_stop";
          budgetStopReject?.(new Error(budgetStopReason));
        }
      };
      const applyControlSignal = (): void => {
        const control = readBudgetControlSnapshot(controlFile);
        if (!control || !control.action || control.action === "none") {
          if (control?.finalizeRequired) enterFinalize(control.stopReason ?? "control_finalize");
          return;
        }
        if (control.action === "finalize" || control.finalizeRequired === true) {
          enterFinalize(control.stopReason ?? "control_finalize");
          return;
        }
        const level: 0 | 70 | 85 | 95 = control.action === "stop" ? 95
          : control.action === "restrict" ? 85
            : control.action === "compress" ? 70
              : (typeof control.level === "number" && control.level >= 95 ? 95
                : typeof control.level === "number" && control.level >= 85 ? 85
                  : typeof control.level === "number" && control.level >= 70 ? 70 : 0);
        const ratio = typeof control.ratio === "number" && Number.isFinite(control.ratio) ? control.ratio : 0;
        applyBudgetLevel(level, ratio, "csharp_control", control.stopReason);
      };
      const pollBudget = async (): Promise<void> => {
        if (polling || budgetStopped) return;
        polling = true;
        try {
          if (budgetGuard.finalizeRequired && !finalizeRequired) enterFinalize("tool_guard");
          checkInputCharGuard();
          const deadline = budgetGuard.explorationDeadlineAt;
          if (typeof deadline === "number" && deadline > 0 && Date.now() >= deadline) enterFinalize("explore_deadline");
          applyControlSignal();
          if (!quotaUrl || budgetStopped) return;
          const response = await fetch(quotaUrl, {
            headers: { Accept: "application/json" },
            signal: AbortSignal.timeout(1500),
          });
          if (!response.ok) return;
          const quota = (await response.json()) as BudgetQuotaSnapshot;
          const measured = computeBudgetRatio(quota);
          if (!measured) return;
          applyBudgetLevel(resolveBudgetLevel(measured.ratio), measured.ratio, measured.kind);
        } catch {
          // 预算观测失败不阻断执行链。
        } finally {
          polling = false;
        }
      };
      budgetTimer = setInterval(() => { void pollBudget(); }, 3000);
      void pollBudget();
    }

    // 阶段 2：core.start()（API 请求 / 会话执行）——沿用原竞速定时器。
    try {
      this.emitStage(options.trace, "phase2-core-start");
      const startPromise = core.start({
        config: sessionConfig as never,
        prompt: options.prompt,
        source: "cline-api",
        mode,
        // 隔离契约：始终关闭 SDK 配置扩展发现，工具面只由 AxisData 显式 extraTools 提供。
        ...buildIsolatedClineStartOptions(agentTools),
      });
      // 只观测结算状态（是否还需要升级到 stop），不改变原有返回链。
      const trackedStart: Promise<unknown> = startPromise.then(
        (value: unknown) => { startSettled = true; return value; },
        (err: unknown) => { startSettled = true; throw err; }
      );

      if (timeoutMs > 0) {
        let timer: ReturnType<typeof setTimeout> | undefined;
        const timeout = new Promise<never>((_, reject) => {
          timer = setTimeout(() => {
            timedOut = true;
            this.emitStage(options.trace, "api-timeout", { timeoutMs });
            reject(new Error(`Cline 任务超时（${Math.round(timeoutMs / 1000)}s）`));
          }, timeoutMs);
        });
        try {
          await Promise.race(hasBudgetMonitor ? [trackedStart, timeout, budgetStop] : [trackedStart, timeout]);
        } finally {
          if (timer !== undefined) clearTimeout(timer);
        }
      } else if (hasBudgetMonitor) {
        await Promise.race([trackedStart, budgetStop]);
      } else {
        await trackedStart;
      }
      this.emitStage(options.trace, "phase2-core-start-ok");
    } catch (err) {
      if (budgetStopped) {
        this.emitStage(options.trace, "budget-stop", { level: budgetLevel, reason: budgetStopReason });
        await this.cancelTimedOutRun(
          core,
          options.sessionId ?? collector.sessionId,
          () => startSettled,
          options.trace
        );
      }
      if (timedOut) {
        // 真取消：上层不再等待的同时，必须让底层请求真正停下（否则服务端继续吐字节/烧 token，无人可见）。
        // sessionId 优先取调用方声明，其次取事件流已暴露的会话（SDK 仅能以 sessionId 取消）。
        await this.cancelTimedOutRun(
          core,
          options.sessionId ?? collector.sessionId,
          () => startSettled,
          options.trace
        );
      }
      if (!timedOut && !budgetStopped && !finalizeAborted && !collector.lastError) {
        const message = err instanceof Error ? err.message : String(err);
        collector.lastError = message;
        collector.errorCode = collector.errorCode ?? extractGateErrorCode(message);
      }
    } finally {
      if (budgetTimer !== undefined) clearInterval(budgetTimer);
    }

    // Finalize 轮：预算硬上限/控制信号要求收敛时，复用同一会话发起一次无工具最终答复轮。
    // U-02：会话历史在被 abort 场景可能不可见，必须随 prompt 注入结构化证据包，并区分“有证据收尾”与“空转占位”。
    const finalizeEvidencePaths = (budgetGuard.stats?.evidencePaths ?? []).slice(0, 24);
    const finalizeToolCalls = budgetGuard.stats?.toolCalls ?? 0;
    const finalizeHasEvidence = finalizeToolCalls > 0 || finalizeEvidencePaths.length > 0 || collector.getMessageCount() > 0;
    const noOpFinalizeAnswer = (text: string): boolean => {
      const normalized = (text ?? "").replace(/\s+/g, "");
      if (normalized.length < 16) return true;
      const patterns: RegExp[] = [
        /没有任务上下文/,
        /没有可用的任务上下文/,
        /本轮没有实际/,
        /未发起任何工具调用/,
        /未执行任何代码修改/,
        /没有可报告/,
        /已完成内容[：:]无/,
        /无已完成内容/,
        /没有已完成的工作产出/,
        /预算收敛.*(未执行|无任务|没有)/,
      ];
      return patterns.some((re) => re.test(normalized));
    };
    let finalizeFailed = false;
    let finalizeRan = false;
    let finalizeNoOp = false;
    if (finalizeRequired && !budgetStopped && !timedOut) {
      finalizeAttempted = true;
      const finalizeSessionId = options.sessionId ?? collector.sessionId;
      if (!finalizeSessionId) {
        finalizeFailed = true;
        this.emitStage(options.trace, "budget-finalize-round-skipped", { reason: "no-session-id" });
      } else {
        finalizeRan = true;
        this.emitStage(options.trace, "budget-finalize-round-start", {
          sessionId: finalizeSessionId,
          reason: finalizeReason ?? "finalize",
          toolCalls: finalizeToolCalls,
          evidencePaths: finalizeEvidencePaths.length,
          finalizeHasEvidence,
        });
        try {
          const elapsedMs = Math.max(0, Date.now() - runStartedAtMs);
          const remainingMs = timeoutMs > 0 ? Math.max(1000, timeoutMs - elapsedMs) : 0;
          const finalizeToolsDisabled = [
            ...new Set([...(options.toolDeny ?? []), ...agentTools.map((t) => t.name)]),
          ];
          const finalizeConfig = {
            ...sessionConfig,
            sessionId: finalizeSessionId,
            maxIterations: 1,
            toolRoutingRules: [{ name: "budget-finalize", disableTools: finalizeToolsDisabled }],
          };
          const promptSnippet = (options.prompt ?? "").replace(/\s+/g, " ").trim().slice(0, 600);
          const evidenceLines = [
            "【预算收敛】工具调用预算已用尽或已进入收尾阶段：请不要再调用任何工具。",
            `触发原因：${finalizeReason ?? "finalize"}；工具调用=${finalizeToolCalls}/${toolBudget.maxToolCalls}；唯一文件=${budgetGuard.stats?.uniqueFilesRead ?? budgetGuard.stats?.readFiles ?? 0}/${toolBudget.maxUniqueFiles}；行段=${budgetGuard.stats?.rangeReads ?? 0}/${toolBudget.maxRangeReads}；耗时=${Math.round(elapsedMs / 1000)}s。`,
            budgetGuard.workingSet ? budgetGuard.workingSet.renderSummary(8) : "",
            `证据路径（有界）：${finalizeEvidencePaths.length > 0 ? finalizeEvidencePaths.join("; ") : "（无工具证据，附件/prompt 已内联）"}`,
            promptSnippet ? `原始请求摘要：${promptSnippet}` : "",
            "会话历史可能不可用；请仅依据上述证据、已内联附件与原始请求输出最终结论。",
            "若证据不足，请明确写出“证据不足”及缺失项；禁止输出“没有任务上下文/无已完成内容”这类空转占位，也禁止编造未执行的内容。",
            "输出格式：1) 已完成内容（基于证据） 2) 未完成项/风险 3) 下一步建议。",
          ].filter((line) => line.length > 0);
          const finalizeStart = Promise.resolve(core.start({
            config: finalizeConfig as never,
            prompt: evidenceLines.join("\n"),
            source: "cline-api",
            mode,
            ...buildIsolatedClineStartOptions(),
          }));
          if (remainingMs > 0) {
            let timer: ReturnType<typeof setTimeout> | undefined;
            const roundTimeout = new Promise<never>((_, reject) => {
              timer = setTimeout(() => reject(new Error(`finalize round timeout (${remainingMs}ms)`)), remainingMs);
            });
            try {
              await Promise.race([finalizeStart, roundTimeout]);
            } finally {
              if (timer !== undefined) clearTimeout(timer);
            }
          } else {
            await finalizeStart;
          }
          this.emitStage(options.trace, "budget-finalize-round-ok");
        } catch (err) {
          finalizeFailed = true;
          this.emitStage(options.trace, "budget-finalize-round-failed", {
            message: err instanceof Error ? err.message : String(err),
          });
          try {
            await withBoundedWait(core.abort(finalizeSessionId, { reason: "budget-finalize-timeout" }), ABORT_GRACE_MS, "core.abort");
          } catch {
            /* 取消失败由上层预算兜底 */
          }
        }
      }
    }
    unsub();

    // 识别账（D-3：emitted + countedOnly + unrecognized = 到达帧总数）随阶段帧上报，供端到端对账。
    if (recognizer) {
      this.emitStage(options.trace, "recognizer-stats", recognizer.stats());
    }

    // P0 结果权威源：会话快照 → 落盘回读 → 事件流聚合（旧 say/ask）。
    const authoritative = collector.getAuthoritativeResultText();
    let resultText = authoritative.text;
    if (finalizeRequired && !resultText) {
      const lastAny = [...collector.messages].reverse().find((m) => typeof m.text === "string" && m.text.trim().length > 0);
      resultText = lastAny?.text ?? "";
    }
    finalizeNoOp = finalizeRequired && !!resultText && noOpFinalizeAnswer(resultText);
    const finalizeIncomplete = finalizeRequired && !budgetStopped && !timedOut
      && (!finalizeRan || finalizeFailed || !resultText || finalizeNoOp);
    // U-02：只要触发过 budget-finalize:*（工具/读取/时间耗尽），结果即不完整，必须标 partial，禁止假成功。
    const partial = budgetStopped || finalizeRequired;
    const finalizeRecovered = finalizeRequired && !budgetStopped && !timedOut && !finalizeIncomplete;
    const failed = !partial && !finalizeRecovered
      && (collector.status === "failed" || collector.status === "aborted" || !!collector.lastError || timedOut);
    const ok = !failed;
    if (partial && !resultText) {
      const lastAny = [...collector.messages].reverse().find((m) => typeof m.text === "string" && m.text.trim().length > 0);
      resultText = lastAny?.text
        ?? (budgetStopped
          ? "（预算软阈值达到 95%：已安全中止，结果可能不完整；checkpoint 与已验证产物已保留。）"
          : `（已进入收敛阶段（${finalizeReason ?? "finalize"}）：未获得模型最终答复，未完成项请参考 checkpoint/证据。）`);
    }

    // 归档数据源（磁盘零残留联动）：FsSink 启用时从内存卷→backend 取全量消息，
    // 随终帧回带使 C# 归档不依赖读磁盘 messages.json（FsSink 拦截写盘 → 磁盘无文件）。
    // 仅成功且有会话 ID 时回带；未启用 / 未命中 / 空消息 → undefined（C# 回退磁盘/聚合）。
    let archivedMessages: unknown[] | undefined;
    if (this.sink && collector.sessionId) {
      try {
        // 先终态落库（取消 debounce，直接遍历内存卷快照镜像到 backend），再同步取读。
        await this.sink.flushAll();
        archivedMessages = this.sink.getMessagesSync("cline", collector.sessionId);
      } catch {
        archivedMessages = undefined; // 提取失败不阻断主返回链
      }
    }
    // 归档元信息：仅 FsSink 实际回带时置 source=sink；否则 undefined（C# 回退磁盘/聚合）。
    const archiveMeta =
      this.sink && collector.sessionId && archivedMessages && archivedMessages.length > 0
        ? { messageCount: archivedMessages.length, source: "sink" as const }
        : undefined;

    // 结果完整性状态：成功但无文本 → 显式 missing（含 emptyReason/meta），不再静默占位。
    let outputState: ClineOutputState | undefined;
    let emptyReason: string | undefined;
    if (ok) {
      outputState = partial ? "partial" : resultText ? "ok" : "missing";
      if (!resultText && !partial) {
        emptyReason =
          authoritative.source === "event-stream" || authoritative.source === "none"
            ? "no_assistant_text"
            : "session_empty";
      }
    }

    // 观测：FsSink 命中/miss/绑定自检（未注入 sink 时 undefined）。misses=命中权威根却未拦截的路径数。
    const sinkObs = this.sink?.observe();
    const meta: ClineRunResultMeta = {
      messageCount: collector.getMessageCount(),
      eventSource: authoritative.source,
      resultTextLength: resultText.length,
      sessionId: collector.sessionId,
      inputTokens: collector.inputTokens,
      outputTokens: collector.outputTokens,
      cacheReadTokens: collector.cacheReadTokens,
      sink: sinkObs
        ? {
            hits: sinkObs.totalHits,
            perRoute: sinkObs.perRoute,
            misses: sinkObs.perSdk["cline"]?.misses ?? 0,
            dbMisses: sinkObs.perSdk["cline"]?.dbMisses ?? 0,
            bindings: sinkObs.bindings,
          }
        : undefined,
      storage: this.host?.observe(),
      toolBudget: {
        toolCalls: budgetGuard.stats?.toolCalls ?? 0,
        readFiles: budgetGuard.stats?.readFiles ?? 0,
        uniqueFilesRead: budgetGuard.stats?.uniqueFilesRead ?? 0,
        rangeReads: budgetGuard.stats?.rangeReads ?? 0,
        overlapRanges: budgetGuard.stats?.overlapRanges ?? 0,
        dedupedReads: budgetGuard.stats?.dedupedReads ?? 0,
        rehydratedReads: budgetGuard.stats?.rehydratedReads ?? 0,
        readTokensServed: budgetGuard.stats?.readTokensServed ?? 0,
        readBudgetDenied: budgetGuard.stats?.readBudgetDenied ?? 0,
        contextEpoch: budgetGuard.stats?.contextEpoch ?? 0,
        compactions: budgetGuard.stats?.compactions ?? 0,
        blockedCalls: budgetGuard.stats?.blockedCalls ?? 0,
        duplicateReads: budgetGuard.stats?.duplicateReads ?? 0,
        repeatedSearches: budgetGuard.stats?.repeatedSearches ?? 0,
        searchQueries: budgetGuard.stats?.searchQueries ?? 0,
        searchFallbackScans: budgetGuard.stats?.searchFallbackScans ?? 0,
        searchCacheHits: budgetGuard.stats?.searchCacheHits ?? 0,
        searchBudgetDenied: budgetGuard.stats?.searchBudgetDenied ?? 0,
        noProgressCalls: budgetGuard.stats?.noProgressCalls ?? 0,
        listDirCalls: budgetGuard.stats?.listDirCalls ?? 0,
        globCalls: budgetGuard.stats?.globCalls ?? 0,
        outlineCalls: budgetGuard.stats?.outlineCalls ?? 0,
        editorCalls: budgetGuard.stats?.editorCalls ?? 0,
        bytesWritten: budgetGuard.stats?.bytesWritten ?? 0,
        pathGuardRejects: budgetGuard.stats?.pathGuardRejects ?? 0,
        explorationDeadlineAt: budgetGuard.explorationDeadlineAt,
        maxToolCalls: toolBudget.maxToolCalls,
        maxReadFiles: toolBudget.maxReadFiles,
        maxUniqueFiles: toolBudget.maxUniqueFiles,
        maxRangeReads: toolBudget.maxRangeReads,
        maxRehydrateReads: toolBudget.maxRehydrateReads,
        maxReadTokens: toolBudget.maxReadTokens,
        maxSearchQueries: toolBudget.maxSearchQueries,
        finalizeRequired: finalizeRequired || Boolean(budgetGuard.finalizeRequired),
        finalizeAttempted,
        finalizeReason: finalizeReason,
        finalizeHasEvidence,
        toolReadsDuplicated: budgetGuard.stats?.toolReadsDuplicated ?? 0,
        evidencePaths: finalizeEvidencePaths,
      },
    };

    // 引擎回带真实轮次（进程内按 session 计数，供观测；归档权威轮次 = C# ur_nodes 已归档最大 + 1，跨 worker 一致）。
    const sessionKey = collector.sessionId ?? options.sessionId;
    let round: number | undefined;
    if (sessionKey) {
      const next = (this.sessionRuns.get(sessionKey) ?? 0) + 1;
      this.sessionRuns.set(sessionKey, next);
      round = next;
    }

    return {
      ok,
      exitCode: failed ? 1 : 0,
      messages: collector.messages,
      resultText,
      sessionId: collector.sessionId,
      error: timedOut
        ? `Cline 任务超时（${Math.round(timeoutMs / 1000)}s）`
        : (partial || finalizeRecovered) ? undefined : collector.lastError,
      errorCode: timedOut ? undefined : collector.errorCode,
      stage: timedOut ? "api" : undefined,
      outputState,
      emptyReason,
      meta,
      stopReason: budgetStopped
        ? (budgetStopReason ?? "budget_soft_limit")
        : finalizeRequired
          ? `finalize:${finalizeReason ?? "required"}`
          : collector.stopReason,
      archivedMessages,
      archiveMeta,
      round,
      partial: partial || undefined,
    };
  }

  /** 恢复历史会话继续执行 */
  async resume(sessionId: string, prompt: string, options?: Partial<ClineRunOptions>): Promise<ClineRunResult> {
    return this.run({ ...options, prompt, sessionId, mode: options?.mode ?? "act" });
  }

  /** 列出历史会话记录 */
  async history(limit = 10, traceEnabled?: boolean): Promise<unknown[]> {
    const core = await this.ensureCore(DEFAULT_INIT_TIMEOUT_MS, traceEnabled);
    this.emitStage(traceEnabled, "history-list", { limit });
    const records = await core.list(limit);
    this.emitStage(traceEnabled, "history-list-ok");
    return records as unknown[];
  }

  /**
   * 预热：仅初始化 ClineCore（触发 loadSdk + create），不发起任何会话/API 请求。
   * 供 daemon 池在启动期后台预热，把 56s 冷启动移出请求路径；预热后 corePromise 缓存，
   * 后续 history/run 复用同一实例。
   * @param timeoutMs 硬超时（ms），需覆盖冷启动；默认 90s。
   */
  async warmup(timeoutMs = 90000, traceEnabled?: boolean): Promise<void> {
    this.emitStage(traceEnabled, "warmup-start", { timeoutMs });
    await this.ensureCore(timeoutMs, traceEnabled);
    this.emitStage(traceEnabled, "warmup-ok");
  }

  /** SDK 版本 */
  async version(): Promise<string> {
    return readSdkVersion();
  }

  /**
   * 超时后的真正取消：不再只是「上层不等了」。
   * 依序 abort（中断当前工具/请求，保留会话）→ 宽限内仍未结算 → stop（终止会话）。
   * 每个取消动作都有界（ABORT_GRACE_MS / STOP_GRACE_MS），不会把超时等待再拖长；
   * SDK 只接受 sessionId 取消，未拿到 sessionId 时可见化跳过（由 daemon 预算兜底 kill）。
   */
  private async cancelTimedOutRun(
    core: ClineCoreWithHost,
    sessionId: string | undefined,
    isStartSettled: () => boolean,
    traceEnabled: boolean | undefined
  ): Promise<void> {
    if (!sessionId) {
      this.emitStage(traceEnabled, "api-abort-skipped", { reason: "no-session-id" });
      return;
    }

    this.emitStage(traceEnabled, "api-abort-start", { sessionId });
    try {
      await withBoundedWait(core.abort(sessionId, { reason: "cline-api-timeout" }), ABORT_GRACE_MS, "core.abort");
      this.emitStage(traceEnabled, "api-abort-ok", { sessionId });
    } catch (err) {
      this.emitStage(traceEnabled, "api-abort-failed", {
        sessionId,
        message: err instanceof Error ? err.message : String(err),
      });
    }

    if (isStartSettled()) return;

    this.emitStage(traceEnabled, "api-stop-start", { sessionId });
    try {
      await withBoundedWait(core.stop(sessionId), STOP_GRACE_MS, "core.stop");
      this.emitStage(traceEnabled, "api-stop-ok", { sessionId });
    } catch (err) {
      this.emitStage(traceEnabled, "api-stop-failed", {
        sessionId,
        message: err instanceof Error ? err.message : String(err),
      });
    }
  }

  /**
   * 释放 ClineCore 资源。
   * 终态落库（flushAll）在此收口；fs patch 的 uninstall 归口入口 preload 的 disposeSink（本类不做 unpatch）。
   */
  async dispose(): Promise<void> {
    if (this.sink) {
      try {
        await this.sink.flushAll();
      } catch {
        /* 忽略 */
      }
    }
    if (this.corePromise) {
      try {
        const core = await this.corePromise;
        await core.dispose();
      } catch {
        /* 忽略 */
      }
      this.corePromise = undefined;
    }
  }
}
