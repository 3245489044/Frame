export interface EffectiveRuntimeToolMatrix {
  allowedTools?: string[];
  writeScope?: string;
}

export interface EffectiveRuntimePolicy {
  schema?: string;
  policyDigest?: string;
  source?: string;
  limits?: {
    maxInputCharsPerCall?: number;
    maxToolCalls?: number;
    maxReadFiles?: number;
  };
  guard?: {
    inputSoftRatio?: number;
    inputFinalizeRatio?: number;
  };
  tooling?: {
    mode?: string;
    allowedTools?: string[];
    writeScope?: string;
    matrix?: Record<string, EffectiveRuntimeToolMatrix>;
  };
  timeouts?: {
    startupSec?: number;
    launchStepMs?: number;
    executionSec?: number;
    guiInitMs?: number;
  };
}

let cachedRaw: string | undefined;
let cachedPolicy: EffectiveRuntimePolicy | undefined;

/** C# 生成的 EffectivePolicy 快照唯一读取点；未注入时返回 undefined，由调用方走旧 env 兼容。 */
export function readEffectiveRuntimePolicy(): EffectiveRuntimePolicy | undefined {
  const raw = process.env["AGENT_TOOL_EFFECTIVE_POLICY"];
  if (!raw) return undefined;
  if (raw === cachedRaw) return cachedPolicy;
  cachedRaw = raw;
  try {
    const parsed = JSON.parse(raw) as EffectiveRuntimePolicy;
    cachedPolicy = parsed && typeof parsed === "object" ? parsed : undefined;
  } catch {
    cachedPolicy = undefined;
  }
  return cachedPolicy;
}

export function resolveEffectiveToolMode(): string | undefined {
  const mode = readEffectiveRuntimePolicy()?.tooling?.mode;
  return typeof mode === "string" && mode.trim() ? mode.trim().toLowerCase() : undefined;
}
