/**
 * Cline 会话隔离契约（SingleImplementation）—— 所有 ClineApi SDK 会话启动路径共用。
 *
 * AxisData 的 Cline 通道与 VSCode/用户全局 Cline 环境隔离：
 * - 关闭 SDK 配置扩展自动发现（.clinerules / AGENTS.md / .cline/rules / 用户全局 rules·skills·workflows·plugins·hooks）；
 * - 不加载宿主/用户设置中的 MCP 工具；
 * - 关闭外部插件策略（工具面只来自 AxisData 显式注入的 extraTools）。
 *
 * system 提示词只由 AxisData 下发的 L0（options.systemPrompt）+ 固定工作区/预算段 + SDK 内置默认提示组成。
 */
import type { ClineCoreStartInput } from "@cline/sdk";

type IsolatedLocalRuntime = NonNullable<ClineCoreStartInput["localRuntime"]>;
type IsolatedPlugins = NonNullable<ClineCoreStartInput["plugins"]>;
type IsolatedExtraTools = NonNullable<IsolatedLocalRuntime["extraTools"]>;

export const CLINE_SESSION_ISOLATION = Object.freeze({
  configExtensions: [] as NonNullable<IsolatedLocalRuntime["configExtensions"]>,
  disableMcpSettingsTools: true as const,
  plugins: { "*": { enabled: false } } as IsolatedPlugins,
});

/** 向会话配置注入隔离字段（不修改入参）。 */
export function isolateClineSessionConfig<T extends object>(
  sessionConfig: T
): T & { disableMcpSettingsTools: true } {
  return {
    ...sessionConfig,
    disableMcpSettingsTools: CLINE_SESSION_ISOLATION.disableMcpSettingsTools,
  };
}

/** 构造隔离的 core.start 选项：始终关闭配置扩展，仅按需注入 AxisData 的 extraTools。 */
export function buildIsolatedClineStartOptions(
  extraTools: IsolatedExtraTools = []
): { localRuntime: IsolatedLocalRuntime; plugins: IsolatedPlugins } {
  const localRuntime: IsolatedLocalRuntime = {
    configExtensions: [...CLINE_SESSION_ISOLATION.configExtensions],
    ...(extraTools.length > 0 ? { extraTools } : {}),
  };
  return {
    localRuntime,
    plugins: { "*": { enabled: false } },
  };
}
