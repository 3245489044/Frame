/**
 * ClineApi — 配置加载
 *
 * 配置文件：<ClineApi>/cline.config.json
 * 环境变量覆盖：
 *   CLINE_PROVIDER             覆盖默认 provider
 *   CLINE_MODEL                覆盖默认 model
 *   AGENT_TOOL_WORKTREE_PATH   物理隔离 worktree（最高优先级）
 *   AGENT_TOOL_WORKSPACE_ROOT  宿主下发工作区根（次高优先级）
 *   CLINE_CWD                  手工 CLI 工作目录
 *   CLINE_TIMEOUT              覆盖默认超时（秒）
 */

import * as fs from "fs";
import * as path from "path";
import type { ClineThinking } from "./types.js";
import { resolveProjectRoot } from "./credentials.js";
import { explicitWorkspaceRoot } from "./transport/workspace-root.js";

/** 命令权限策略（映射到 CLINE_COMMAND_PERMISSIONS 环境变量） */
export interface CommandPermissions {
  allow?: string[];
  deny?: string[];
  allowRedirects?: boolean;
}

/** ClineApi 配置结构（cline.config.json） */
export interface ClineApiConfig {
  /** 默认 provider */
  provider?: string;
  /** 默认模型 */
  model?: string;
  /** 默认工作目录（相对路径按 ClineApi 项目根解析；任务调用由环境变量覆盖） */
  cwd?: string;
  /** 默认超时（秒） */
  timeoutSec?: number;
  /** 默认自动批准全部工具 */
  autoApprove?: boolean;
  /** 默认推理努力级别 */
  thinking?: ClineThinking;
  /** 集中凭据文件路径（相对 ClineApi 项目根） */
  credentialsFile?: string;
  /** 命令权限策略 */
  commandPermissions?: CommandPermissions;
  /**
   * agent 身份（目录名即身份；`Config\agents\<agent>\`）。
   * 缺省 = `CLINE_RECOGNIZER_AGENT` 或未配置（走 legacy `recognizerSpecFile` 单路径）。
   */
  agent?: string;
  /**
   * 识别声明文件路径（**legacy**：单文件时代；agent 维度生效后退役）。
   * 相对路径 = 相对 ClineApi 项目根（与 `credentialsFile` 同范式）；未配置 ⇒ 识别层停用（∅ + 诊断）。
   */
  recognizerSpecFile?: string;
}

const DEFAULT_CONFIG_FILE = "cline.config.json";

/** 读取 cline.config.json，不存在时返回空配置 */
export function loadConfigFile(): ClineApiConfig {
  const filePath = path.join(resolveProjectRoot(), DEFAULT_CONFIG_FILE);
  if (!fs.existsSync(filePath)) {
    return {};
  }
  try {
    const raw = fs.readFileSync(filePath, "utf-8");
    return JSON.parse(raw) as ClineApiConfig;
  } catch (err) {
    const message = err instanceof Error ? err.message : String(err);
    throw new Error(`配置解析失败: ${filePath} — ${message}`);
  }
}

function resolveConfiguredCwd(value: string | undefined): string | undefined {
  if (!value) return undefined;
  return path.isAbsolute(value) ? path.normalize(value) : path.resolve(resolveProjectRoot(), value);
}

/**
 * 加载配置并应用环境变量覆盖。
 * 工作根优先级：AGENT_TOOL_WORKTREE_PATH > AGENT_TOOL_WORKSPACE_ROOT > CLINE_CWD > cline.config.json cwd。
 */
export function loadConfig(): ClineApiConfig {
  const file = loadConfigFile();

  const fromEnv: ClineApiConfig = {};
  if (process.env["CLINE_PROVIDER"]) {
    fromEnv.provider = process.env["CLINE_PROVIDER"];
  }
  if (process.env["CLINE_MODEL"]) {
    fromEnv.model = process.env["CLINE_MODEL"];
  }
  const explicitRoot = explicitWorkspaceRoot();
  if (explicitRoot) {
    fromEnv.cwd = explicitRoot;
  } else if (process.env["CLINE_CWD"]) {
    fromEnv.cwd = path.resolve(process.env["CLINE_CWD"]!);
  }
  if (process.env["CLINE_TIMEOUT"]) {
    const parsed = Number(process.env["CLINE_TIMEOUT"]);
    if (Number.isFinite(parsed) && parsed >= 0) {
      fromEnv.timeoutSec = parsed;
    }
  }

  const merged: ClineApiConfig = { ...file, ...fromEnv };
  merged.cwd = fromEnv.cwd ?? resolveConfiguredCwd(file.cwd);
  return merged;
}
