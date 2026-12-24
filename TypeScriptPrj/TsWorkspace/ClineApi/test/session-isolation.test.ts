import { describe, expect, it } from "vitest";
import {
  buildIsolatedClineStartOptions,
  CLINE_SESSION_ISOLATION,
  isolateClineSessionConfig,
} from "../src/transport/session-isolation.js";

describe("cline session isolation contract", () => {
  it("disables all SDK config extensions and settings MCP discovery", () => {
    expect(CLINE_SESSION_ISOLATION.configExtensions).toEqual([]);
    expect(CLINE_SESSION_ISOLATION.disableMcpSettingsTools).toBe(true);
    expect(CLINE_SESSION_ISOLATION.plugins).toEqual({ "*": { enabled: false } });
  });

  it("isolateClineSessionConfig injects disableMcpSettingsTools without mutating input", () => {
    const input = { providerId: "deepseek", systemPrompt: "L0" };
    const isolated = isolateClineSessionConfig(input);
    expect(isolated).toEqual({ providerId: "deepseek", systemPrompt: "L0", disableMcpSettingsTools: true });
    expect(input).toEqual({ providerId: "deepseek", systemPrompt: "L0" });
    expect("disableMcpSettingsTools" in input).toBe(false);
  });

  it("buildIsolatedClineStartOptions always closes config extensions and omits empty extraTools", () => {
    const options = buildIsolatedClineStartOptions();
    expect(options.localRuntime.configExtensions).toEqual([]);
    expect(options.localRuntime.extraTools).toBeUndefined();
    expect(options.plugins).toEqual({ "*": { enabled: false } });
  });

  it("buildIsolatedClineStartOptions preserves AxisData extraTools", () => {
    const tools = [{ name: "read" }];
    const options = buildIsolatedClineStartOptions(tools as never);
    expect(options.localRuntime.configExtensions).toEqual([]);
    expect(options.localRuntime.extraTools).toEqual(tools);
  });
});
