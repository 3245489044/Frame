// 规则引擎 —— 只做一件事：把「spec 里的比较」作用在「测量结果」上。
//
// 规则是通用的，spec 是每个模型的。这一分离是整套框架能跨模型的原因：
// 换个模型只换 spec，规则、测量器、CLI 全部不动。
//
// 规则形态：
//   { id, path, op, value, severity, unit?, note? }
// path 是测量结果里的点路径，支持取子字段： "curvature.anisotropy.median"
// op   ∈ lt | lte | gt | gte | eq | ne | between | outside
// between/outside 用 value: [lo, hi]
// severity ∈ blocking | error | warn | info
//   blocking 失败 → 不产交付物（CLI 退出码 2）
//   error    失败 → 交付但标红（退出码 1）
//   warn     失败 → 记录（不影响退出码）

function get(obj, path) {
  return path.split(".").reduce((o, k) => (o == null ? undefined : o[k]), obj);
}

function cmp(op, actual, value) {
  switch (op) {
    case "lt": return actual < value;
    case "lte": return actual <= value;
    case "gt": return actual > value;
    case "gte": return actual >= value;
    case "eq": return Math.abs(actual - value) < 1e-9;
    case "ne": return Math.abs(actual - value) >= 1e-9;
    case "between": return actual >= value[0] && actual <= value[1];
    case "outside": return actual < value[0] || actual > value[1];
    default: throw new Error(`未知比较符 ${op}`);
  }
}

const SEV_RANK = { blocking: 3, error: 2, warn: 1, info: 0 };

export function evaluateRules(measurement, spec) {
  const results = [];
  for (const rule of spec.rules) {
    const actual = get(measurement, rule.path);
    if (actual === undefined || actual === null || Number.isNaN(actual)) {
      results.push({ ...rule, actual: null, pass: null, status: "unmeasured" });
      continue;
    }
    const pass = cmp(rule.op, actual, rule.value);
    results.push({
      ...rule,
      actual,
      pass,
      status: pass ? "pass" : "fail",
      delta: typeof rule.value === "number" && typeof actual === "number" ? actual - rule.value : null,
    });
  }

  const fails = results.filter((r) => r.pass === false);
  const worst = fails.reduce((acc, r) => Math.max(acc, SEV_RANK[r.severity] ?? 0), 0);
  return {
    results,
    summary: {
      total: results.length,
      pass: results.filter((r) => r.pass === true).length,
      fail: fails.length,
      unmeasured: results.filter((r) => r.status === "unmeasured").length,
      verdict: worst >= 3 ? "blocked" : worst === 2 ? "fail" : worst === 1 ? "warn" : "pass",
    },
  };
}

export function formatTable(evaluation) {
  const rows = evaluation.results.map((r) => {
    const mark = r.pass === true ? "ok  " : r.pass === false ? "FAIL" : " -- ";
    const val = r.actual === null ? "  n/a" : typeof r.actual === "number" ? r.actual.toFixed(4) : String(r.actual);
    const want = Array.isArray(r.value) ? `[${r.value.join(", ")}]` : String(r.value);
    return `${mark}  ${r.id.padEnd(38)} ${String(r.path).padEnd(34)} ${val.padStart(10)}  ${r.op} ${want}`;
  });
  return rows.join("\n");
}
