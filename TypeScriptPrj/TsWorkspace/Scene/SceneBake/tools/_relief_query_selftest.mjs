// 浮雕查询自检：`surface.reliefAt(t, φ)` 必须与建造（applyRelief 逐顶点）一致。
//
// 两个指标分开看：
//  1. **位移量**是否逐点相同 —— 这是接口正确性，应当只有浮点误差；
//  2. **面点**误差 —— 建造沿「顶点法线」位移，查询用「解析法线」，两者方向不同，
//     必然有亚毫米差。这个差值不是 bug 而是离散/连续的定义差，必须量出来写进文档，
//     否则下游拿它去贴鼻梁会以为自己算错了。

import { sweepGeometry } from "../build/bake/geometry.js";
import { applyRelief, buildReliefFrame, probeRelief, reliefShiftAt } from "../build/bake/relief.js";
import { bakeSweep } from "../build/bake/adapter.js";

const DEG = Math.PI / 180;

const options = {
  spine: [
    [0, 0, 0],
    [0, 0.06, 0.002],
    [0, 0.12, 0.004],
    [0, 0.18, 0.001],
    [0, 0.24, -0.002],
  ],
  radii: [
    [0.018, 0.022],
    [0.04, 0.048],
    [0.05, 0.06],
    [0.046, 0.055],
    [0.028, 0.034],
  ],
  sides: 48,
  refine: 2,
  capStart: false,
  capEnd: false,
  widthAxis: "z",
  // 用参数角取点：顶点 j 的环向角就是 j/sides·360°，可解析，才能把「第 j 个顶点」
  // 精确对应到一个 φ 去查询。arc 均分下这个角由 LUT 给出、外部拿不到。
  ringSpacing: "angle",
  thickness: 0,
  section: {
    power: [
      [0.0, 3.1],
      [0.3, 2.7],
      [0.7, 2.2],
      [1.0, 2.0],
    ],
    front: 1,
    back: 1,
    ref: "+z",
    harmonics: [
      {
        k: 2,
        amplitudeX: [
          [0.0, -0.3],
          [0.4, 0.05],
          [1.0, 0.0],
        ],
        amplitudeZ: [
          [0.0, 0.0],
          [1.0, 0.0],
        ],
        phase: 0,
      },
    ],
  },
  relief: [
    { at: 0.3, span: 0.12, deg: 0, degSpan: 24, height: 0.009, shape: "compact" },
    { at: 0.55, span: 0.1, deg: 40, degSpan: 26, height: -0.004, shape: "compact" },
    { at: 0.55, span: 0.1, deg: -40, degSpan: 26, height: -0.004, shape: "compact" },
    { at: 0.75, span: 0.18, deg: 0, degSpan: 60, height: 0.003 },
  ],
};

const frame = buildReliefFrame(options.spine);
const base = sweepGeometry(options);
const relieved = applyRelief(base, options.spine, options.relief);
const out = bakeSweep(options);
const surface = out.userData["surface"];
const baseSurface = base.userData["surface"];

const posBase = base.getAttribute("position");
const posRelief = relieved.getAttribute("position");
const sides = options.sides;
const stride = sides + 1;

let maxShiftError = 0;
let maxPointError = 0;
let pointErrorSum = 0;
let count = 0;
let reliefVertices = 0;

for (let i = 0; i < baseSurface.stations; i++) {
  const tStation = baseSurface.stationT[i];
  for (let j = 0; j < sides; j++) {
    const v = i * stride + j;
    const point = [posBase.getX(v), posBase.getY(v), posBase.getZ(v)];
    const probe = probeRelief(frame, point);
    if (probe === null) continue;
    const shiftBuilt = reliefShiftAt(probe.t, probe.angle, options.relief);
    // φ 走 sweep 的约定（0 = 第一半径轴），不是 relief 的 deg 约定（0 = +z）。
    // 两者差 90°；`reliefAt` 内部把点 probe 回脊线再求值，所以它只认 sweep 的 φ。
    const phi = (j / sides) * 360;
    const shiftQueried = surface.reliefAt(tStation, phi);
    maxShiftError = Math.max(maxShiftError, Math.abs(shiftQueried - shiftBuilt));
    if (shiftBuilt === 0) continue;
    reliefVertices++;

    const sampled = baseSurface.sample(tStation, phi);
    const predicted = [
      sampled.point[0] + sampled.normal[0] * shiftQueried,
      sampled.point[1] + sampled.normal[1] * shiftQueried,
      sampled.point[2] + sampled.normal[2] * shiftQueried,
    ];
    const actual = [posRelief.getX(v), posRelief.getY(v), posRelief.getZ(v)];
    const error = Math.hypot(
      predicted[0] - actual[0],
      predicted[1] - actual[1],
      predicted[2] - actual[2],
    );
    maxPointError = Math.max(maxPointError, error);
    pointErrorSum += error;
    count++;
  }
}

// 位移量的差只来自「位置以 float32 存储 → 取回后再投影」这一段往返，量级在纳米。
// 判据取 5 nm：比任何造型尺度小五个数量级，只是给 float32 往返留出余量。
const shiftOk = maxShiftError < 5e-9;
const pointOk = maxPointError < 0.0006;
console.log(`位移量一致：最大偏差 ${(maxShiftError * 1e12).toFixed(2)} pm  ${shiftOk ? "ok" : "FAIL"}`);
console.log(
  `面点预测：${count} 个浮雕顶点（共 ${reliefVertices}），最大 ${(maxPointError * 1000).toFixed(3)} mm，平均 ${((pointErrorSum / count) * 1000).toFixed(3)} mm  ${pointOk ? "ok" : "FAIL"}`,
);
console.log(
  "说明：面点差 = 顶点法线（离散平均）与解析法线（连续定义）的夹角 × 位移量。位移量本身逐点精确。",
);
if (!shiftOk || !pointOk) process.exitCode = 1;
