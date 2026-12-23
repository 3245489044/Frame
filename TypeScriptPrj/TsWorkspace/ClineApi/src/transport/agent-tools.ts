/**
 * cline 工具面注入（P1）：把 Agent 侧声明的委派工具暴露为 SDK AgentTool。
 *
 * 执行不在这里发生：`execute` 只发 `tool-call` 帧给 daemon，由 C# 侧
 * `ToolFaceHost.InvokeAsync` 执行（工具面单源），结果经 `tool-result` 帧回填。
 * 因此本模块零 SDK 类型依赖、零业务语义。
 */

/** 宿主回桥（SdkTransport 实现）。 */
export interface AgentToolBridge {
  /** 发一次工具调用并等待 `tool-result`。 */
  requestAgentTool(name: string, args: unknown, timeoutMs?: number): Promise<AgentToolCallResult>;
}

/** 工具调用回执（与 C# 侧 tool-result 帧同形）。 */
export interface AgentToolCallResult {
  ok: boolean;
  output: string;
  error?: string;
}

/** SDK AgentTool 的最小结构面（避免直接依赖 @cline/sdk 类型导出）。 */
export interface AgentToolLike {
  name: string;
  description: string;
  inputSchema: Record<string, unknown>;
  execute: (input: unknown) => Promise<unknown>;
}

/** 子智能体标签描述（来自 declarations）。 */
export interface SubAgentTagInfo {
  tag: string;
  description?: string;
}

/**
 * 按声明清单构造 cline 可注入工具集（当前仅 delegate_subagent）。
 *
 * @param bridge 回桥实现（由 transport 提供）
 * @param toolNames 声明面允许注入的工具名（tool-face.ushar 的 cline 面）
 * @param tags 可委派标签（subagents.ushar）
 */
export function createAgentTools(
  bridge: AgentToolBridge,
  toolNames: readonly string[],
  tags: readonly SubAgentTagInfo[]
): AgentToolLike[] {
  const wanted = new Set(toolNames.map((n) => n.trim().toLowerCase()).filter((n) => n.length > 0));
  if (!wanted.has("delegate_subagent")) {
    return [];
  }
  // 协议级失败的 tag 熔断：同会话后续调用不再往返桥接，直接返回可操作错误，避免重复浪费步骤。
  const disabledTags = new Map<string, string>();
  // 能力级不可用（如缺少 execution-ticket）：整工具熔断，避免模型换 tag 反复试错。
  let capabilityUnavailableReason: string | null = null;

  const tagHint = tags.length
    ? tags.map((t) => `${t.tag}（${t.description ?? t.tag}）`).join("；")
    : "（声明面未给出标签清单，按 Config/subagents.ushar 已登记标签）";

  return [
    {
      name: "delegate_subagent",
      description:
        "把需求交给已登记的子智能体执行并返回结构化回执。只描述目标/输入/期望产出，禁止脚本、命令、工具名。",
      inputSchema: {
        type: "object",
        properties: {
          agentTag: {
            type: "string",
            description: `子智能体标签：${tagHint}`,
          },
          goal: {
            type: "string",
            description: "需求级描述（目标/输入/期望产出）；禁脚本/命令/代码围栏",
          },
          constraints: {
            type: "object",
            description: "约束（workingRoot / mode=run|plan-only / maxOutputBytes）",
          },
          idempotencyKey: {
            type: "string",
            description: "幂等键（同 tag + 同 key 不重复执行）",
          },
          timeoutSeconds: {
            type: "integer",
            description: "整次委派等待上限（1..300 秒）",
          },
          context: {
            type: "object",
            description: "{historyId, workflowId, relatedNodes[]}",
          },
        },
        required: ["agentTag", "goal"],
      },
      async execute(input: unknown): Promise<unknown> {
        if (capabilityUnavailableReason) {
          return JSON.stringify({
            ok: false,
            code: "capability_unavailable",
            error: `delegate_subagent 能力不可用：${capabilityUnavailableReason}。请使用原生工具或直接完成任务，不要再次调用。`,
          });
        }
        const args = (input && typeof input === "object" ? input : {}) as Record<string, unknown>;
        const agentTag = typeof args.agentTag === "string" ? args.agentTag.trim() : "";
        if (agentTag) {
          const disabledReason = disabledTags.get(agentTag);
          if (disabledReason) {
            return JSON.stringify({
              ok: false,
              code: "subagent_disabled",
              error: `子智能体 ${agentTag} 已因协议错误在本会话禁用（${disabledReason}）；请改用原生工具 list_dir/glob/read_outline/read_files 或直接完成目标，不要再次调用该 tag。`,
            });
          }
        }
        const result = await bridge.requestAgentTool("delegate_subagent", args, 300_000);
        if (result.ok) {
          return result.output;
        }
        const error = result.error ?? "委派失败";
        if (/execution-ticket|capability_unavailable/i.test(error)) {
          capabilityUnavailableReason = error.slice(0, 160);
          return JSON.stringify({
            ok: false,
            code: "capability_unavailable",
            error: `delegate_subagent 能力不可用：${error}。本会话已停用委派工具；请改用原生工具或直接完成任务，不要重复调用。`,
          });
        }
        if (agentTag && /protocol[-_ ]?error/i.test(error)) {
          disabledTags.set(agentTag, error.slice(0, 120));
          return JSON.stringify({
            ok: false,
            code: "subagent_protocol_error",
            error: `子智能体 ${agentTag} 协议不可用：${error}。本会话已禁用它；请改用原生工具 list_dir/glob/read_outline/read_files 或直接完成任务，不要重复调用。`,
          });
        }
        return JSON.stringify({ ok: false, error });
      },
    },
  ];
}
