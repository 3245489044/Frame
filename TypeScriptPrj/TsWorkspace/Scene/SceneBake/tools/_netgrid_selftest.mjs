// 控制点网（net 映射）自检。
//
// 要证的四件事：
//  1. 平面网还原成平面（插值不引入起伏）；
//  2. 圆上的控制点还原成圆柱（周期样条不缩半径）；
//  3. v 周期闭合（v=0 与 v=1 同点）；
//  4. 非均匀 vColumns 合法且仍然闭合。
import { createNetMap } from "../build/bake/paramGrid.js";

const fail = [];
const ok = (name, cond, detail) => {
  if (!cond) fail.push(`${name}: ${detail}`);
  console.log(`${cond ? "  ok " : "FAIL "} ${name}${detail ? "  " + detail : ""}`);
};

// ── 1. 圆柱：同一段圆，控制点从 5 增到 24，误差应当随点数收敛 ──
{
  const caseOf = (N) => {
    const mk = (t, y) => ({
      t,
      points: Array.from({ length: N }, (_, i) => {
        const a = (i / N) * Math.PI * 2;
        return [Math.cos(a) * 0.1, y, Math.sin(a) * 0.1];
      }),
    });
    const map = createNetMap({ type: "net", stations: [mk(0, -0.1), mk(1, 0.1)] });
    let maxR = 0;
    let maxY = 0;
    for (let i = 0; i <= 40; i++) {
      for (let j = 0; j < 40; j++) {
        const u = i / 40;
        const v = j / 40;
        const p = map(u, v).point;
        maxR = Math.max(maxR, Math.abs(Math.hypot(p[0], p[2]) - 0.1));
        maxY = Math.max(maxY, Math.abs(p[1] - (-0.1 + 0.2 * u)));
      }
    }
    return { maxR, maxY };
  };
  const c5 = caseOf(5);
  const c8 = caseOf(8);
  const c16 = caseOf(16);
  const c24 = caseOf(24);
  console.log(
    `  --   控制点数 vs 半径误差：5→${(c5.maxR * 1e3).toFixed(2)} mm，8→${(c8.maxR * 1e3).toFixed(2)} mm，` +
      `16→${(c16.maxR * 1e3).toFixed(3)} mm，24→${(c24.maxR * 1e3).toFixed(3)} mm`,
  );
  ok("圆柱还原（24 点）", c24.maxR < 1e-4, `maxΔr=${c24.maxR.toExponential(2)}`);
  ok("误差随点数单调收敛", c5.maxR > c8.maxR && c8.maxR > c16.maxR && c16.maxR >= c24.maxR,
    `${c5.maxR.toFixed(4)}>${c8.maxR.toFixed(4)}>${c16.maxR.toFixed(4)}>=${c24.maxR.toFixed(4)}`);
  ok("母线还原（y 偏差）", c16.maxY < 1e-9, `maxΔy=${c16.maxY.toExponential(2)}`);
}

// ── 2. 平面：所有控制点 z=0，插值后仍应 z=0 ──
{
  const N = 4;
  const mk = (t, y) => ({
    t,
    points: Array.from({ length: N }, (_, i) => [(i / (N - 1)) * 0.02 - 0.01, y, 0]),
  });
  const map = createNetMap({ type: "net", stations: [mk(0, -0.05), mk(0.5, 0), mk(1, 0.05)] });
  let maxZ = 0;
  for (let i = 0; i <= 30; i++) {
    for (let j = 0; j <= 30; j++) {
      maxZ = Math.max(maxZ, Math.abs(map(i / 30, j / 30).point[2]));
    }
  }
  ok("平面还原（z 偏差）", maxZ < 1e-12, `maxZ=${maxZ.toExponential(2)}`);
}

// ── 3. v 周期 ──
{
  const map = createNetMap({
    type: "net",
    stations: [
      { t: 0, points: [[0.1, 0, 0], [0, 0, 0.1], [-0.1, 0, 0], [0, 0, -0.1]] },
      { t: 1, points: [[0.08, 0, 0], [0, 0, 0.08], [-0.08, 0, 0], [0, 0, -0.08]] },
    ],
  });
  let maxGap = 0;
  for (let i = 0; i <= 20; i++) {
    const u = i / 20;
    const a = map(u, 0).point;
    const b = map(u, 0.999999).point;
    maxGap = Math.max(maxGap, Math.hypot(a[0] - b[0], a[1] - b[1], a[2] - b[2]));
  }
  ok("v 周期闭合", maxGap < 1e-4, `maxGap=${maxGap.toExponential(2)}`);
}

// ── 4. 非均匀 vColumns ──
{
  const cols = [0, 0.1, 0.2, 0.24, 0.25, 0.26, 0.3, 0.4, 0.5];
  const mk = (t, k) => ({
    t,
    points: cols.map((c) => {
      const a = c * Math.PI * 2;
      return [Math.cos(a) * 0.1 * k, 0, Math.sin(a) * 0.1 * k];
    }),
  });
  const map = createNetMap({ type: "net", stations: [mk(0, 1), mk(1, 0.9)], vColumns: cols });
  const at25 = map(0, 0.25).point;
  ok("非均匀列命中 v=0.25 控制点", Math.abs(at25[2] - 0.1) < 2e-4, `z=${at25[2].toFixed(5)}`);
  let maxGap = 0;
  for (let i = 0; i <= 20; i++) {
    const a = map(i / 20, 0).point;
    const b = map(i / 20, 0.999999).point;
    maxGap = Math.max(maxGap, Math.hypot(a[0] - b[0], a[1] - b[1], a[2] - b[2]));
  }
  ok("非均匀列仍闭合", maxGap < 1e-4, `maxGap=${maxGap.toExponential(2)}`);
}

// ── 5. 法线朝外 ──
{
  const map = createNetMap({
    type: "net",
    stations: [
      { t: 0, points: [[0.1, 0, 0], [0, 0, 0.1], [-0.1, 0, 0], [0, 0, -0.1]] },
      { t: 1, points: [[0.1, 0.02, 0], [0, 0.02, 0.1], [-0.1, 0.02, 0], [0, 0.02, -0.1]] },
    ],
  });
  const n = map(0.5, 0.25).normal;
  ok("正面法线朝 +z", n[2] > 0.95, `n=[${n.map((x) => x.toFixed(3)).join(",")}]`);
}

console.log(fail.length === 0 ? "\nnet 自检全部通过" : `\nnet 自检失败 ${fail.length} 项`);
process.exit(fail.length === 0 ? 0 : 1);
