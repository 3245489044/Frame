export interface LegSolution {
  abd: number;
  hip: number;
  knee: number;
  reach: number;
}

/**
 * 两骨解析 IK：参考实现 US() 的直接移植。
 * 输入是足端相对髋关节的局部坐标（x 侧向、y 竖直、z 前后），
 * 输出髋外摆 / 大腿俯仰 / 小腿屈伸三个关节角。
 */
export function solveLegIK(
  out: LegSolution,
  x: number,
  y: number,
  z: number,
  side: number,
  l0: number,
  l1: number,
  l2: number,
): LegSolution {
  const planar = x * x + y * y;
  const horizontal = Math.sqrt(Math.max(planar - l0 * l0, 1e-6));
  out.abd = Math.atan2(y, x) - Math.atan2(-horizontal, side * l0);
  if (out.abd > Math.PI) out.abd -= Math.PI * 2;
  else if (out.abd < -Math.PI) out.abd += Math.PI * 2;

  let reach = Math.hypot(horizontal, z);
  const maxReach = (l1 + l2) * 0.995;
  const minReach = Math.abs(l1 - l2) + 0.03;
  if (reach > maxReach) reach = maxReach;
  else if (reach < minReach) reach = minReach;
  out.reach = reach / (l1 + l2);

  const lever = Math.atan2(z, horizontal);
  const hipCos = (l1 * l1 + reach * reach - l2 * l2) / (2 * l1 * reach);
  const kneeCos = (l1 * l1 + l2 * l2 - reach * reach) / (2 * l1 * l2);
  const hipAngle = Math.acos(hipCos < -1 ? -1 : hipCos > 1 ? 1 : hipCos);
  const kneeAngle = Math.acos(kneeCos < -1 ? -1 : kneeCos > 1 ? 1 : kneeCos);

  out.hip = hipAngle - lever;
  out.knee = -(Math.PI - kneeAngle);
  return out;
}
