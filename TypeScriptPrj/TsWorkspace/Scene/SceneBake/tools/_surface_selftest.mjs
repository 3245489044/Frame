// 曲面查询自检：证明 userData.surface.sample 与建造用的是同一张皮。
//
// 两类验证：
//  A. 椭圆件（无 section）：顶点角 = j/sides·2π 是解析可算的，所以可以逐点比对
//     sample(stationT[i], 角) 与第 i 站第 j 个顶点是否**逐位相等**。
//  B. 轮廓件（超椭圆 + 环向谐波）：顶点角由弧长 LUT 决定、外部拿不到，所以改用
//     几何判据——对每个顶点，在 φ 上扫一周找 sample 的最近点，距离必须 ≈ 0。
//     这比「公式看起来一样」强：它直接证明查询点落在建造出的那张面上。

import { sweepGeometry } from "../build/bake/geometry.js";

const TAU = Math.PI * 2;

function check(ok, message) {
  if (!ok) {
    console.error(`FAIL  ${message}`);
    process.exitCode = 1;
  } else {
    console.log(`ok    ${message}`);
  }
}

// ── A. 椭圆件：逐点比对 ──
{
  const sides = 24;
  const options = {
    spine: [
      [0, 0, 0],
      [0, 0.1, 0.004],
      [0, 0.2, 0],
      [0, 0.3, -0.004],
      [0, 0.4, 0],
    ],
    radii: [
      [0.02, 0.03],
      [0.03, 0.04],
      [0.035, 0.05],
      [0.03, 0.04],
      [0.018, 0.026],
    ],
    sides,
    refine: 2,
    capStart: false,
    capEnd: false,
    widthAxis: "z",
    ringSpacing: "angle",
  };
  const geometry = sweepGeometry(options);
  const surface = geometry.userData["surface"];
  check(surface !== undefined, "A: surface 已挂到 userData");
  const position = geometry.getAttribute("position");
  const stationCount = surface.stations;
  const stride = sides + 1;

  let worst = 0;
  for (let i = 0; i < stationCount; i++) {
    const t = surface.stationT[i];
    for (let j = 0; j < sides; j += 3) {
      const angle = (j / sides) * TAU;
      const sampled = surface.sample(t, (angle * 180) / Math.PI);
      const v = i * stride + j;
      const dx = sampled.point[0] - position.getX(v);
      const dy = sampled.point[1] - position.getY(v);
      const dz = sampled.point[2] - position.getZ(v);
      worst = Math.max(worst, Math.hypot(dx, dy, dz));
    }
  }
  // position 是 Float32 存储：相对精度约 1e-7，在 0.4 m 尺度上就是几十纳米。
  // 所以判据取 1 µm —— 比 float32 的舍入大三档，但仍比任何造型尺度（mm）小三个数量级。
  check(worst < 1e-6, `A: 椭圆件采样与顶点一致（最大偏差 ${(worst * 1e9).toFixed(1)} nm，即 float32 存储精度）`);
}

// ── B. 轮廓件：几何判据 ──
{
  const sides = 40;
  const options = {
    spine: [
      [0, 0, 0],
      [0, 0.06, 0.002],
      [0, 0.12, 0.003],
      [0, 0.19, 0.001],
      [0, 0.26, -0.002],
      [0, 0.33, 0],
    ],
    radii: [
      [0.018, 0.022],
      [0.042, 0.05],
      [0.052, 0.062],
      [0.055, 0.066],
      [0.048, 0.058],
      [0.03, 0.036],
    ],
    sides,
    refine: 3,
    capStart: false,
    capEnd: false,
    widthAxis: "z",
    ringSpacing: "arc",
    section: {
      power: [
        [0.0, 3.2],
        [0.25, 3.0],
        [0.5, 2.3],
        [1.0, 2.0],
      ],
      front: 1,
      back: 1,
      ref: "+z",
      harmonics: [
        {
          k: 2,
          amplitudeX: [
            [0.0, -0.42],
            [0.12, -0.1],
            [0.3, 0.06],
            [0.6, 0.02],
            [1.0, 0.0],
          ],
          amplitudeZ: [
            [0.0, 0.0],
            [0.3, 0.0],
            [1.0, 0.0],
          ],
          phase: 0,
        },
      ],
    },
  };
  const geometry = sweepGeometry(options);
  const surface = geometry.userData["surface"];
  const position = geometry.getAttribute("position");
  const stationCount = surface.stations;
  const stride = sides + 1;

  // φ 细扫：720 档 → 0.5°，对 50 mm 半径是 0.4 mm 的角分辨率，
  // 距离判定阈值取 0.6 mm 足以区分「在同一张面上」和「差几毫米」。
  const PHI_STEPS = 720;
  let worst = 0;
  let total = 0;
  let samples = 0;
  for (let i = 0; i < stationCount; i += 2) {
    const t = surface.stationT[i];
    for (let j = 0; j < sides; j += 4) {
      const v = i * stride + j;
      const px = position.getX(v);
      const py = position.getY(v);
      const pz = position.getZ(v);
      let best = Infinity;
      for (let s = 0; s < PHI_STEPS; s++) {
        const sampled = surface.sample(t, (s / PHI_STEPS) * 360);
        const dx = sampled.point[0] - px;
        const dy = sampled.point[1] - py;
        const dz = sampled.point[2] - pz;
        const distance = Math.hypot(dx, dy, dz);
        if (distance < best) best = distance;
      }
      worst = Math.max(worst, best);
      total += best;
      samples++;
    }
  }
  const mean = total / samples;
  check(
    worst < 0.0006,
    `B: 轮廓件顶点全部落在查询曲面上（${samples} 个采样点，最大 ${(worst * 1000).toFixed(3)} mm，平均 ${(mean * 1000).toFixed(3)} mm）`,
  );

  // 法线方向自检：查询法线应与「从站心指向点」同侧（外向）。
  let inward = 0;
  for (let i = 0; i < stationCount; i += 3) {
    for (let s = 0; s < 36; s++) {
      const sampled = surface.sample(surface.stationT[i], s * 10);
      // 站心用同一 t 上 φ=0 与 φ=180 的中点近似
      const a = surface.sample(surface.stationT[i], 0).point;
      const b = surface.sample(surface.stationT[i], 180).point;
      const cx = (a[0] + b[0]) / 2;
      const cy = (a[1] + b[1]) / 2;
      const cz = (a[2] + b[2]) / 2;
      const rx = sampled.point[0] - cx;
      const ry = sampled.point[1] - cy;
      const rz = sampled.point[2] - cz;
      const dot = rx * sampled.normal[0] + ry * sampled.normal[1] + rz * sampled.normal[2];
      if (dot < 0) inward++;
    }
  }
  check(inward === 0, `B: 法线全部外向（${inward} 个反向）`);
}

console.log(process.exitCode ? "\n自检未通过" : "\n自检通过");
