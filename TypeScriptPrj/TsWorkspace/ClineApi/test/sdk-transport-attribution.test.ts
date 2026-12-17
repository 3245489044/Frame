import { describe, expect, it } from "vitest";
import {
  buildAttributionHeaders,
  computeBudgetRatio,
  resolveBudgetLevel,
} from "../src/transport/sdk-transport.js";

describe("sdk-transport attribution and budget helpers", () => {
  it("buildAttributionHeaders propagates taskKey/runId/sessionId/round to both agent and gate headers", () => {
    const headers = buildAttributionHeaders({
      taskKey: "tp_task_1",
      runId: "run_abc",
      round: 2,
    });
    expect(headers["X-Agent-Task-Key"]).toBe("tp_task_1");
    expect(headers["X-Llm-Task"]).toBe("tp_task_1");
    expect(headers["X-Agent-Run-Id"]).toBe("run_abc");
    expect(headers["X-Llm-Run"]).toBe("run_abc");
    expect(headers["X-Agent-Session-Id"]).toBe("tp_task_1");
    expect(headers["X-Llm-Session"]).toBe("tp_task_1");
    expect(headers["X-Agent-Round"]).toBe("2");
    expect(headers["X-Llm-Round"]).toBe("2");
    expect(headers["X-Agent-Caller"]).toBe("cline-api");
  });

  it("buildAttributionHeaders prefers explicit sessionId and omits missing values", () => {
    const headers = buildAttributionHeaders({ taskKey: " tp_task_2 ", sessionId: "sess-2" });
    expect(headers["X-Llm-Task"]).toBe("tp_task_2");
    expect(headers["X-Llm-Session"]).toBe("sess-2");
    expect(headers["X-Agent-Run-Id"]).toBeUndefined();
    expect(headers["X-Llm-Run"]).toBeUndefined();
  });

  it("computeBudgetRatio takes the higher of task token and task cost ratios", () => {
    expect(computeBudgetRatio({ taskTokensLimit: 1000, taskTokensUsed: 700, taskCostUsdLimit: 1, taskCostUsdUsed: 0.2 }))
      .toEqual({ ratio: 0.7, kind: "task_tokens" });
    expect(computeBudgetRatio({ taskTokensLimit: 0, taskTokensUsed: 0 })).toBeNull();
    expect(computeBudgetRatio({ taskCostUsdLimit: 2, taskCostUsdUsed: 2.3 })).toEqual({ ratio: 1.15, kind: "task_cost" });
  });

  it("resolveBudgetLevel maps 70/85/95 thresholds", () => {
    expect(resolveBudgetLevel(0.69)).toBe(0);
    expect(resolveBudgetLevel(0.70)).toBe(70);
    expect(resolveBudgetLevel(0.85)).toBe(85);
    expect(resolveBudgetLevel(0.95)).toBe(95);
  });
});
